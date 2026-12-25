using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SuperFind
{
    enum Cat : byte { Other, Doc, Image, Video, Audio, Program, Archive, Folder }
    enum Filter { All, Apps, Folders, Docs, Images, Videos, Audio }

    // Chuẩn hoá tên: chữ thường, bỏ dấu tiếng Việt ("Báo Cáo Đợt 1" -> "bao cao dot 1").
    static class Folder
    {
        static readonly char[] Map = Build();

        static char[] Build()
        {
            char[] m = new char[65536];
            for (int i = 0; i < 65536; i++)
            {
                char c = (char)i;
                if (i < 128) { m[i] = char.ToLowerInvariant(c); continue; }
                m[i] = c;
                if (i >= 0x3400 && i < 0xF900) continue; // Hán, Hàn, surrogate, vùng riêng: giữ nguyên
                if (c == 'đ' || c == 'Đ') { m[i] = 'd'; continue; }
                UnicodeCategory uc = char.GetUnicodeCategory(c);
                if (uc == UnicodeCategory.NonSpacingMark) { m[i] = '\0'; continue; }
                if (uc == UnicodeCategory.OtherNotAssigned) continue;
                string d;
                try { d = c.ToString().Normalize(NormalizationForm.FormD); }
                catch (ArgumentException) { continue; }
                bool simple = true;
                for (int k = 1; k < d.Length; k++)
                    if (char.GetUnicodeCategory(d[k]) != UnicodeCategory.NonSpacingMark) simple = false;
                m[i] = char.ToLowerInvariant(simple ? d[0] : c);
            }
            return m;
        }

        public static char Char(char c) { return Map[c]; }

        public static string Fold(string s)
        {
            StringBuilder sb = new StringBuilder(s.Length);
            foreach (char c in s) { char f = Map[c]; if (f != 0) sb.Append(f); }
            return sb.ToString();
        }

        public static byte[] FoldBytes(string s) { return Encoding.UTF8.GetBytes(Fold(s)); }

        // Trả về số byte; buf phải >= 3 * s.Length
        public static int Fold(string s, byte[] buf)
        {
            int n = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char f = Map[s[i]];
                if (f == 0) continue;
                if (f < 0x80) buf[n++] = (byte)f;
                else if (f < 0x800) { buf[n++] = (byte)(0xC0 | (f >> 6)); buf[n++] = (byte)(0x80 | (f & 63)); }
                else if (char.IsSurrogate(f)) { byte[] x = FoldBytes(s); Buffer.BlockCopy(x, 0, buf, 0, x.Length); return x.Length; }
                else { buf[n++] = (byte)(0xE0 | (f >> 12)); buf[n++] = (byte)(0x80 | ((f >> 6) & 63)); buf[n++] = (byte)(0x80 | (f & 63)); }
            }
            return n;
        }
    }

    class Query
    {
        public readonly List<byte[]> Terms = new List<byte[]>();
        public readonly List<string> Words = new List<string>();
        public byte[] Phrase;
        public Filter Filter;
        public bool Empty { get { return Terms.Count == 0; } }

        public static Query Parse(string text, Filter filter)
        {
            Query q = new Query();
            q.Filter = filter;
            string s = Folder.Fold(text).Replace("*", "");
            StringBuilder cur = new StringBuilder();
            bool quoted = false;
            foreach (char c in s + " ")
            {
                if (c == '"') { quoted = !quoted; q.Flush(cur); continue; }
                if (c == '\\' || c == '/' || (!quoted && char.IsWhiteSpace(c))) { q.Flush(cur); continue; }
                cur.Append(c);
            }
            q.Flush(cur);
            q.Phrase = Encoding.UTF8.GetBytes(string.Join(" ", q.Words.ToArray()));
            return q;
        }

        void Flush(StringBuilder cur)
        {
            string w = cur.ToString().Trim();
            cur.Length = 0;
            if (w.Length == 0 || Words.Count == 8 || Words.Contains(w)) return;
            Words.Add(w);
            Terms.Add(Encoding.UTF8.GetBytes(w));
        }
    }

    class Hit
    {
        public string Name, Dir, Path, AppId;
        public bool IsDir;
        public Cat Cat;
        public int Score;
        // Điền sau, ở luồng nền
        public volatile bool Loaded;
        public bool Missing, Denied;
        public long Size;
        public DateTime Time;
    }

    class SearchResult { public List<Hit> Hits = new List<Hit>(); public int Total; public double Ms; }

    class Volume
    {
        public string Root;          // "C:\"
        public uint Serial;
        public ulong JournalId;      // 0 = không có nhật ký
        public long NextUsn;
        public int RootIndex;
        public Dictionary<ulong, int> Dirs = new Dictionary<ulong, int>();
    }

    // Toàn bộ tên file nằm trong vài mảng phẳng trong RAM: mỗi lần tìm là một lượt quét song song.
    unsafe class FileIndex
    {
        public const byte FDir = 1, FDead = 2, FNoise = 4, FExcluded = 8, FHidden = 16;
        const int Magic = 0x544E4958, Version = 3;

        public readonly ReaderWriterLockSlim Lock = new ReaderWriterLockSlim();
        public readonly List<Volume> Volumes = new List<Volume>();
        public bool Full;            // đã quét bằng quyền quản trị
        public int Count, DeadCount;
        public int Changes;          // tăng mỗi khi nội dung đổi

        int[] parent = new int[4096], foldOff = new int[4096], origOff = new int[4096];
        ushort[] foldLen = new ushort[4096], origLen = new ushort[4096];
        byte[] flags = new byte[4096], cat = new byte[4096];
        byte[] fold = new byte[1 << 16], orig = new byte[1 << 16];
        int foldPos, origPos;
        readonly byte[] tmp = new byte[200000];
        byte[] masks = new byte[0];

        public int Live { get { return Count - DeadCount; } }
        public int Parent(int i) { return parent[i]; }
        public byte Flags(int i) { return flags[i]; }

        // ---------- Ghi ----------

        static void Grow<T>(ref T[] a, int need)
        {
            if (need <= a.Length) return;
            long n = Math.Max(need, (long)a.Length + a.Length / 2 + 1024);
            if (n > 0x7FFFFFC7) n = 0x7FFFFFC7;
            Array.Resize(ref a, (int)n);
        }

        public int Add(int par, string name, uint attr)
        {
            int i = Count;
            if (i == parent.Length)
            {
                Grow(ref parent, i + 1);
                int n = parent.Length;
                Array.Resize(ref foldOff, n); Array.Resize(ref origOff, n);
                Array.Resize(ref foldLen, n); Array.Resize(ref origLen, n);
                Array.Resize(ref flags, n); Array.Resize(ref cat, n);
            }
            Set(i, par, name, attr);
            Count = i + 1;
            return i;
        }

        void Set(int i, int par, string name, uint attr)
        {
            int fl = Folder.Fold(name, tmp);
            Grow(ref fold, checked(foldPos + fl));
            Buffer.BlockCopy(tmp, 0, fold, foldPos, fl);
            foldOff[i] = foldPos; foldLen[i] = (ushort)fl;
            int ol = Encoding.UTF8.GetBytes(name, 0, name.Length, tmp, 0);
            bool same = ol == fl;
            for (int k = 0; same && k < ol; k++) if (tmp[k] != fold[foldPos + k]) same = false;
            foldPos += fl;
            origLen[i] = (ushort)ol;
            if (same) origOff[i] = -1;
            else
            {
                Grow(ref orig, checked(origPos + ol));
                Buffer.BlockCopy(tmp, 0, orig, origPos, ol);
                origOff[i] = origPos; origPos += ol;
            }
            parent[i] = par;
            bool dir = (attr & 0x10) != 0;
            byte f = 0;
            if ((attr & 2) != 0) f |= FHidden;
            if (dir)
            {
                f |= FDir;
                string fn = Encoding.UTF8.GetString(fold, foldOff[i], fl);
                bool top = par >= 0 && parent[par] < 0;
                if (top && fn == "$recycle.bin") f |= FExcluded;
                if (NoiseAny.Contains(fn) || (top && NoiseTop.Contains(fn))) f |= FNoise;
            }
            flags[i] = f;
            cat[i] = (byte)(dir ? Cat.Folder : CatOf(foldOff[i], fl));
        }

        public void Kill(int i)
        {
            if ((flags[i] & FDead) != 0) return;
            flags[i] |= FDead; DeadCount++;
        }

        // Xoá một thư mục chỉ đánh dấu chính nó; đếm lại để biết cả phần con đã thành rác
        public void RecountDead()
        {
            int d = 0;
            for (int i = 0; i < Count; i++) if (!Reachable(i)) d++;
            DeadCount = d;
        }

        // Đổi tên/chuyển chỗ một mục, giữ nguyên số thứ tự nên con của nó đi theo
        public void Move(int i, int par, string name, uint attr)
        {
            if ((flags[i] & FDead) != 0 && DeadCount > 0) DeadCount--;
            Set(i, par, name, attr);
        }

        static readonly HashSet<string> NoiseAny = new HashSet<string> {
            "appdata", "node_modules", ".git", "__pycache__", "site-packages", ".cache", ".npm", ".nuget", ".gradle", "winsxs", "package cache" };
        static readonly HashSet<string> NoiseTop = new HashSet<string> {
            "windows", "windows.old", "programdata", "system volume information", "$windows.~bt", "$winreagent", "recovery", "perflogs", "msocache" };

        // ---------- Phân loại theo đuôi ----------

        static readonly Dictionary<ulong, Cat> Exts = BuildExts();
        static Dictionary<ulong, Cat> BuildExts()
        {
            Dictionary<ulong, Cat> d = new Dictionary<ulong, Cat>();
            Reg(d, Cat.Doc, "doc docx docm dot dotx rtf odt pdf txt md xls xlsx xlsm xlsb csv tsv ods ppt pptx pptm pps ppsx odp epub mobi djvu xps one tex");
            Reg(d, Cat.Image, "jpg jpeg png gif bmp webp tif tiff heic heif avif svg ico psd ai eps raw cr2 cr3 nef arw dng jfif");
            Reg(d, Cat.Video, "mp4 mkv avi mov wmv flv webm m4v mpg mpeg 3gp mts m2ts vob");
            Reg(d, Cat.Audio, "mp3 wav flac aac m4a ogg wma opus aiff mid amr");
            Reg(d, Cat.Program, "exe msi lnk bat cmd url msix appx jar");
            Reg(d, Cat.Archive, "zip rar 7z tar gz bz2 xz iso cab");
            return d;
        }
        static void Reg(Dictionary<ulong, Cat> d, Cat c, string list)
        {
            foreach (string e in list.Split(' '))
            {
                ulong k = 0;
                foreach (char ch in e) k = (k << 8) | ch;
                d[k] = c;
            }
        }
        Cat CatOf(int off, int len)
        {
            ulong k = 0; int shift = 0;
            for (int p = len - 1; p >= 0 && shift < 64; p--)
            {
                byte b = fold[off + p];
                if (b == (byte)'.') { Cat c; return shift > 0 && Exts.TryGetValue(k, out c) ? c : Cat.Other; }
                k |= (ulong)b << shift; shift += 8;
            }
            return Cat.Other;
        }

        // ---------- Đọc ----------

        public string Name(int i)
        {
            return origOff[i] < 0 ? Encoding.UTF8.GetString(fold, foldOff[i], origLen[i])
                                  : Encoding.UTF8.GetString(orig, origOff[i], origLen[i]);
        }

        public string PathOf(int i)
        {
            if (parent[i] < 0) return Name(i) + "\\";
            List<string> parts = new List<string>();
            for (int p = i, g = 0; p >= 0 && g < 4096; p = parent[p], g++) parts.Add(Name(p));
            parts.Reverse();
            return string.Join("\\", parts.ToArray());
        }

        public bool Reachable(int i)
        {
            for (int g = 0; i >= 0; i = parent[i], g++)
                if ((flags[i] & FDead) != 0 || g > 4096) return false;
            return true;
        }

        // Gom con của những thư mục được chỉ định
        public Dictionary<int, List<int>> ChildrenOf(ICollection<int> dirs)
        {
            Dictionary<int, List<int>> r = new Dictionary<int, List<int>>();
            bool[] mark = new bool[Count];
            foreach (int d in dirs) { mark[d] = true; r[d] = new List<int>(); }
            for (int i = 0; i < Count; i++)
            {
                int p = parent[i];
                if (p >= 0 && mark[p] && (flags[i] & FDead) == 0) r[p].Add(i);
            }
            return r;
        }

        // ---------- Tìm ----------

        static int Find(byte* s, int n, byte* t, int m, int from)
        {
            byte f = t[0];
            for (int i = from, last = n - m; i <= last; i++)
            {
                if (s[i] != f) continue;
                int k = 1;
                while (k < m && s[i + k] == t[k]) k++;
                if (k == m) return i;
            }
            return -1;
        }

        static bool Alnum(byte b) { return b >= 128 || (b >= '0' && b <= '9') || (b >= 'a' && b <= 'z'); }

        // 1000 trùng khớp, 600 đầu tên, 400 đầu một từ, 200 giữa từ, -1 không có
        static int ScoreTerm(byte* s, int n, byte[] term)
        {
            fixed (byte* t = term)
            {
                int m = term.Length;
                int p = Find(s, n, t, m, 0);
                if (p < 0) return -1;
                if (p == 0)
                {
                    if (n == m) return 1000;
                    if (s[m] == '.')
                    {
                        int dot = n - 1;
                        while (dot > m && s[dot] != '.') dot--;
                        if (dot == m) return 1000;
                    }
                    return Alnum(s[m]) ? 600 : 650;
                }
                for (; p >= 0; p = Find(s, n, t, m, p + 1))
                    if (!Alnum(s[p - 1]) || !Alnum(t[0])) return p + m == n || !Alnum(s[p + m]) ? 440 : 400;
                return 200;
            }
        }

        static int ScoreName(byte* s, int n, Query q)
        {
            if (q.Terms.Count > 1)
            {
                int ph = ScoreTerm(s, n, q.Phrase);
                if (ph > 0) return ph + 100;
            }
            int sum = 0;
            foreach (byte[] t in q.Terms) { int v = ScoreTerm(s, n, t); sum += v < 0 ? 50 : v; }
            return sum / q.Terms.Count;
        }

        // Dùng cho danh sách ứng dụng: mọi từ phải nằm trong tên. -1 = không khớp
        public static int ScoreText(byte[] folded, Query q)
        {
            if (folded.Length == 0) return -1;
            fixed (byte* s = folded)
            {
                foreach (byte[] t in q.Terms) fixed (byte* tp = t) if (Find(s, folded.Length, tp, t.Length, 0) < 0) return -1;
                return ScoreName(s, folded.Length, q);
            }
        }

        static bool Pass(Filter f, byte c)
        {
            switch (f)
            {
                case Filter.Apps: return c == (byte)Cat.Program;
                case Filter.Folders: return c == (byte)Cat.Folder;
                case Filter.Docs: return c == (byte)Cat.Doc;
                case Filter.Images: return c == (byte)Cat.Image;
                case Filter.Videos: return c == (byte)Cat.Video;
                case Filter.Audio: return c == (byte)Cat.Audio;
                default: return true;
            }
        }

        // Giữ lại K điểm cao nhất
        class Top
        {
            public readonly long[] H; public int N, Total;
            public Top(int k) { H = new long[k]; }
            public void Push(long v)
            {
                if (N < H.Length)
                {
                    int i = N++;
                    while (i > 0 && H[(i - 1) / 2] > v) { H[i] = H[(i - 1) / 2]; i = (i - 1) / 2; }
                    H[i] = v;
                }
                else if (v > H[0])
                {
                    int i = 0;
                    while (true)
                    {
                        int c = 2 * i + 1;
                        if (c >= N) break;
                        if (c + 1 < N && H[c + 1] < H[c]) c++;
                        if (H[c] >= v) break;
                        H[i] = H[c]; i = c;
                    }
                    H[i] = v;
                }
            }
        }

        // Chỉ một luồng gọi Search tại một thời điểm. Trả null nếu bị huỷ.
        public SearchResult Search(Query q, int limit, Func<bool> cancelled)
        {
            SearchResult res = new SearchResult();
            if (q.Empty) return res;
            Lock.EnterReadLock();
            try
            {
                int count = Count;
                if (masks.Length < count) masks = new byte[count + count / 4 + 1024];
                byte[] ms = masks;
                const int Chunk = 16384;
                int chunks = (count + Chunk - 1) / Chunk;
                int full = (1 << q.Terms.Count) - 1;
                byte[][] terms = q.Terms.ToArray();

                // Lượt 1: tên nào chứa từ nào
                Parallel.For(0, chunks, delegate(int c, ParallelLoopState st)
                {
                    if (cancelled()) { st.Stop(); return; }
                    int end = Math.Min(count, (c + 1) * Chunk);
                    fixed (byte* fp = fold)
                    fixed (byte* mp = ms)
                    {
                        for (int i = c * Chunk; i < end; i++) mp[i] = 0;
                        for (int t = 0; t < terms.Length; t++)
                        {
                            byte bit = (byte)(1 << t);
                            int m = terms[t].Length;
                            fixed (byte* tp = terms[t])
                                for (int i = c * Chunk; i < end; i++)
                                    if (Find(fp + foldOff[i], foldLen[i], tp, m, 0) >= 0) mp[i] |= bit;
                        }
                    }
                });
                if (cancelled()) return null;

                // Lượt 2: từ còn thiếu được phép nằm ở thư mục cha; chấm điểm
                Top all = new Top(limit);
                Parallel.For(0, chunks, delegate() { return new Top(limit); }, delegate(int c, ParallelLoopState st, Top top)
                {
                    if (cancelled()) { st.Stop(); return top; }
                    int end = Math.Min(count, (c + 1) * Chunk);
                    fixed (byte* fp = fold)
                    {
                        for (int i = c * Chunk; i < end; i++)
                        {
                            int acc = ms[i];
                            if (acc == 0 || (flags[i] & (FDead | FExcluded)) != 0 || !Pass(q.Filter, cat[i])) continue;
                            int f = 0, depth = 0;
                            for (int p = parent[i]; p >= 0 && depth < 4096; p = parent[p]) { acc |= ms[p]; f |= flags[p]; depth++; }
                            if (acc != full || (f & (FDead | FExcluded)) != 0) continue;
                            top.Total++;
                            int s = ScoreName(fp + foldOff[i], foldLen[i], q);
                            s -= Math.Min((int)foldLen[i], 80) + Math.Min(depth, 20) * 4;
                            if (((f | flags[i]) & FNoise) != 0) s -= 300;
                            if ((flags[i] & FHidden) != 0) s -= 60;
                            switch ((Cat)cat[i])
                            {
                                case Cat.Folder: s += 80; break;
                                case Cat.Doc: case Cat.Program: s += 60; break;
                                case Cat.Image: case Cat.Video: case Cat.Audio: s += 30; break;
                            }
                            top.Push(((long)s << 32) | (uint)(int.MaxValue - i));
                        }
                    }
                    return top;
                }, delegate(Top top)
                {
                    lock (all) { all.Total += top.Total; for (int k = 0; k < top.N; k++) all.Push(top.H[k]); }
                });
                if (cancelled()) return null;

                long[] best = new long[all.N];
                Array.Copy(all.H, best, all.N);
                Array.Sort(best);
                Array.Reverse(best);
                res.Total = all.Total;
                foreach (long v in best)
                {
                    int i = int.MaxValue - (int)(uint)v;
                    Hit h = new Hit();
                    h.Path = PathOf(i);
                    h.Name = parent[i] < 0 ? h.Path : Name(i);
                    h.Dir = parent[i] < 0 ? "" : PathOf(parent[i]);
                    h.IsDir = (flags[i] & FDir) != 0;
                    h.Cat = (Cat)cat[i];
                    h.Score = (int)(v >> 32);
                    res.Hits.Add(h);
                }
                return res;
            }
            finally { Lock.ExitReadLock(); }
        }

        // ---------- Lưu / nạp ----------

        public FileIndex Compact()
        {
            FileIndex n = new FileIndex();
            n.Full = Full;
            int[] map = new int[Count];
            int k = 0;
            for (int i = 0; i < Count; i++) map[i] = Reachable(i) ? k++ : -1;
            n.parent = new int[k + 1024]; n.foldOff = new int[k + 1024]; n.origOff = new int[k + 1024];
            n.foldLen = new ushort[k + 1024]; n.origLen = new ushort[k + 1024];
            n.flags = new byte[k + 1024]; n.cat = new byte[k + 1024];
            n.fold = new byte[foldPos + 1024]; n.orig = new byte[origPos + 1024];
            for (int i = 0; i < Count; i++)
            {
                int j = map[i];
                if (j < 0) continue;
                n.parent[j] = parent[i] < 0 ? -1 : map[parent[i]];
                n.flags[j] = flags[i]; n.cat[j] = cat[i];
                n.foldLen[j] = foldLen[i]; n.origLen[j] = origLen[i];
                Buffer.BlockCopy(fold, foldOff[i], n.fold, n.foldPos, foldLen[i]);
                n.foldOff[j] = n.foldPos; n.foldPos += foldLen[i];
                if (origOff[i] < 0) n.origOff[j] = -1;
                else
                {
                    Buffer.BlockCopy(orig, origOff[i], n.orig, n.origPos, origLen[i]);
                    n.origOff[j] = n.origPos; n.origPos += origLen[i];
                }
            }
            n.Count = k;
            foreach (Volume v in Volumes)
            {
                Volume w = new Volume();
                w.Root = v.Root; w.Serial = v.Serial; w.JournalId = v.JournalId; w.NextUsn = v.NextUsn;
                w.RootIndex = map[v.RootIndex];
                foreach (KeyValuePair<ulong, int> e in v.Dirs) if (map[e.Value] >= 0) w.Dirs[e.Key] = map[e.Value];
                n.Volumes.Add(w);
            }
            return n;
        }

        static void WriteArr(Stream s, Array a, int bytes, byte[] buf)
        {
            for (int o = 0; o < bytes; )
            {
                int n = Math.Min(buf.Length, bytes - o);
                Buffer.BlockCopy(a, o, buf, 0, n);
                s.Write(buf, 0, n); o += n;
            }
        }
        static void ReadArr(Stream s, Array a, int bytes, byte[] buf)
        {
            for (int o = 0; o < bytes; )
            {
                int n = s.Read(buf, 0, Math.Min(buf.Length, bytes - o));
                if (n <= 0) throw new EndOfStreamException();
                Buffer.BlockCopy(buf, 0, a, o, n); o += n;
            }
        }

        // Gọi từ luồng cập nhật (luồng duy nhất ghi vào chỉ mục)
        public void Save(string file)
        {
            string t = file + ".tmp";
            byte[] buf = new byte[1 << 20];
            using (FileStream s = new FileStream(t, FileMode.Create, FileAccess.Write, FileShare.None, 4096))
            using (BinaryWriter w = new BinaryWriter(s))
            {
                w.Write(Magic); w.Write(Version); w.Write(Full); w.Write(Count); w.Write(DeadCount); w.Write(foldPos); w.Write(origPos);
                w.Write(Volumes.Count);
                foreach (Volume v in Volumes)
                {
                    w.Write(v.Root); w.Write(v.Serial); w.Write(v.JournalId); w.Write(v.NextUsn); w.Write(v.RootIndex); w.Write(v.Dirs.Count);
                    foreach (KeyValuePair<ulong, int> e in v.Dirs) { w.Write(e.Key); w.Write(e.Value); }
                }
                w.Flush();
                WriteArr(s, parent, Count * 4, buf); WriteArr(s, foldOff, Count * 4, buf); WriteArr(s, origOff, Count * 4, buf);
                WriteArr(s, foldLen, Count * 2, buf); WriteArr(s, origLen, Count * 2, buf);
                WriteArr(s, flags, Count, buf); WriteArr(s, cat, Count, buf);
                WriteArr(s, fold, foldPos, buf); WriteArr(s, orig, origPos, buf);
                w.Write(Magic);
            }
            if (File.Exists(file)) File.Replace(t, file, null);
            else File.Move(t, file);
        }

        // Trả null nếu file không có hoặc hỏng
        public static FileIndex Load(string file)
        {
            try
            {
                if (!File.Exists(file)) return null;
                byte[] buf = new byte[1 << 20];
                using (FileStream s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                using (BinaryReader r = new BinaryReader(s))
                {
                    if (r.ReadInt32() != Magic || r.ReadInt32() != Version) return null;
                    FileIndex x = new FileIndex();
                    x.Full = r.ReadBoolean(); x.Count = r.ReadInt32(); x.DeadCount = r.ReadInt32(); x.foldPos = r.ReadInt32(); x.origPos = r.ReadInt32();
                    int n = x.Count;
                    if (n < 0 || x.foldPos < 0 || x.origPos < 0 || (long)n * 18 + x.foldPos + x.origPos > s.Length) return null;
                    int vc = r.ReadInt32();
                    for (int k = 0; k < vc; k++)
                    {
                        Volume v = new Volume();
                        v.Root = r.ReadString(); v.Serial = r.ReadUInt32(); v.JournalId = r.ReadUInt64(); v.NextUsn = r.ReadInt64(); v.RootIndex = r.ReadInt32();
                        int dc = r.ReadInt32();
                        if (dc < 0 || dc > n || v.RootIndex < 0 || v.RootIndex >= n) return null;
                        v.Dirs = new Dictionary<ulong, int>(dc);
                        for (int d = 0; d < dc; d++)
                        {
                            ulong key = r.ReadUInt64(); int val = r.ReadInt32();
                            if (val < 0 || val >= n) return null;
                            v.Dirs[key] = val;
                        }
                        x.Volumes.Add(v);
                    }
                    int cap = n + 1024;
                    x.parent = new int[cap]; x.foldOff = new int[cap]; x.origOff = new int[cap];
                    x.foldLen = new ushort[cap]; x.origLen = new ushort[cap]; x.flags = new byte[cap]; x.cat = new byte[cap];
                    x.fold = new byte[x.foldPos + 65536]; x.orig = new byte[x.origPos + 65536];
                    ReadArr(s, x.parent, n * 4, buf); ReadArr(s, x.foldOff, n * 4, buf); ReadArr(s, x.origOff, n * 4, buf);
                    ReadArr(s, x.foldLen, n * 2, buf); ReadArr(s, x.origLen, n * 2, buf);
                    ReadArr(s, x.flags, n, buf); ReadArr(s, x.cat, n, buf);
                    ReadArr(s, x.fold, x.foldPos, buf); ReadArr(s, x.orig, x.origPos, buf);
                    if (r.ReadInt32() != Magic) return null;
                    // Tìm kiếm dùng con trỏ thô nên phải chắc mọi vị trí đều hợp lệ
                    for (int i = 0; i < n; i++)
                    {
                        if (x.parent[i] < -1 || x.parent[i] >= n) return null;
                        if (x.foldOff[i] < 0 || (long)x.foldOff[i] + x.foldLen[i] > x.foldPos) return null;
                        if (x.origOff[i] < 0 ? x.origLen[i] > x.foldLen[i] : (long)x.origOff[i] + x.origLen[i] > x.origPos) return null;
                    }
                    foreach (Volume v in x.Volumes) if (x.parent[v.RootIndex] != -1) return null;
                    return x;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (FormatException) { return null; }
        }
    }
}
