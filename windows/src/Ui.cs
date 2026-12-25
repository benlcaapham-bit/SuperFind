using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SuperFind
{
    // Danh sách kết quả tự vẽ: chỉ vẽ dòng đang thấy.
    class ResultList : Control
    {
        const TextFormatFlags Tf = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        public List<Hit> Items = new List<Hit>();
        public string[] Words = new string[0];
        public string EmptyText = "";
        public Theme Theme;
        Bitmap glass, fadeTop, fadeBottom;   // mảnh kính ngay sau danh sách và hai dải mờ ở mép cuộn
        public IconLoader Icons;
        public event Action<Hit> Activated;
        public event Action<Hit, Point> Menu;
        readonly float z;
        readonly Font nameFont, dimFont;
        int top, sel, wheel;
        int dragBar = -1;

        public ResultList(float scale, Theme t)
        {
            z = scale; Theme = t;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            nameFont = new Font("Segoe UI", 11.25f); dimFont = new Font("Segoe UI", 9f);
            BackColor = t.Back;
        }

        int S(int v) { return (int)Math.Round(v * z); }
        int RowH { get { return S(52); } }
        int Rows { get { return Math.Max(1, Height / RowH); } }
        int MaxTop { get { return Math.Max(0, Items.Count - Rows); } }
        public Hit Selected { get { return sel >= 0 && sel < Items.Count ? Items[sel] : null; } }

        // Thay cho đường kẻ ngang: nội dung tan dần vào kính ở mép cuộn
        public void SetBackground(Bitmap whole)
        {
            Rectangle r = Rectangle.Intersect(Bounds, new Rectangle(0, 0, whole.Width, whole.Height));
            if (glass != null) { glass.Dispose(); fadeTop.Dispose(); fadeBottom.Dispose(); glass = null; }
            if (r.Width < 1 || r.Height < S(20)) return;
            glass = whole.Clone(r, PixelFormat.Format32bppRgb);
            fadeTop = Strip(0, true); fadeBottom = Strip(glass.Height - S(18), false);
            Invalidate();
        }

        Bitmap Strip(int y, bool top)
        {
            int h = S(18);
            Bitmap b = new Bitmap(glass.Width, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
                for (int i = 0; i < h; i++)
                    using (ImageAttributes a = new ImageAttributes())
                    {
                        float t = (i + 0.5f) / h;
                        a.SetColorMatrix(new ColorMatrix { Matrix33 = top ? 1 - t : t });
                        g.DrawImage(glass, new Rectangle(0, i, glass.Width, 1), 0, y + i, glass.Width, 1, GraphicsUnit.Pixel, a);
                    }
            return b;
        }

        public void SetItems(List<Hit> items, string[] words, bool keep)
        {
            string path = keep && Selected != null ? Selected.Path : null;
            Items = items; Words = words;
            if (!keep) { sel = 0; top = 0; }
            else
            {
                // Làm mới tự động: giữ nguyên chỗ đang cuộn
                int i = path == null ? -1 : items.FindIndex(delegate(Hit h) { return h.Path == path; });
                sel = i >= 0 ? i : Math.Max(0, Math.Min(sel, items.Count - 1));
                top = Math.Min(top, MaxTop);
            }
            Refill();
        }

        void Refill()
        {
            List<Hit> vis = new List<Hit>();
            for (int i = top; i < Items.Count && i <= top + Rows; i++) vis.Add(Items[i]);
            if (Icons != null) Icons.Request(vis);
            Invalidate();
        }

        void Ensure()
        {
            if (sel < top) top = sel;
            if (sel >= top + Rows) top = sel - Rows + 1;
        }

        public void Step(int d)
        {
            if (Items.Count == 0) return;
            sel = Math.Max(0, Math.Min(Items.Count - 1, sel + d));
            Ensure(); Refill();
        }
        public void Page(int d) { Step(d * Rows); }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); top = Math.Min(top, MaxTop); Refill(); }

        public void Wheel(int delta)
        {
            wheel += delta;
            int n = wheel / 40; // 3 dòng mỗi nấc
            wheel -= n * 40;
            if (n != 0) { top = Math.Max(0, Math.Min(MaxTop, top - n)); Refill(); }
        }

        Rectangle Bar()
        {
            if (Items.Count <= Rows) return Rectangle.Empty;
            int h = Math.Max(S(30), Height * Rows / Items.Count);
            return new Rectangle(Width - S(8), (int)((long)(Height - h) * top / Math.Max(1, MaxTop)), S(6), h);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Rectangle b = Bar();
            if (!b.IsEmpty && e.X >= Width - S(12)) { dragBar = b.Contains(b.X, e.Y) ? e.Y - b.Y : b.Height / 2; OnMouseMove(e); return; }
            int i = top + e.Y / RowH;
            if (i >= Items.Count) return;
            sel = i; Invalidate();
            if (e.Button == MouseButtons.Right && Menu != null) Menu(Items[i], e.Location);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragBar < 0) return;
            int room = Math.Max(1, Height - Bar().Height);
            top = Math.Max(0, Math.Min(MaxTop, (int)Math.Round((double)(e.Y - dragBar) * MaxTop / room)));
            Refill();
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragBar = -1; }
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int i = top + e.Y / RowH;
            if (e.Button == MouseButtons.Left && e.X < Width - S(12) && i < Items.Count && Activated != null) Activated(Items[i]);
        }

        static string SizeText(long b)
        {
            if (b < 1024) return b + " B";
            double v = b; string[] u = { "KB", "MB", "GB", "TB" }; int i = -1;
            while (v >= 1024 && i < 3) { v /= 1024; i++; }
            return v.ToString(v < 10 ? "0.0" : "0") + " " + u[i];
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (glass != null) g.DrawImageUnscaled(glass, 0, 0); else g.Clear(Theme.Back);
            if (Items.Count == 0)
            {
                TextRenderer.DrawText(g, EmptyText, nameFont, ClientRectangle, Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                return;
            }
            int h = RowH, ic = S(32), right = S(120), pad = S(12);
            for (int i = top; i < Items.Count && (i - top) * h < Height; i++)
            {
                Hit it = Items[i];
                int y = (i - top) * h;
                if (i == sel) Glass.FillRound(g, Theme.Select, new RectangleF(0, y + 1, Width - S(10), h - 2), S(18));
                Bitmap bmp = Icons == null ? null : Icons.Get(it);
                if (bmp != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(bmp, new Rectangle(pad, y + (h - ic) / 2, ic, ic));
                }
                int x = pad + ic + S(12), w = Width - x - right - S(36);
                Rectangle rn = new Rectangle(x, y + S(6), w, S(22));
                DrawName(g, it.Name, rn, it.Missing ? Theme.Dim : Theme.Text);
                TextRenderer.DrawText(g, it.Dir, dimFont, new Rectangle(x, y + S(28), w, S(18)), Theme.Dim, Tf | TextFormatFlags.PathEllipsis);
                if (it.AppId != null || !it.Loaded) continue;
                Rectangle r1 = new Rectangle(Width - right - S(24), y + S(6), right, S(22)), r2 = new Rectangle(r1.X, y + S(28), right, S(18));
                if (it.Missing) { TextRenderer.DrawText(g, "không còn", dimFont, r1, Theme.Dim, Tf | TextFormatFlags.Right); continue; }
                if (it.Denied) { TextRenderer.DrawText(g, "bị chặn quyền", dimFont, r1, Theme.Dim, Tf | TextFormatFlags.Right); continue; }
                if (it.Time.Year > 1601) TextRenderer.DrawText(g, it.Time.ToString("dd/MM/yyyy HH:mm"), dimFont, r1, Theme.Dim, Tf | TextFormatFlags.Right);
                if (!it.IsDir) TextRenderer.DrawText(g, SizeText(it.Size), dimFont, r2, Theme.Dim, Tf | TextFormatFlags.Right);
            }
            if (glass != null)
            {
                if (top > 0) g.DrawImageUnscaled(fadeTop, 0, 0);
                if (top < MaxTop) g.DrawImageUnscaled(fadeBottom, 0, Height - fadeBottom.Height);
            }
            Rectangle bar = Bar();
            if (!bar.IsEmpty) Glass.FillRound(g, Color.FromArgb(110, Theme.Dim), new RectangleF(bar.X + S(2), bar.Y, S(4), bar.Height), S(2));
        }

        // Chỗ khớp được đổi màu chữ thay vì tô nền. Tên đã bỏ dấu có thể ngắn hơn tên gốc nên phải dò lại vị trí.
        void DrawName(Graphics g, string name, Rectangle r, Color color)
        {
            List<int> pos = new List<int>();
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < name.Length; i++) { char c = Folder.Char(name[i]); if (c != 0) { sb.Append(c); pos.Add(i); } }
            pos.Add(name.Length);
            string f = sb.ToString();
            using (Region hit = new Region(Rectangle.Empty))
            using (Region rest = new Region(r))
            {
                foreach (string w in Words)
                {
                    int p = f.IndexOf(w, StringComparison.Ordinal);
                    if (p < 0) continue;
                    int a = Measure(g, name.Substring(0, pos[p])), b = Measure(g, name.Substring(0, pos[p + w.Length]));
                    if (a >= r.Width) continue;
                    Rectangle m = new Rectangle(r.X + a, r.Y, Math.Min(b, r.Width) - a, r.Height);
                    hit.Union(m); rest.Exclude(m);
                }
                TextFormatFlags fl = Tf | TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsClipping;
                g.SetClip(rest, CombineMode.Replace);
                TextRenderer.DrawText(g, name, nameFont, r, color, fl);
                g.SetClip(hit, CombineMode.Replace);
                TextRenderer.DrawText(g, name, nameFont, r, Theme.Accent, fl);
                g.ResetClip();
            }
        }
        int Measure(Graphics g, string s) { return s.Length == 0 ? 0 : TextRenderer.MeasureText(g, s, nameFont, new Size(int.MaxValue, 100), Tf).Width; }
    }

    class MainForm : Form
    {
        [DllImport("user32")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
        [DllImport("user32")] static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, string l);

        static readonly string[] FilterNames = { "Tất cả", "Ứng dụng", "Thư mục", "Tài liệu", "Ảnh", "Video", "Âm thanh" };
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        readonly Engine engine;
        readonly AppList apps;
        Theme theme;
        readonly float z;
        readonly GlassBox box = new GlassBox();
        readonly ResultList list;
        readonly Rectangle[] tabs = new Rectangle[FilterNames.Length];
        readonly Font tabFont = new Font("Segoe UI Semibold", 9.25f), smallFont = new Font("Segoe UI", 9f), boxFont = new Font("Segoe UI", 17f);
        Rectangle grantArea;
        string status = "";
        bool grantShown;
        int hover = -1;
        // Tấm kính
        readonly Shadow shadow;
        readonly System.Windows.Forms.Timer motion = new System.Windows.Forms.Timer();
        readonly Stopwatch motionClock = new Stopwatch();
        int motionFrom, motionTo;
        Glass glass; Bitmap pane;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ToolStripMenuItem autostart = new ToolStripMenuItem("Khởi động cùng Windows");
        string hotkey = "";
        Filter filter = Filter.All;
        bool granting, shown;
        bool autoSelected; // chữ đang được bôi đen là do app tự chọn lúc mở
        volatile bool quitting;
        int modal;

        // Trao đổi với luồng tìm kiếm
        readonly object gate = new object();
        string wantText; Filter wantFilter;
        string shownText; Filter shownFilter; int shownGen;   // chỉ dùng ở luồng giao diện
        Action<Hit> pending;
        volatile int gen;
        FileIndex seenIndex; int seenChanges = -1, seenApps = -1;
        int lastTotal; double lastMs;

        const int BarH = 64, FullH = 616, ListTop = 106, FootH = 38, Corner = 32;

        public MainForm(Engine engine, AppList apps) : this(engine, apps, Theme.Current()) { }
        public MainForm(Engine engine, AppList apps, Theme look)
        {
            this.engine = engine; this.apps = apps; theme = look;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) z = g.DpiX / 96f;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false; KeyPreview = true; StartPosition = FormStartPosition.Manual;
            Text = "SuperFind"; BackColor = theme.Back; ForeColor = theme.Text;
            Icon = MakeIcon();
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            ClientSize = new Size(S(760), S(BarH));
            shadow = new Shadow(z);

            box.BorderStyle = BorderStyle.None; box.Font = boxFont;
            box.BackColor = theme.Back; box.ForeColor = theme.Text;
            box.SetBounds(S(58), (S(BarH) - box.PreferredHeight) / 2, S(760 - 58 - 28), box.PreferredHeight);
            box.TextChanged += delegate { pending = null; autoSelected = false; box.Invalidate(); Fit(); Ask(); };
            box.MouseDown += delegate { autoSelected = false; };
            Controls.Add(box);

            int x = S(20);
            for (int i = 0; i < tabs.Length; i++)
            {
                int w = TextRenderer.MeasureText(FilterNames[i], tabFont).Width + S(16);
                tabs[i] = new Rectangle(x, S(66), w, S(28)); x += w;
            }

            list = new ResultList(z, theme);
            list.SetBounds(S(12), S(ListTop), S(760 - 24 + 6), S(FullH - ListTop - FootH));
            list.Icons = new IconLoader(S(32), delegate { Post(list.Invalidate); });
            list.Activated += delegate(Hit h) { Open(h, false); };
            list.Menu += ShowMenu;
            Controls.Add(list);
            motion.Interval = 10; motion.Tick += delegate { MotionStep(); };

            box.HandleCreated += delegate { Cue(); };
            BuildTray();
            SetFilter(Filter.All);
            timer.Interval = 1000; timer.Tick += delegate { OnTimer(); }; timer.Start();
            Thread th = new Thread(SearchLoop);
            th.IsBackground = true; th.Priority = ThreadPriority.AboveNormal; th.Start();
        }

        int S(int v) { return (int)Math.Round(v * z); }

        void Cue() { SendMessage(box.Handle, 0x1501, (IntPtr)1, "Tìm ứng dụng, file, thư mục" + (hotkey == "" ? "" : "   ·   " + hotkey)); }

        protected override CreateParams CreateParams
        {
            get { CreateParams p = base.CreateParams; p.ExStyle |= 0x80; return p; } // ẩn khỏi Alt+Tab
        }

        // ---------- Tấm kính ----------

        // Chụp phần màn hình phía sau. Phải gọi khi cửa sổ đang ẩn, nếu không sẽ chụp chính nó.
        void TakeBackdrop()
        {
            int m = Glass.Margin(z), w = Width, h = S(FullH);
            if (theme.Solid) { glass = new Glass(null, w, h, z, theme); return; }
            using (Bitmap b = new Bitmap(w + 2 * m, h + 2 * m, PixelFormat.Format32bppRgb))
            {
                Bitmap use = b;
                try { using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(Left - m, Top - m, 0, 0, b.Size); }
                catch (Win32Exception) { use = null; } // màn hình đang khoá: dùng nền đặc
                glass = new Glass(use, w, h, z, theme);
            }
        }

        // Dựng lại kính theo chiều cao hiện tại
        void Shape()
        {
            if (glass == null) return;
            Bitmap old = pane;
            pane = glass.Render(Height, S(Corner));
            if (old != null) old.Dispose();
            using (GraphicsPath p = Glass.Round(new RectangleF(-0.5f, -0.5f, Width + 1, Height + 1), S(Corner)))
            {
                Region prev = Region;
                Region = new Region(p);
                if (prev != null) prev.Dispose();
            }
            box.SetBackground(pane);
            bool open = Height > S(ListTop + FootH);
            if (open) list.Height = Height - S(ListTop + FootH);
            list.Visible = open;
            if (open) list.SetBackground(pane);
            if (Visible && !Program.Snapshot) shadow.Place(this, S(Corner));
            Invalidate();
        }

        // Chưa gõ gì thì chỉ là một thanh tìm kiếm; gõ vào thì mở rộng xuống dưới
        void Fit()
        {
            int to = S(box.TextLength > 0 ? FullH : BarH);
            if (to == motionTo && (motion.Enabled || Height == to)) return;
            motionFrom = Height; motionTo = to;
            if (!Visible || Program.Snapshot || !SystemInformation.IsMenuAnimationEnabled) { motion.Stop(); Height = to; Shape(); return; }
            motionClock.Restart(); motion.Start();
        }

        // Lò xo tắt dần tới hạn: nhanh lúc đầu, dừng êm, không nảy; gõ/xoá giữa chừng thì đi tiếp từ vị trí hiện tại
        void MotionStep()
        {
            double t = motionClock.Elapsed.TotalSeconds * 30;
            double left = (1 + t) * Math.Exp(-t);
            int h = left < 0.004 ? motionTo : (int)Math.Round(motionTo + (motionFrom - motionTo) * left);
            if (h == motionTo) motion.Stop();
            if (h != Height) { Height = h; Shape(); Update(); }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (pane == null) { g.Clear(theme.Back); return; }
            g.DrawImageUnscaled(pane, 0, 0);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen p = new Pen(theme.Dim, 2.2f * z))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                float cx = S(24), cy = S(BarH) / 2f - S(10);
                g.DrawEllipse(p, cx, cy, 13 * z, 13 * z);
                g.DrawLine(p, cx + 11.5f * z, cy + 11.5f * z, cx + 18 * z, cy + 18 * z);
            }
            if (Height <= S(ListTop + FootH)) return;
            const TextFormatFlags fl = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            Rectangle track = Rectangle.Union(tabs[0], tabs[tabs.Length - 1]);
            Glass.FillRound(g, theme.Track, track, track.Height / 2f);
            for (int i = 0; i < tabs.Length; i++)
            {
                bool on = i == (int)filter;
                if (on || i == hover) Glass.FillRound(g, on ? (theme.Dark ? Color.FromArgb(48, 255, 255, 255) : Color.FromArgb(200, 255, 255, 255)) : theme.Track, Rectangle.Inflate(tabs[i], -S(2), -S(2)), S(12));
                TextRenderer.DrawText(g, FilterNames[i], tabFont, tabs[i], on ? theme.Text : theme.Dim, fl | TextFormatFlags.HorizontalCenter);
            }
            int fy = Height - S(FootH) + S(5), fh = S(22);
            string right = grantShown ? "Cấp quyền xem toàn bộ máy" : "Enter Mở      Ctrl+Enter Thư mục      Ctrl+C Chép";
            int rw = TextRenderer.MeasureText(g, right, smallFont).Width;
            grantArea = new Rectangle(Width - S(26) - rw, fy, rw, fh);
            TextRenderer.DrawText(g, right, smallFont, grantArea, grantShown ? theme.Accent : theme.Dim, fl | TextFormatFlags.Right);
            TextRenderer.DrawText(g, status, smallFont, new Rectangle(S(24), fy, grantArea.X - S(36), fh), theme.Dim, fl | TextFormatFlags.EndEllipsis);
        }

        int TabAt(Point p) { return Array.FindIndex(tabs, delegate(Rectangle r) { return r.Contains(p); }); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = TabAt(e.Location);
            if (h != hover) { hover = h; Invalidate(); }
            Cursor = h >= 0 || (grantShown && grantArea.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hover >= 0) { hover = -1; Invalidate(); } }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int h = TabAt(e.Location);
            if (h >= 0) SetFilter((Filter)h);
            else if (grantShown && grantArea.Contains(e.Location)) GrantFull();
            box.Focus();
        }

        public static Icon MakeIcon()
        {
            using (Bitmap b = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(b))
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(20, 98, 208)))
                using (Pen p = new Pen(Color.White, 3.6f))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillEllipse(bg, 0, 0, 31, 31);
                    p.StartCap = p.EndCap = LineCap.Round;
                    g.DrawEllipse(p, 8, 8, 11, 11);
                    g.DrawLine(p, 18, 18, 23.5f, 23.5f);
                }
                return Icon.FromHandle(b.GetHicon());
            }
        }

        // ---------- Khay hệ thống, phím tắt ----------

        void BuildTray()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Items.Add("Mở SuperFind", null, delegate { Reveal(); });
            m.Items.Add("Quét toàn bộ máy (quyền quản trị)…", null, delegate { GrantFull(); });
            m.Items.Add("Quét lại", null, delegate { engine.Rescan(); });
            autostart.Click += delegate { ToggleAutostart(); };
            m.Items.Add(autostart);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Thoát", null, delegate { Quit(); });
            m.Opening += delegate { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) autostart.Checked = k != null && k.GetValue("SuperFind") != null; };
            tray.ContextMenuStrip = m;
            tray.Icon = Icon; tray.Text = "SuperFind";
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Reveal(); };
        }

        void ToggleAutostart()
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (autostart.Checked) k.DeleteValue("SuperFind", false);
                else k.SetValue("SuperFind", "\"" + Application.ExecutablePath + "\" --hidden");
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!Program.Snapshot)
            {
                tray.Visible = true; hotkey = "";
                if (RegisterHotKey(Handle, 1, 0x4001, 0x20)) hotkey = "Alt+Space";
                else if (RegisterHotKey(Handle, 1, 0x4006, 0x20)) hotkey = "Ctrl+Shift+Space";
                tray.Text = "SuperFind" + (hotkey == "" ? "" : " – " + hotkey);
                Cue();
            }
        }

        protected override void OnHandleDestroyed(EventArgs e) { UnregisterHotKey(Handle, 1); base.OnHandleDestroyed(e); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x133 && box.Color(ref m)) return;
            if (m.Msg == 0x312) { if (Visible && ContainsFocus) HideNow(); else Reveal(); return; }
            base.WndProc(ref m);
        }

        // Không hiện cửa sổ lúc khởi động ẩn, nhưng vẫn tạo handle để nhận phím tắt
        protected override void SetVisibleCore(bool v)
        {
            if (v && !shown && Program.StartHidden) { if (!IsHandleCreated) CreateHandle(); v = false; }
            base.SetVisibleCore(v);
        }

        public void Reveal()
        {
            shown = true;
            if (!Visible)
            {
                Rectangle a = Screen.FromPoint(Cursor.Position).WorkingArea;
                Location = new Point(a.X + (a.Width - Width) / 2, a.Y + Math.Max(0, (a.Height - S(FullH)) / 3));
                Theme now = Theme.Current();
                if (now.Dark != theme.Dark || now.Solid != theme.Solid) { theme = list.Theme = now; box.ForeColor = now.Text; box.BackColor = now.Back; }
                motion.Stop();
                Height = motionTo = S(box.TextLength > 0 ? FullH : BarH);
                TakeBackdrop();
                Shape();
            }
            engine.Fast = true; apps.RefreshIfOld();
            Show(); WindowState = FormWindowState.Normal;
            shadow.Place(this, S(Corner));
            SetForegroundWindow(Handle); Activate();
            box.Focus(); box.SelectAll(); autoSelected = true;
            OnTimer();
        }

        void HideNow() { engine.Fast = false; motion.Stop(); Hide(); shadow.Hide(); glass = null; }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (modal == 0 && !quitting && !Program.Snapshot) HideNow();
        }

        void Quit() { quitting = true; Close(); }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideNow(); return; }
            base.OnFormClosing(e);
            // Tắt máy vẫn có thể bị người dùng huỷ, nên ở đây chỉ lưu chứ chưa dừng gì
            if (e.CloseReason == CloseReason.WindowsShutDown) engine.SaveSoon();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            quitting = true;
            base.OnFormClosed(e);
            tray.Visible = false;
            shadow.Close();
            engine.Stop();
        }

        public bool Quitting { get { return quitting; } }

        // ---------- Bàn phím ----------

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            switch (k)
            {
                case Keys.Escape: HideNow(); return true;
                case Keys.Down: list.Step(1); return true;
                case Keys.Up: list.Step(-1); return true;
                case Keys.PageDown: list.Page(1); return true;
                case Keys.PageUp: list.Page(-1); return true;
                case Keys.Tab: SetFilter((Filter)(((int)filter + 1) % tabs.Length)); return true;
                case Keys.Shift | Keys.Tab: SetFilter((Filter)(((int)filter + tabs.Length - 1) % tabs.Length)); return true;
                case Keys.Enter: OnCurrent(delegate(Hit h) { Open(h, false); }); return true;
                case Keys.Control | Keys.Enter: OnCurrent(RevealItem); return true;
                case Keys.Control | Keys.C:
                    if (box.SelectionLength > 0 && !autoSelected) break;
                    OnCurrent(CopyPath); return true;
                case Keys.Control | Keys.Back: box.Clear(); return true;
            }
            return base.ProcessCmdKey(ref msg, k);
        }

        // Kết quả của từ vừa gõ có thể chưa về: khi đó đợi rồi mới làm, để không mở nhầm mục của lần tìm trước
        void OnCurrent(Action<Hit> a)
        {
            if (shownGen != gen) { pending = a; return; }
            if (list.Selected != null) a(list.Selected);
        }

        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); list.Wheel(e.Delta); }

        // ---------- Hành động ----------

        void Try(Action a)
        {
            try { a(); }
            catch (Win32Exception ex) { if (ex.NativeErrorCode != 1223) Fail(ex); } // 1223 = người dùng bấm Không ở hộp thoại quyền
            catch (IOException ex) { Fail(ex); }
            catch (UnauthorizedAccessException ex) { Fail(ex); }
            catch (ExternalException ex) { Fail(ex); } // gồm cả lỗi COM và bộ nhớ tạm đang bị khoá
            catch (ArgumentException ex) { Fail(ex); }
        }

        void Fail(Exception ex)
        {
            modal++;
            try { MessageBox.Show(this, ex.Message, "SuperFind", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            finally { modal--; }
        }

        void Open(Hit h, bool admin) { Try(delegate { ShellOps.Open(h, admin); HideNow(); }); }
        void RevealItem(Hit h) { Try(delegate { ShellOps.Reveal(h); HideNow(); }); }
        void CopyPath(Hit h) { Try(delegate { Clipboard.SetText(h.Path); SetStatus("Đã chép: " + h.Path); }); }

        void ShowMenu(Hit h, Point p)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Items.Add("Mở\tEnter", null, delegate { Open(h, false); });
            m.Items.Add("Mở thư mục chứa\tCtrl+Enter", null, delegate { RevealItem(h); });
            if (h.AppId == null) m.Items.Add("Chép đường dẫn\tCtrl+C", null, delegate { CopyPath(h); });
            string e = Path.GetExtension(h.Name).ToLowerInvariant();
            if (h.AppId == null && (e == ".exe" || e == ".bat" || e == ".cmd" || e == ".lnk"))
                m.Items.Add("Chạy với quyền quản trị", null, delegate { Open(h, true); });
            m.Closed += delegate { BeginInvoke((Action)m.Dispose); };
            m.Show(list, p);
        }

        // Chạy một tiến trình phụ có quyền quản trị để quét; cửa sổ chính luôn chạy quyền thường.
        void GrantFull()
        {
            if (granting) return;
            Process p = null;
            modal++;
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(Application.ExecutablePath, "--index \"" + Engine.FullFile + "\"");
                si.UseShellExecute = true; si.Verb = "runas"; si.WindowStyle = ProcessWindowStyle.Hidden;
                Try(delegate { p = Process.Start(si); });
            }
            finally { modal--; }
            if (p == null) return;
            granting = true; ShowStatus();
            ThreadPool.QueueUserWorkItem(delegate
            {
                p.WaitForExit();
                int code = p.ExitCode;
                p.Dispose();
                Post(delegate
                {
                    granting = false;
                    if (code == 0) engine.AdoptFull();
                    else engine.Notice = "Quét toàn quyền không thành công (mã " + code + ").";
                    ShowStatus();
                });
            });
        }

        // ---------- Tìm kiếm ----------

        void SetFilter(Filter f)
        {
            filter = f;
            Invalidate();
            pending = null;
            Ask();
        }

        void Ask()
        {
            lock (gate)
            {
                wantText = box.Text; wantFilter = filter;
                gen++;
                Monitor.Pulse(gate);
            }
        }

        void SearchLoop()
        {
            while (true)
            {
                string text; Filter f; int my;
                lock (gate)
                {
                    while (wantText == null) Monitor.Wait(gate);
                    text = wantText; f = wantFilter; my = gen; wantText = null;
                }
                try
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    Query q = Query.Parse(text, f);
                    SearchResult r = Run(q, delegate { return gen != my; });
                    if (r == null) continue;
                    r.Ms = sw.Elapsed.TotalMilliseconds;
                    Post(delegate { if (gen == my) Display(r, q, text, f, my); });
                }
                catch (Exception ex) { engine.Notice = "Lỗi tìm kiếm: " + ex.Message; } // luồng này không được chết
            }
        }

        SearchResult Run(Query q, Func<bool> cancelled)
        {
            SearchResult r = engine.Current.Search(q, 500, cancelled);
            if (r == null) return null;
            List<Hit> a = apps.Search(q);
            r.Total += a.Count;
            r.Hits.AddRange(a);
            // Sắp xếp ổn định theo điểm
            List<KeyValuePair<int, Hit>> tmp = new List<KeyValuePair<int, Hit>>();
            for (int i = 0; i < r.Hits.Count; i++) tmp.Add(new KeyValuePair<int, Hit>(i, r.Hits[i]));
            tmp.Sort(delegate(KeyValuePair<int, Hit> p1, KeyValuePair<int, Hit> p2)
            {
                int c = p2.Value.Score.CompareTo(p1.Value.Score);
                return c != 0 ? c : p1.Key.CompareTo(p2.Key);
            });
            r.Hits.Clear();
            foreach (KeyValuePair<int, Hit> p in tmp) r.Hits.Add(p.Value);
            return r;
        }

        void Display(SearchResult r, Query q, string text, Filter f, int my)
        {
            bool keep = text == shownText && f == shownFilter; // cùng câu tìm = làm mới tự động
            shownText = text; shownFilter = f; shownGen = my;
            lastTotal = r.Total; lastMs = r.Ms;
            list.EmptyText = q.Empty ? "" : engine.Scanning ? "Chưa thấy, đang quét tiếp…" : "Không tìm thấy";
            list.SetItems(r.Hits, q.Words.ToArray(), keep);
            ShowStatus();
            Action<Hit> p = pending; pending = null;
            if (p != null && Visible && list.Selected != null) p(list.Selected);
        }

        void SetStatus(string s) { if (s != status) { status = s; Invalidate(); } }

        void ShowStatus()
        {
            FileIndex ix = engine.Current;
            string s = ix.Live.ToString("N0") + " mục";
            if (box.Text.Trim().Length > 0)
                s = lastTotal.ToString("N0") + " kết quả" + (lastTotal > list.Items.Count ? " (hiện " + list.Items.Count + ")" : "") + " · " + lastMs.ToString("0") + " ms · " + s;
            if (granting) s += " · đang quét toàn quyền…";
            else if (engine.Scanning) s += " · đang quét ổ đĩa…";
            string note = engine.Notice;
            if (note != null) s = note;
            bool g = !granting && !ix.Full;
            if (g != grantShown) { grantShown = g; Invalidate(); }
            SetStatus(s);
        }

        void OnTimer()
        {
            if (!Visible) return;
            FileIndex ix = engine.Current;
            if (ix != seenIndex || ix.Changes != seenChanges || apps.Version != seenApps)
            {
                seenIndex = ix; seenChanges = ix.Changes; seenApps = apps.Version;
                Ask();
            }
            ShowStatus();
        }

        void Post(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); }
            catch (InvalidOperationException) { } // cửa sổ vừa đóng
        }

        // Dùng cho kiểm thử: ghép tấm kính lên một ảnh nền cho sẵn, không đưa cửa sổ lên màn hình
        public Bitmap Snap(string text, Filter f, Bitmap desk)
        {
            int m = Glass.Margin(z), full = S(FullH), left = (desk.Width - Width) / 2, up = (desk.Height - full) / 3;
            Location = new Point(-5000, -5000); shown = true;
            using (Bitmap b = desk.Clone(new Rectangle(left - m, up - m, Width + 2 * m, full + 2 * m), PixelFormat.Format32bppRgb)) glass = new Glass(b, Width, full, z, theme);
            Cue();
            Height = S(BarH); Shape(); Show();
            box.Text = text; SetFilter(f); Shape();
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 2500) { Application.DoEvents(); Thread.Sleep(20); }
            Bitmap r = new Bitmap(desk);
            using (Bitmap own = new Bitmap(Width, Height))
            using (Bitmap sh = Shadow.Draw(Width, Height, S(Corner), z))
            using (Graphics g = Graphics.FromImage(r))
            using (GraphicsPath p = Glass.Round(new RectangleF(left - 0.5f, up - 0.5f, Width + 1, Height + 1), S(Corner)))
            {
                DrawToBitmap(own, new Rectangle(0, 0, Width, Height));
                g.DrawImageUnscaled(sh, left - Shadow.Pad(z), up - Shadow.Pad(z));
                g.SetClip(p);
                g.DrawImageUnscaled(own, left, up);
            }
            return r;
        }
    }
}
