using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace SuperFind
{
    // Quét toàn bộ ổ đĩa lần đầu.
    static class Scanner
    {
        struct Work { public int Index; public string Path; }

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumeInformationW(string root, IntPtr n, int nl, out uint serial, IntPtr mc, IntPtr fl, IntPtr fs, int fsl);

        public static uint Serial(string root)
        {
            uint s; return GetVolumeInformationW(root, IntPtr.Zero, 0, out s, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0) ? s : 0;
        }

        public static List<string> FixedDrives()
        {
            List<string> r = new List<string>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
                if (d.DriveType == DriveType.Fixed && d.IsReady) r.Add(d.RootDirectory.FullName);
            return r;
        }

        public static void Build(FileIndex ix, IEnumerable<string> roots, Func<bool> cancelled)
        {
            List<Thread> threads = new List<Thread>();
            List<int> missed = new List<int>();
            foreach (string root in roots)
            {
                Volume v = new Volume();
                v.Root = root; v.Serial = Serial(root);
                using (SafeFileHandle h = Native.OpenRoot(root))
                {
                    JournalInfo ji;
                    // Ghi vị trí nhật ký TRƯỚC khi quét, để thay đổi trong lúc quét không bị lọt
                    if (Native.QueryJournal(h, out ji)) { v.JournalId = ji.Id; v.NextUsn = ji.Next; }
                }
                ix.Lock.EnterWriteLock();
                try
                {
                    v.RootIndex = ix.Add(-1, root.TrimEnd('\\'), 0x10);
                    ulong id;
                    if (v.JournalId != 0 && Native.RootId(root, out id)) v.Dirs[id] = v.RootIndex;
                    ix.Volumes.Add(v);
                }
                finally { ix.Lock.ExitWriteLock(); }

                Stack<Work> todo = new Stack<Work>();
                todo.Push(new Work { Index = v.RootIndex, Path = root });
                int[] busy = { 0 };
                Volume vol = v;
                for (int t = 0; t < 6; t++)
                {
                    Thread th = new Thread(delegate() { Worker(ix, vol, todo, busy, missed, cancelled); });
                    th.IsBackground = true; th.Start(); threads.Add(th);
                }
            }
            foreach (Thread t in threads) t.Join();
            if (missed.Count == 0 || cancelled()) return;
            // Có thư mục bị đổi chỗ đúng lúc quét: dùng nhật ký tìm vị trí mới rồi liệt kê nốt
            Updater up = new Updater(ix);
            up.AddMissed(missed);
            for (int n = 0; n < 6 && up.Pending && up.Tick(); n++) { }
        }

        static void Worker(FileIndex ix, Volume v, Stack<Work> todo, int[] busy, List<int> missed, Func<bool> cancelled)
        {
            Native.QuietErrors();
            List<Entry> list = new List<Entry>();
            List<Work> sub = new List<Work>();
            byte[] buf = new byte[1 << 16];
            while (true)
            {
                Work w;
                lock (todo)
                {
                    while (todo.Count == 0)
                    {
                        if (busy[0] == 0) { Monitor.PulseAll(todo); return; }
                        Monitor.Wait(todo);
                    }
                    w = todo.Pop(); busy[0]++;
                }
                sub.Clear();
                if (!cancelled())
                {
                    if (Native.EnumDir(w.Path, list, buf) == EnumStatus.NotFound) lock (missed) missed.Add(w.Index);
                    // lỗi giữa chừng: vẫn giữ phần đọc được
                    if (list.Count > 0)
                    {
                        string prefix = w.Path.EndsWith("\\") ? w.Path : w.Path + "\\";
                        ix.Lock.EnterWriteLock();
                        try
                        {
                            foreach (Entry e in list)
                            {
                                int i = ix.Add(w.Index, e.Name, e.Attr);
                                if (!e.Descend) continue;
                                if (e.Id != 0 && v.JournalId != 0) v.Dirs[e.Id] = i;
                                sub.Add(new Work { Index = i, Path = prefix + e.Name });
                            }
                            ix.Changes++;
                        }
                        finally { ix.Lock.ExitWriteLock(); }
                    }
                }
                lock (todo)
                {
                    foreach (Work s in sub) todo.Push(s);
                    busy[0]--;
                    Monitor.PulseAll(todo);
                }
            }
        }
    }

    // Đồng bộ chỉ mục với thay đổi trên đĩa: đọc nhật ký NTFS -> biết thư mục nào đổi -> liệt kê lại đúng thư mục đó.
    class Updater
    {
        readonly FileIndex ix;
        readonly byte[] jbuf = new byte[1 << 18];
        readonly Dictionary<int, int> retry = new Dictionary<int, int>();   // thư mục tạm không thấy -> số lần thử
        readonly HashSet<int> deep = new HashSet<int>();                    // phải liệt kê lại cả cây con
        readonly Dictionary<int, ulong> idOf = new Dictionary<int, ulong>();
        bool killedDir;

        class Found { public int Dir; public EnumStatus Status; public List<Entry> Items; }

        public Updater(FileIndex index)
        {
            ix = index;
            foreach (Volume v in ix.Volumes) foreach (KeyValuePair<ulong, int> e in v.Dirs) idOf[e.Value] = e.Key;
        }

        public bool Pending { get { return retry.Count > 0; } }

        // Các thư mục bị đổi chỗ đúng lúc đang quét: cần liệt kê lại cả cây khi biết vị trí mới
        public void AddMissed(IEnumerable<int> dirs) { foreach (int d in dirs) { deep.Add(d); retry[d] = 0; } }

        // Chỉ mục còn khớp với các ổ đĩa và nhật ký vẫn còn đủ để nối tiếp?
        public static bool CanResume(FileIndex ix)
        {
            List<string> drives = Scanner.FixedDrives();
            if (drives.Count != ix.Volumes.Count) return false;
            foreach (Volume v in ix.Volumes)
            {
                if (!drives.Contains(v.Root) || Scanner.Serial(v.Root) != v.Serial) return false;
                if (v.JournalId == 0) continue; // ổ không có nhật ký: dùng RefreshUntracked
                using (SafeFileHandle h = Native.OpenRoot(v.Root))
                {
                    JournalInfo ji;
                    if (!Native.QueryJournal(h, out ji) || ji.Id != v.JournalId || v.NextUsn < ji.First || v.NextUsn > ji.Next) return false;
                }
            }
            return true;
        }

        // false = nhật ký bị mất, cần quét lại
        public bool Tick()
        {
            HashSet<int> dirty = new HashSet<int>();
            foreach (Volume v in ix.Volumes)
            {
                if (v.JournalId == 0) continue;
                HashSet<ulong> parents = new HashSet<ulong>();
                long usn = v.NextUsn;
                using (SafeFileHandle h = Native.OpenRoot(v.Root))
                    if (h.IsInvalid || !Native.ReadJournal(h, v.JournalId, ref usn, parents, jbuf)) return false;
                v.NextUsn = usn;
                int d;
                foreach (ulong p in parents) if (v.Dirs.TryGetValue(p, out d)) dirty.Add(d);
            }
            foreach (int d in retry.Keys) dirty.Add(d);
            if (dirty.Count > 0) Sync(dirty);
            return true;
        }

        // Ổ exFAT/FAT32 hoặc tắt nhật ký: đi lại cả ổ và so sánh. Trả false nếu không có ổ nào như vậy.
        public bool RefreshUntracked()
        {
            HashSet<int> roots = new HashSet<int>();
            foreach (Volume v in ix.Volumes) if (v.JournalId == 0) { roots.Add(v.RootIndex); deep.Add(v.RootIndex); }
            if (roots.Count == 0) return false;
            Sync(roots);
            return true;
        }

        // Có thư mục bị xoá kể từ lần hỏi trước
        public bool TakeKilledDir() { bool k = killedDir; killedDir = false; return k; }

        Volume VolumeOf(int i)
        {
            while (ix.Parent(i) >= 0) i = ix.Parent(i);
            foreach (Volume v in ix.Volumes) if (v.RootIndex == i) return v;
            throw new InvalidOperationException("Mục không thuộc ổ đĩa nào");
        }

        public void Sync(HashSet<int> dirty)
        {
            for (int round = 0; dirty.Count > 0 && round < 4096; round++)
            {
                List<int> dirs = new List<int>();
                foreach (int d in dirty) if (ix.Reachable(d)) dirs.Add(d); else { retry.Remove(d); deep.Remove(d); }
                if (dirs.Count == 0) break;
                Found[] found = new Found[dirs.Count];
                ParallelOptions po = new ParallelOptions();
                po.MaxDegreeOfParallelism = 6;
                Parallel.For(0, dirs.Count, po, delegate() { return new byte[1 << 16]; }, delegate(int k, ParallelLoopState st, byte[] buf)
                {
                    Found f = new Found();
                    f.Dir = dirs[k]; f.Items = new List<Entry>();
                    ulong id; idOf.TryGetValue(f.Dir, out id);
                    f.Status = Native.EnumDir(ix.PathOf(f.Dir), f.Items, buf, id, id == 0 ? 0 : VolumeOf(f.Dir).Serial);
                    found[k] = f;
                    return buf;
                }, delegate(byte[] buf) { });
                HashSet<int> next = new HashSet<int>();
                Dictionary<int, List<int>> kids = ix.ChildrenOf(dirs);
                bool moved;
                ix.Lock.EnterWriteLock();
                try { moved = Apply(found, kids, next); }
                finally { ix.Lock.ExitWriteLock(); }
                foreach (Found f in found)
                {
                    if (f.Status != EnumStatus.NotFound) continue;
                    // Đường dẫn không còn trỏ tới thư mục này. Nếu vòng vừa rồi có thư mục đổi chỗ thì thử lại ngay,
                    // không thì đợi nhịp sau, khi nhật ký đã kể nốt.
                    if (moved) { next.Add(f.Dir); retry[f.Dir] = 0; continue; }
                    int n; retry.TryGetValue(f.Dir, out n);
                    if (n >= 3) { retry.Remove(f.Dir); deep.Remove(f.Dir); } else retry[f.Dir] = n + 1;
                }
                dirty = next;
            }
        }

        // Trả true nếu có thư mục được thêm hoặc chuyển chỗ
        bool Apply(Found[] found, Dictionary<int, List<int>> kids, HashSet<int> next)
        {
            HashSet<int> kept = new HashSet<int>();
            bool changed = false, moved = false;
            foreach (Found f in found)
            {
                if (f.Status == EnumStatus.NotFound) continue;
                retry.Remove(f.Dir);
                bool isDeep = deep.Remove(f.Dir);
                if (f.Status != EnumStatus.Ok) continue; // bị chặn quyền: giữ nguyên những gì đã biết
                Volume vol = VolumeOf(f.Dir);
                Dictionary<string, int> have = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (int c in kids[f.Dir]) have[ix.Name(c)] = c;
                foreach (Entry e in f.Items)
                {
                    int c;
                    bool exists = have.TryGetValue(e.Name, out c);
                    if (e.Descend && e.Id != 0 && vol.JournalId != 0)
                    {
                        int k;
                        if (vol.Dirs.TryGetValue(e.Id, out k))
                        {
                            // Từng nằm trong một cây đã bị xoá: thay đổi bên trong nó có thể đã bị bỏ qua
                            bool lost = !ix.Reachable(k);
                            if (lost || !exists || c != k) { ix.Move(k, f.Dir, e.Name, e.Attr); changed = moved = true; }
                            kept.Add(k);
                            if (lost || isDeep) { deep.Add(k); next.Add(k); }
                        }
                        else
                        {
                            k = ix.Add(f.Dir, e.Name, e.Attr);
                            vol.Dirs[e.Id] = k; idOf[k] = e.Id;
                            kept.Add(k); next.Add(k); changed = moved = true;
                        }
                        continue;
                    }
                    bool same = exists && ((ix.Flags(c) & FileIndex.FDir) != 0) == e.IsDir;
                    if (same && !e.Descend && idOf.ContainsKey(c)) same = false; // thư mục thật vừa bị thay bằng junction
                    if (same) kept.Add(c);
                    else { c = ix.Add(f.Dir, e.Name, e.Attr); changed = true; }
                    if (e.Descend && (!same || isDeep)) { deep.Add(c); next.Add(c); }
                }
            }
            // Xoá sau cùng: thư mục đã được chuyển sang cha khác ở trên thì không bị xoá nhầm
            foreach (Found f in found)
            {
                if (f.Status != EnumStatus.Ok) continue;
                foreach (int c in kids[f.Dir])
                    if (!kept.Contains(c) && ix.Parent(c) == f.Dir)
                    {
                        if ((ix.Flags(c) & FileIndex.FDir) != 0) killedDir = true;
                        ix.Kill(c); changed = true;
                    }
            }
            if (changed) ix.Changes++;
            return moved;
        }
    }

    // Luồng nền sở hữu chỉ mục: nạp, quét, cập nhật, lưu.
    class Engine
    {
        public static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SuperFind");
        public static readonly string IndexFile = Path.Combine(DataDir, "index.bin");
        public static readonly string FullFile = Path.Combine(DataDir, "index-full.bin");

        volatile FileIndex current = new FileIndex();
        volatile bool scanning, stop, adopt, rescan, saveNow;
        public volatile bool Fast;              // cửa sổ đang mở -> cập nhật mỗi giây
        string notice; DateTime noticeAt;       // lỗi cần báo cho người dùng, tự hết sau 15 giây
        public string Notice
        {
            get { return (DateTime.UtcNow - noticeAt).TotalSeconds < 15 ? notice : null; }
            set { notice = value; noticeAt = DateTime.UtcNow; }
        }
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        Thread thread;

        public FileIndex Current { get { return current; } }
        public bool Scanning { get { return scanning; } }

        public void Start()
        {
            Directory.CreateDirectory(DataDir);
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Start();
        }

        public void UseForTest(FileIndex ix) { if (ix != null) current = ix; }
        public void Stop() { stop = true; wake.Set(); if (thread != null) thread.Join(8000); }
        public void AdoptFull() { adopt = true; wake.Set(); }
        public void SaveSoon() { saveNow = true; wake.Set(); }
        public void Rescan() { rescan = true; wake.Set(); }

        void Run()
        {
            Native.QuietErrors();
            bool load = true;
            while (!stop)
            {
                try { Loop(load); }
                catch (Exception ex) { Notice = "Lỗi cập nhật: " + ex.Message; Log(ex); wake.WaitOne(10000); }
                load = false; // sau lỗi thì quét lại từ đầu, không tin file cũ
            }
        }

        static void Log(Exception ex)
        {
            try { File.WriteAllText(Path.Combine(DataDir, "error.log"), DateTime.Now + "\r\n" + ex); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Không lưu được (đầy ổ, file bị khoá) thì chỉ mục trong RAM vẫn tốt: báo rồi thử lại sau
        bool TrySave(FileIndex ix)
        {
            try { ix.Save(IndexFile); return true; }
            catch (IOException ex) { Notice = "Chưa lưu được chỉ mục: " + ex.Message; Log(ex); }
            catch (UnauthorizedAccessException ex) { Notice = "Chưa lưu được chỉ mục: " + ex.Message; Log(ex); }
            return false;
        }

        void Loop(bool load)
        {
            FileIndex ix = load ? FileIndex.Load(IndexFile) : null;
            Updater up = null;
            int saved = -1;
            if (ix != null)
            {
                current = ix; // dùng được ngay, kể cả khi sắp phải quét lại
                if (Updater.CanResume(ix)) { up = new Updater(ix); saved = ix.Changes; }
            }
            DateTime lastSave = DateTime.UtcNow, lastWalk = DateTime.MinValue, lastCount = DateTime.UtcNow;
            while (!stop)
            {
                if (adopt)
                {
                    adopt = false;
                    FileIndex full = FileIndex.Load(FullFile);
                    if (full != null && Updater.CanResume(full))
                    {
                        ix = current = full; up = new Updater(ix); rescan = false;
                        saved = TrySave(ix) ? ix.Changes : -1; lastSave = lastWalk = DateTime.UtcNow;
                    }
                    else Notice = "Không đọc được kết quả quét toàn quyền, hãy thử lại.";
                    try { File.Delete(FullFile); } // file trung gian của chính app
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                if (up == null || rescan)
                {
                    rescan = false;
                    FileIndex fresh = new FileIndex();
                    if (current.Count == 0) current = fresh; // lần đầu: tìm được ngay trên phần đã quét
                    scanning = true;
                    try { Scanner.Build(fresh, Scanner.FixedDrives(), delegate() { return stop || adopt; }); }
                    finally { scanning = false; }
                    if (stop) return;       // chưa quét xong thì không lưu
                    if (adopt) continue;
                    ix = current = fresh; up = new Updater(ix);
                    saved = TrySave(ix) ? ix.Changes : -1; lastSave = lastWalk = DateTime.UtcNow;
                    GC.Collect();
                }
                if (!up.Tick()) { rescan = true; continue; }
                if ((DateTime.UtcNow - lastWalk).TotalMinutes > 15) { up.RefreshUntracked(); lastWalk = DateTime.UtcNow; }
                if ((DateTime.UtcNow - lastCount).TotalMinutes > 1)
                {
                    if (up.TakeKilledDir()) ix.RecountDead();
                    lastCount = DateTime.UtcNow;
                }
                if (ix.DeadCount > 50000 && ix.DeadCount > ix.Count / 5)
                {
                    ix = current = ix.Compact(); up = new Updater(ix); saved = -1;
                }
                if (ix.Changes != saved && (saveNow || (DateTime.UtcNow - lastSave).TotalMinutes > 60))
                {
                    if (TrySave(ix)) saved = ix.Changes;
                    lastSave = DateTime.UtcNow;
                }
                saveNow = false;
                wake.WaitOne(Fast ? 1000 : 3000);
            }
            if (up != null) { ix.RecountDead(); TrySave(ix); }
        }

        // Chạy trong tiến trình phụ có quyền quản trị
        public static int BuildFull(string file)
        {
            bool priv = Native.EnableBackupPrivilege();
            FileIndex ix = new FileIndex();
            Scanner.Build(ix, Scanner.FixedDrives(), delegate() { return false; });
            ix.Full = priv;
            ix.Save(file);
            return priv ? 0 : 2;
        }
    }
}
