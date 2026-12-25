using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("SuperFind")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace SuperFind
{
    static class Program
    {
        public static bool StartHidden, Snapshot;
        [System.Runtime.InteropServices.DllImport("user32")] static extern bool AllowSetForegroundWindow(int pid);

        // (không tham số)          mở cửa sổ; nếu đang chạy sẵn thì gọi cửa sổ đó lên
        // --hidden                 chạy ngầm ở khay hệ thống
        // --index <file>           quét toàn máy rồi thoát (được gọi với quyền quản trị)
        // --snap <chỉ mục> <png> <bộ lọc> <từ khoá> <ảnh nền> <light|dark|solid>   chụp giao diện để kiểm thử
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--index") return Engine.BuildFull(args[1]);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 7 && args[0] == "--snap") return Snap(args);

            EventWaitHandle ev = null;
            using (EventWaitHandle ack = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SuperFind.Ack"))
            {
                // Đã có bản đang chạy thì nhờ nó hiện lên; nếu bản đó đang thoát thì đợi nó xong rồi chạy thay
                for (int i = 0; i < 24; i++)
                {
                    bool first;
                    ev = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SuperFind.Show", out first);
                    if (first) break;
                    AllowSetForegroundWindow(-1);
                    ev.Set();
                    bool shown = ack.WaitOne(500);
                    ev.Close(); ev = null;
                    if (shown) return 0;
                }
                if (ev == null) return 1;
                StartHidden = args.Length == 1 && args[0] == "--hidden";
                Engine engine = new Engine();
                engine.Start();
                AppList apps = new AppList();
                apps.RefreshIfOld();
                MainForm f = new MainForm(engine, apps);
                Thread t = new Thread(delegate()
                {
                    while (true)
                    {
                        ev.WaitOne();
                        if (f.Quitting) return;
                        try { f.BeginInvoke((Action)delegate { f.Reveal(); ack.Set(); }); }
                        catch (InvalidOperationException) { return; }
                    }
                });
                t.IsBackground = true; t.Start();
                if (!StartHidden) f.Load += delegate { f.BeginInvoke((Action)f.Reveal); };
                Application.Run(f);
                ev.Close();
            }
            return 0;
        }

        static int Snap(string[] a)
        {
            Snapshot = true;
            Engine e = new Engine();
            e.UseForTest(FileIndex.Load(a[1]));
            AppList apps = new AppList();
            apps.Load();
            using (Bitmap desk = new Bitmap(a[5]))
            using (MainForm f = new MainForm(e, apps, Theme.Make(a[6] == "dark", a[6] == "solid")))
            using (Bitmap b = f.Snap(a[4], (Filter)int.Parse(a[3]), desk)) b.Save(a[2], ImageFormat.Png);
            return 0;
        }
    }
}
