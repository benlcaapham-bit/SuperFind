using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace SuperFind
{
    // Tests.exe <thư mục làm việc>          : chạy kiểm thử (chỉ tạo/chuyển file trong thư mục đó, không xoá gì)
    // Tests.exe bench <file chỉ mục>        : đo tốc độ trên máy thật
    static class Tests
    {
        static int fails;
        static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fails++; }
        static readonly Func<bool> No = delegate() { return false; };
        static SearchResult Find(FileIndex ix, string q, Filter f) { return ix.Search(Query.Parse(q, f), 500, No); }
        static bool Has(FileIndex ix, string q, string path)
        {
            foreach (Hit h in Find(ix, q, Filter.All).Hits) if (h.Path == path) return true;
            return false;
        }
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool CreateHardLinkW(string n, string e, IntPtr s);

        static int Main(string[] a)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            if (a.Length == 2 && a[0] == "bench") { Bench(a[1]); return 0; }
            string work = Path.Combine(Path.GetFullPath(a[0]), "tn_test_" + DateTime.Now.ToString("HHmmss"));
            Directory.CreateDirectory(work);
            Unit(work); Live(work); GlassTest();
            Console.WriteLine(fails == 0 ? "TẤT CẢ ĐẠT" : fails + " LỖI");
            return fails;
        }

        static void Unit(string work)
        {
            Check(Folder.Fold("Báo Cáo ĐỢT Ưu tiên") == "bao cao dot uu tien", "bỏ dấu tiếng Việt");
            Check(Folder.Fold("Ba\u0301o") == "bao", "bỏ dấu dạng tổ hợp (NFD)");
            Check(Folder.Fold("한글日本😀") == "한글日本😀", "giữ chữ Hàn/Nhật/emoji");
            FileIndex ix = new FileIndex();
            int c = ix.Add(-1, "C:", 0x10);
            Volume v = new Volume(); v.Root = "C:\\"; v.RootIndex = c; v.Dirs[5] = c; ix.Volumes.Add(v);
            int proj = ix.Add(c, "Dự Án", 0x10);
            ix.Add(proj, "Báo cáo tháng 5.docx", 0);
            ix.Add(proj, "xbáo cáo.docx", 0);
            ix.Add(c, "báo cáo.docx", 0);
            int rb = ix.Add(c, "$Recycle.Bin", 0x16);
            ix.Add(rb, "báo cáo xoá.docx", 0);
            ix.Add(proj, "😀 ảnh.PNG", 0);
            SearchResult r = Find(ix, "bao cao", Filter.All);
            Check(r.Total == 3, "không tính thùng rác, tổng = 3 (" + r.Total + ")");
            Check(r.Hits[0].Name == "báo cáo.docx", "trùng khớp đứng đầu");
            Check(r.Hits[1].Path == @"C:\Dự Án\Báo cáo tháng 5.docx", "đầu tên đứng trước giữa từ");
            Check(Find(ix, "báo dự", Filter.All).Total == 2, "từ khoá khớp cả tên thư mục cha");
            Check(Find(ix, "\"cao thang\"", Filter.All).Total == 1, "cụm trong ngoặc kép");
            Check(Find(ix, "*.png", Filter.All).Total == 1 && Find(ix, "anh", Filter.Images).Total == 1, "đuôi file và bộ lọc ảnh");
            Check(Find(ix, "zzz", Filter.All).Total == 0 && Find(ix, "  ", Filter.All).Total == 0, "không có kết quả / rỗng");
            ix.Kill(proj);
            Check(Find(ix, "bao cao", Filter.All).Total == 1, "xoá thư mục thì con biến mất");
            string t = Path.Combine(work, "index.bin");
            ix.Compact().Save(t);
            FileIndex y = FileIndex.Load(t);
            Check(y != null && Find(y, "bao cao", Filter.All).Hits[0].Path == @"C:\báo cáo.docx", "nén + lưu + nạp");
            byte[] b = File.ReadAllBytes(t);
            Array.Resize(ref b, b.Length - 9); File.WriteAllBytes(t, b);
            Check(FileIndex.Load(t) == null, "file chỉ mục cụt bị từ chối");
            Random rnd = new Random(1); int crash = 0;
            ix.Save(t); byte[] good = File.ReadAllBytes(t);
            for (int k = 0; k < 2000; k++)
            {
                byte[] m = (byte[])good.Clone();
                for (int z = 0; z < 4; z++) m[8 + rnd.Next(m.Length - 8)] = (byte)rnd.Next(256);
                File.WriteAllBytes(t, m);
                try { FileIndex q = FileIndex.Load(t); if (q != null) Find(q, "bao", Filter.All); }
                catch (Exception e) { if (crash++ == 0) Console.WriteLine(e); }
            }
            Check(crash == 0, "2000 file chỉ mục hỏng ngẫu nhiên không làm sập (" + crash + ")");
        }

        // Thay đổi file thật trong thư mục thử và để nhật ký NTFS cập nhật chỉ mục
        static void Live(string root)
        {
            Directory.CreateDirectory(root + @"\w\a\sub\deep"); File.WriteAllText(root + @"\w\a\sub\deep\qzxold.txt", "x");
            Directory.CreateDirectory(root + @"\w\b");
            Directory.CreateDirectory(root + @"\outside");
            string drive = Path.GetPathRoot(root);
            FileIndex ix = new FileIndex();
            Volume v = new Volume(); v.Root = drive; v.Serial = Scanner.Serial(drive);
            JournalInfo ji; using (var h = Native.OpenRoot(drive)) Native.QueryJournal(h, out ji);
            v.JournalId = ji.Id; v.NextUsn = ji.Next;
            v.RootIndex = ix.Add(-1, drive.TrimEnd('\\'), 0x10); ulong id; Native.RootId(drive, out id); v.Dirs[id] = v.RootIndex; ix.Volumes.Add(v);
            // Chỉ nối đúng nhánh tới thư mục w; gỡ các thư mục trung gian khỏi bản đồ để không theo dõi chúng
            int cur = v.RootIndex; string p = drive;
            List<Entry> es = new List<Entry>(); byte[] buf = new byte[65536];
            foreach (string part in (root + @"\w").Substring(drive.Length).Split('\\'))
            {
                Native.EnumDir(p, es, buf);
                bool ok = false;
                foreach (Entry e in es)
                    if (string.Equals(e.Name, part, StringComparison.OrdinalIgnoreCase)) { v.Dirs.Clear(); cur = ix.Add(cur, e.Name, e.Attr); v.Dirs[e.Id] = cur; p = Path.Combine(p, e.Name); ok = true; break; }
                if (!ok) { Check(false, "không lần ra thư mục thử: " + part); return; }
            }
            string w = p;
            Updater up = new Updater(ix);
            up.Sync(new HashSet<int> { cur });
            Check(Has(ix, "qzxold", w + @"\a\sub\deep\qzxold.txt"), "quét cây thư mục");
            File.WriteAllText(w + @"\b\qzxnew.txt", "1"); up.Tick();
            Check(Has(ix, "qzxnew", w + @"\b\qzxnew.txt"), "file mới xuất hiện");
            File.Move(w + @"\b\qzxnew.txt", w + @"\b\qzxren.txt"); up.Tick();
            Check(Has(ix, "qzxren", w + @"\b\qzxren.txt") && Find(ix, "qzxnew", Filter.All).Total == 0, "đổi tên file");
            Directory.Move(w + @"\a\sub", w + @"\b\qzxsub"); up.Tick();
            Check(Has(ix, "qzxold", w + @"\b\qzxsub\deep\qzxold.txt") && Find(ix, "qzxold", Filter.All).Total == 1, "chuyển thư mục kèm nội dung");
            Directory.Move(w + @"\b\qzxsub", w + @"\a\qzxs2"); File.WriteAllText(w + @"\a\qzxs2\deep\qzxin.txt", ""); Directory.Move(w + @"\a", w + @"\a2"); up.Tick(); up.Tick();
            Check(Has(ix, "qzxin", w + @"\a2\qzxs2\deep\qzxin.txt") && Has(ix, "qzxold", w + @"\a2\qzxs2\deep\qzxold.txt"), "chuyển lồng nhau cùng lúc có file mới");
            Directory.CreateDirectory(w + @"\n1\n2\n3"); File.WriteAllText(w + @"\n1\n2\n3\qzxdeep.txt", ""); up.Tick();
            Check(Has(ix, "qzxdeep", w + @"\n1\n2\n3\qzxdeep.txt"), "cây thư mục mới nhiều tầng");
            CreateHardLinkW(w + @"\b\qzxhard.txt", w + @"\n1\n2\n3\qzxdeep.txt", IntPtr.Zero); up.Tick();
            Check(Has(ix, "qzxhard", w + @"\b\qzxhard.txt"), "hard link");
            Directory.Move(w + @"\a2", root + @"\outside\a2"); up.Tick();
            Check(Find(ix, "qzxold", Filter.All).Total == 0 && Find(ix, "qzxin", Filter.All).Total == 0, "cả cây rời đi thì biến khỏi kết quả");
            File.WriteAllText(root + @"\outside\a2\qzxs2\deep\qzxaway.txt", ""); up.Tick();
            Directory.Move(root + @"\outside\a2", w + @"\back"); up.Tick();
            Check(Has(ix, "qzxold", w + @"\back\qzxs2\deep\qzxold.txt") && Has(ix, "qzxaway", w + @"\back\qzxs2\deep\qzxaway.txt"), "cây quay lại, kèm file thêm lúc vắng");
            // Đổi tên rồi tạo lại cùng tên, trong cùng một nhịp
            Directory.CreateDirectory(w + @"\p\proj\lib"); File.WriteAllText(w + @"\p\proj\lib\qzxreal.txt", ""); up.Tick();
            File.WriteAllText(w + @"\p\proj\qzxlate.txt", ""); Directory.Move(w + @"\p\proj", w + @"\p\proj_old");
            Directory.CreateDirectory(w + @"\p\proj\lib"); File.WriteAllText(w + @"\p\proj\lib\qzxfresh.txt", ""); up.Tick(); up.Tick();
            Check(Has(ix, "qzxreal", w + @"\p\proj_old\lib\qzxreal.txt") && Has(ix, "qzxlate", w + @"\p\proj_old\qzxlate.txt") && Find(ix, "qzxlate", Filter.All).Total == 1
                && Has(ix, "qzxfresh", w + @"\p\proj\lib\qzxfresh.txt") && Find(ix, "qzxfresh", Filter.All).Total == 1, "đổi tên rồi tạo lại cùng tên");
            // Thay hẳn bằng thư mục mới cùng tên
            Directory.Move(w + @"\p\proj", root + @"\outside\proj"); Directory.CreateDirectory(w + @"\p\proj\lib"); File.WriteAllText(w + @"\p\proj\lib\qzxthird.txt", ""); up.Tick();
            Check(Has(ix, "qzxthird", w + @"\p\proj\lib\qzxthird.txt") && Find(ix, "qzxfresh", Filter.All).Total == 0, "thay thư mục cùng tên");
            // Đổi tên 5 tầng lồng nhau cùng lúc
            Directory.CreateDirectory(w + @"\k1\k2\k3\k4\k5"); up.Tick();
            Directory.Move(w + @"\k1", w + @"\j1"); Directory.Move(w + @"\j1\k2", w + @"\j1\j2"); Directory.Move(w + @"\j1\j2\k3", w + @"\j1\j2\j3");
            Directory.Move(w + @"\j1\j2\j3\k4", w + @"\j1\j2\j3\j4"); Directory.Move(w + @"\j1\j2\j3\j4\k5", w + @"\j1\j2\j3\j4\j5");
            File.WriteAllText(w + @"\j1\j2\j3\j4\j5\qzxnest.txt", ""); up.Tick();
            Check(Has(ix, "qzxnest", w + @"\j1\j2\j3\j4\j5\qzxnest.txt"), "đổi tên 5 tầng lồng nhau");
            int before = ix.DeadCount; ix.RecountDead();
            Check(ix.DeadCount >= before, "đếm rác gồm cả cây con (" + before + " -> " + ix.DeadCount + ")");
            for (int i = 0; i < 3000; i++) File.WriteAllText(w + @"\b\qzxbulk" + i, "");
            Stopwatch sw = Stopwatch.StartNew(); up.Tick(); long ms = sw.ElapsedMilliseconds;
            Check(Find(ix, "qzxbulk", Filter.All).Total == 3000, "3000 file mới (" + ms + " ms)");
        }

        // Chữ phải đọc được trên mọi hình nền, kể cả dòng đang chọn
        static void GlassTest()
        {
            const int W = 760, H = 616;
            int m = Glass.Margin(1);
            System.Drawing.Color[][] walls = {
                new[] { System.Drawing.Color.White, System.Drawing.Color.White }, new[] { System.Drawing.Color.Black, System.Drawing.Color.Black },
                new[] { System.Drawing.Color.Black, System.Drawing.Color.White }, new[] { System.Drawing.Color.Blue, System.Drawing.Color.Yellow },
                new[] { System.Drawing.Color.Red, System.Drawing.Color.Cyan }, new[] { System.Drawing.Color.Lime, System.Drawing.Color.Magenta }, new[] { System.Drawing.Color.Gray, System.Drawing.Color.DarkOrange } };
            foreach (bool dark in new[] { false, true })
            {
                double worst = 99; long ms = 0;
                foreach (System.Drawing.Color[] c in walls)
                    using (var b = new System.Drawing.Bitmap(W + 2 * m, H + 2 * m, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(b)) using (var br = new System.Drawing.SolidBrush(c[1])) { g.Clear(c[0]); g.FillRectangle(br, 200, 150, 380, 300); }
                        Theme t = Theme.Make(dark, false);
                        Stopwatch sw = Stopwatch.StartNew();
                        Glass gl = new Glass(b, W, H, 1, t);
                        gl.Render(H, 32).Dispose();
                        ms = sw.ElapsedMilliseconds;
                        for (int y = 30; y < H - 30; y += 9) for (int x = 30; x < W - 30; x += 9)
                        {
                            var p = gl.At(x, y); double a = t.Select.A / 255.0;
                            var s = System.Drawing.Color.FromArgb((int)(p.R * (1 - a) + t.Select.R * a), (int)(p.G * (1 - a) + t.Select.G * a), (int)(p.B * (1 - a) + t.Select.B * a));
                            foreach (var ink in new[] { t.Text, t.Dim, t.Accent }) worst = Math.Min(worst, Math.Min(Glass.Contrast(ink, p), Glass.Contrast(ink, s)));
                        }
                    }
                Check(worst >= 4.5, "chữ trên kính " + (dark ? "tối" : "sáng") + ": tương phản thấp nhất " + worst.ToString("0.0") + ":1 (dựng kính " + ms + " ms)");
            }
        }

        static void Bench(string file)
        {
            Stopwatch sw = Stopwatch.StartNew();
            FileIndex ix = FileIndex.Load(file);
            if (ix != null) Console.WriteLine("Nạp: " + sw.ElapsedMilliseconds + " ms");
            else
            {
                ix = new FileIndex();
                Scanner.Build(ix, Scanner.FixedDrives(), No);
                Console.WriteLine("Quét lần đầu: " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s");
                sw.Restart(); ix.Save(file); Console.WriteLine("Lưu: " + sw.ElapsedMilliseconds + " ms, " + new FileInfo(file).Length / 1048576 + " MB");
            }
            Console.WriteLine("Số mục: " + ix.Live + ", nối tiếp được: " + Updater.CanResume(ix));
            Updater up = new Updater(ix);
            sw.Restart(); bool ok = up.Tick(); Console.WriteLine("Bắt kịp thay đổi: " + sw.ElapsedMilliseconds + " ms " + ok);
            sw.Restart(); up.Tick(); Console.WriteLine("Nhịp tiếp: " + sw.ElapsedMilliseconds + " ms");
            Find(ix, "warm", Filter.All);
            foreach (string q in new[] { "a", "e", "report", "bao cao", "chrome", ".pdf", "users docx", "khongtontai123" })
            {
                double best = 1e9, sum = 0; SearchResult r = null;
                for (int i = 0; i < 10; i++) { sw.Restart(); r = Find(ix, q, Filter.All); double t = sw.Elapsed.TotalMilliseconds; best = Math.Min(best, t); sum += t; }
                Console.WriteLine(string.Format("{0,-16} {1,8} kết quả  tb {2,6:0.0} ms  nhanh nhất {3,6:0.0} ms", q, r.Total, sum / 10, best));
            }
            GC.Collect(); Console.WriteLine("RAM: " + Process.GetCurrentProcess().PrivateMemorySize64 / 1048576 + " MB");
        }
    }
}
