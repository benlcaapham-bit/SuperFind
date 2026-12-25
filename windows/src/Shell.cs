using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SuperFind
{
    // Danh sách ứng dụng đã cài (Start Menu + Microsoft Store), giống thư mục shell:AppsFolder.
    class AppList
    {
        class App { public string Name, Id; public byte[] Folded, Initials; }
        volatile List<App> apps = new List<App>();
        DateTime loaded = DateTime.MinValue;
        int busy;

        public int Version;

        public void RefreshIfOld()
        {
            if ((DateTime.UtcNow - loaded).TotalMinutes < 5 || Interlocked.Exchange(ref busy, 1) == 1) return;
            Thread t = new Thread(delegate()
            {
                try { Load(); loaded = DateTime.UtcNow; Interlocked.Increment(ref Version); }
                catch (COMException) { }
                catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
                finally { Interlocked.Exchange(ref busy, 0); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        public void Load()
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            List<App> r = new List<App>();
            foreach (dynamic it in folder.Items())
            {
                App a = new App();
                a.Name = (string)it.Name; a.Id = (string)it.Path;
                if (string.IsNullOrEmpty(a.Name) || string.IsNullOrEmpty(a.Id)) continue;
                string f = Folder.Fold(a.Name);
                a.Folded = Encoding.UTF8.GetBytes(f);
                StringBuilder ini = new StringBuilder();
                foreach (string w in f.Split(new[] { ' ', '-', '.' }, StringSplitOptions.RemoveEmptyEntries)) ini.Append(w[0]);
                a.Initials = Encoding.UTF8.GetBytes(ini.ToString());
                r.Add(a);
            }
            apps = r;
        }

        // Ứng dụng luôn được cộng điểm để đứng trên file trùng tên
        public List<Hit> Search(Query q)
        {
            List<Hit> r = new List<Hit>();
            if (q.Empty || (q.Filter != Filter.All && q.Filter != Filter.Apps)) return r;
            foreach (App a in apps)
            {
                int s = FileIndex.ScoreText(a.Folded, q);
                if (s < 0 && q.Terms.Count == 1 && q.Terms[0].Length >= 2 && StartsWith(a.Initials, q.Terms[0])) s = 300; // "vsc" -> Visual Studio Code
                if (s < 0) continue;
                string f = Encoding.UTF8.GetString(a.Folded);
                if (f.Contains("uninstall") || f.StartsWith("go cai dat")) s -= 700;
                Hit h = new Hit();
                h.Name = a.Name; h.Dir = "Ứng dụng"; h.AppId = a.Id; h.Path = a.Id; h.Cat = Cat.Program; h.Loaded = true;
                h.Score = s + (s >= 300 ? 1200 : 300) - Math.Min(a.Folded.Length, 80);
                r.Add(h);
            }
            return r;
        }

        static bool StartsWith(byte[] a, byte[] p)
        {
            if (a.Length < p.Length) return false;
            for (int i = 0; i < p.Length; i++) if (a[i] != p[i]) return false;
            return true;
        }
    }

    static class ShellOps
    {
        [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr pidl, uint sfgao, out uint attrs);
        [DllImport("shell32")] static extern int SHOpenFolderAndSelectItems(IntPtr pidl, uint n, IntPtr items, uint flags);

        static string Explorer { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"); } }

        public static void Open(Hit h, bool admin)
        {
            if (h.AppId != null)
            {
                Process.Start(new ProcessStartInfo(Explorer, "\"shell:AppsFolder\\" + h.AppId + "\"") { UseShellExecute = false });
                return;
            }
            ProcessStartInfo si = new ProcessStartInfo(h.Path);
            si.UseShellExecute = true;
            if (!h.IsDir) si.WorkingDirectory = h.Dir;
            if (admin) si.Verb = "runas";
            using (Process.Start(si)) { }
        }

        public static void Reveal(Hit h)
        {
            IntPtr pidl; uint a;
            int hr = SHParseDisplayName(h.AppId != null ? "shell:AppsFolder\\" + h.AppId : h.Path, IntPtr.Zero, out pidl, 0, out a);
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
            try { Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0)); }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
    }

    // Luồng nền lấy icon, kích thước, ngày sửa cho những dòng đang hiện.
    class IconLoader
    {
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbmp); }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO
        {
            public IntPtr hIcon; public int iIcon; public uint attrs;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string display;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string type;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAP { public int type, width, height, widthBytes; public short planes, bpp; public IntPtr bits; }
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFO { public int size, width, height; public short planes, bpp; public int comp, imgSize, xp, yp, used, imp, c0; }

        [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bc, [In] ref Guid iid, out IShellItemImageFactory f);
        [DllImport("shell32", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfoW(string path, uint attrs, ref SHFILEINFO i, int cb, uint flags);
        [DllImport("user32")] static extern bool DestroyIcon(IntPtr h);
        [DllImport("gdi32")] static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32")] static extern int GetObject(IntPtr h, int cb, out BITMAP b);
        [DllImport("user32")] static extern IntPtr GetDC(IntPtr w);
        [DllImport("user32")] static extern int ReleaseDC(IntPtr w, IntPtr dc);
        [DllImport("gdi32")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, int start, int lines, IntPtr bits, ref BITMAPINFO bi, int usage);

        readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>();
        readonly LinkedList<Hit> queue = new LinkedList<Hit>();
        readonly int size;
        readonly Action ready;

        public IconLoader(int size, Action ready)
        {
            this.size = size; this.ready = ready;
            Thread t = new Thread(Run);
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        static string Key(Hit h)
        {
            if (h.AppId != null) return "app:" + h.AppId;
            if (h.IsDir) return h.Dir.Length == 0 ? h.Path : "<dir>";
            string e = Ext(h.Name);
            return e == ".exe" || e == ".lnk" || e == ".ico" || e == ".url" ? h.Path : "*" + e;
        }

        static string Ext(string name)
        {
            int d = name.LastIndexOf('.');
            return d < 0 ? "" : name.Substring(d).ToLowerInvariant();
        }

        public Bitmap Get(Hit h)
        {
            Bitmap b;
            lock (cache) return cache.TryGetValue(Key(h), out b) ? b : null;
        }

        // Thay cả hàng đợi: chỉ dòng đang thấy mới đáng tải
        public void Request(List<Hit> visible)
        {
            lock (queue)
            {
                queue.Clear();
                foreach (Hit h in visible)
                {
                    bool have; lock (cache) have = cache.ContainsKey(Key(h));
                    if (!have || !h.Loaded) queue.AddLast(h);
                }
                if (queue.Count > 0) Monitor.Pulse(queue);
            }
        }

        void Run()
        {
            Native.QuietErrors();
            while (true)
            {
                Hit h; bool last;
                lock (queue)
                {
                    while (queue.Count == 0) Monitor.Wait(queue);
                    h = queue.First.Value; queue.RemoveFirst(); last = queue.Count == 0;
                }
                if (!h.Loaded) Stat(h);
                string k = Key(h);
                bool have; lock (cache) have = cache.ContainsKey(k);
                if (!have)
                {
                    Bitmap b = null;
                    try { b = LoadIcon(h, k); }
                    catch (Exception ex) { Debug.WriteLine(ex); } // trình xử lý icon của bên thứ ba có thể ném bất kỳ lỗi nào
                    lock (cache)
                    {
                        if (cache.Count > 2000) cache.Clear();
                        cache[k] = b; // null = không có icon, không thử lại
                    }
                }
                if (last || !have) ready();
            }
        }

        static void Stat(Hit h)
        {
            int err = Native.Stat(h.Path, out h.Size, out h.Time);
            h.Missing = err == 2 || err == 3;   // lỗi khác (bị chặn quyền) không có nghĩa là file đã mất
            h.Denied = err != 0 && !h.Missing;
            h.Loaded = true;
        }

        Bitmap LoadIcon(Hit h, string key)
        {
            if (key[0] != '*' && key != "<dir>")
            {
                Bitmap b = FromItem(h.AppId != null ? "shell:AppsFolder\\" + h.AppId : h.Path);
                if (b != null) return b;
            }
            SHFILEINFO fi = new SHFILEINFO();
            string name = h.IsDir ? "folder" : "file" + Ext(h.Name);
            SHGetFileInfoW(name, h.IsDir ? 0x10u : 0x80u, ref fi, Marshal.SizeOf(typeof(SHFILEINFO)), 0x110);
            if (fi.hIcon == IntPtr.Zero) return null;
            try { using (Icon ic = Icon.FromHandle(fi.hIcon)) return ic.ToBitmap(); }
            finally { DestroyIcon(fi.hIcon); }
        }

        Bitmap FromItem(string path)
        {
            Guid iid = typeof(IShellItemImageFactory).GUID;
            IShellItemImageFactory f;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out f) != 0) return null;
            IntPtr hb;
            int hr = f.GetImage(new SIZE { cx = size, cy = size }, 4, out hb); // ICONONLY
            Marshal.ReleaseComObject(f);
            if (hr != 0) return null;
            try
            {
                BITMAP bm;
                GetObject(hb, Marshal.SizeOf(typeof(BITMAP)), out bm);
                Bitmap r = new Bitmap(bm.width, bm.height, PixelFormat.Format32bppArgb);
                BitmapData d = r.LockBits(new Rectangle(0, 0, bm.width, bm.height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                BITMAPINFO bi = new BITMAPINFO { size = 40, width = bm.width, height = -bm.height, planes = 1, bpp = 32 };
                IntPtr dc = GetDC(IntPtr.Zero);
                GetDIBits(dc, hb, 0, bm.height, d.Scan0, ref bi, 0);
                ReleaseDC(IntPtr.Zero, dc);
                r.UnlockBits(d);
                return r;
            }
            finally { DeleteObject(hb); }
        }
    }
}
