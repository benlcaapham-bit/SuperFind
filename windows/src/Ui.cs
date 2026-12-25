using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SuperFind
{
    class Theme
    {
        public Color Back, Row, Text, Dim, Accent, Mark, Line;
        public static Theme Current()
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            bool dark = v is int && (int)v == 0;
            Theme t = new Theme();
            t.Back = dark ? Color.FromArgb(32, 33, 36) : Color.White;
            t.Row = dark ? Color.FromArgb(52, 56, 64) : Color.FromArgb(229, 239, 252);
            t.Text = dark ? Color.FromArgb(236, 237, 240) : Color.FromArgb(28, 30, 34);
            t.Dim = dark ? Color.FromArgb(154, 160, 170) : Color.FromArgb(100, 106, 116);
            t.Accent = dark ? Color.FromArgb(110, 168, 254) : Color.FromArgb(20, 98, 208);
            t.Mark = dark ? Color.FromArgb(96, 82, 28) : Color.FromArgb(255, 233, 150);
            t.Line = dark ? Color.FromArgb(62, 65, 72) : Color.FromArgb(222, 225, 230);
            return t;
        }
    }

    // Danh sách kết quả tự vẽ: chỉ vẽ dòng đang thấy.
    class ResultList : Control
    {
        const TextFormatFlags Tf = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        public List<Hit> Items = new List<Hit>();
        public string[] Words = new string[0];
        public string EmptyText = "";
        public Theme Theme;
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
            nameFont = new Font("Segoe UI", 11f); dimFont = new Font("Segoe UI", 9f);
            BackColor = t.Back;
        }

        int S(int v) { return (int)Math.Round(v * z); }
        int RowH { get { return S(50); } }
        int Rows { get { return Math.Max(1, Height / RowH); } }
        int MaxTop { get { return Math.Max(0, Items.Count - Rows); } }
        public Hit Selected { get { return sel >= 0 && sel < Items.Count ? Items[sel] : null; } }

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
            g.Clear(Theme.Back);
            if (Items.Count == 0)
            {
                TextRenderer.DrawText(g, EmptyText, nameFont, ClientRectangle, Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                return;
            }
            int h = RowH, ic = S(32), right = S(130);
            for (int i = top; i < Items.Count && (i - top) * h < Height; i++)
            {
                Hit it = Items[i];
                int y = (i - top) * h;
                if (i == sel) using (SolidBrush b = new SolidBrush(Theme.Row)) g.FillRectangle(b, 0, y, Width, h);
                Bitmap bmp = Icons == null ? null : Icons.Get(it);
                if (bmp != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(bmp, new Rectangle(S(16), y + (h - ic) / 2, ic, ic));
                }
                int x = S(60), w = Width - x - right - S(20);
                Rectangle rn = new Rectangle(x, y + S(5), w, S(22));
                DrawMarks(g, it.Name, rn);
                TextRenderer.DrawText(g, it.Name, nameFont, rn, it.Missing ? Theme.Dim : Theme.Text, Tf | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, it.Dir, dimFont, new Rectangle(x, y + S(27), w, S(18)), Theme.Dim, Tf | TextFormatFlags.PathEllipsis);
                if (it.AppId != null || !it.Loaded) continue;
                Rectangle r1 = new Rectangle(Width - right - S(14), y + S(5), right, S(22)), r2 = new Rectangle(r1.X, y + S(27), right, S(18));
                if (it.Missing) { TextRenderer.DrawText(g, "không còn", dimFont, r1, Theme.Dim, Tf | TextFormatFlags.Right); continue; }
                if (it.Denied) { TextRenderer.DrawText(g, "bị chặn quyền", dimFont, r1, Theme.Dim, Tf | TextFormatFlags.Right); continue; }
                if (it.Time.Year > 1601) TextRenderer.DrawText(g, it.Time.ToString("dd/MM/yyyy HH:mm"), dimFont, r1, Theme.Dim, Tf | TextFormatFlags.Right);
                if (!it.IsDir) TextRenderer.DrawText(g, SizeText(it.Size), dimFont, r2, Theme.Dim, Tf | TextFormatFlags.Right);
            }
            Rectangle bar = Bar();
            if (!bar.IsEmpty) using (SolidBrush b = new SolidBrush(Color.FromArgb(120, Theme.Dim))) g.FillRectangle(b, bar);
        }

        // Tô nền chỗ khớp. Tên đã bỏ dấu có thể ngắn hơn tên gốc nên phải dò lại vị trí.
        void DrawMarks(Graphics g, string name, Rectangle r)
        {
            List<int> pos = new List<int>();
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < name.Length; i++) { char c = Folder.Char(name[i]); if (c != 0) { sb.Append(c); pos.Add(i); } }
            pos.Add(name.Length);
            string f = sb.ToString();
            using (SolidBrush b = new SolidBrush(Theme.Mark))
                foreach (string w in Words)
                {
                    int p = f.IndexOf(w, StringComparison.Ordinal);
                    if (p < 0) continue;
                    int a = Measure(g, name.Substring(0, pos[p])), z2 = Measure(g, name.Substring(0, pos[p + w.Length]));
                    if (a >= r.Width) continue;
                    g.FillRectangle(b, r.X + a, r.Y + S(1), Math.Min(z2, r.Width) - a, r.Height - S(2));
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
        readonly Theme theme = Theme.Current();
        readonly float z;
        readonly TextBox box = new TextBox();
        readonly ResultList list;
        readonly Label[] tabs = new Label[FilterNames.Length];
        readonly Label status = new Label();
        readonly LinkLabel grant = new LinkLabel();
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

        public MainForm(Engine engine, AppList apps)
        {
            this.engine = engine; this.apps = apps;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) z = g.DpiX / 96f;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false; KeyPreview = true; StartPosition = FormStartPosition.Manual;
            Text = "SuperFind"; BackColor = theme.Back; ForeColor = theme.Text;
            Icon = MakeIcon();
            ClientSize = new Size(S(860), S(590));

            box.BorderStyle = BorderStyle.None; box.Font = new Font("Segoe UI", 18f);
            box.BackColor = theme.Back; box.ForeColor = theme.Text;
            box.SetBounds(S(20), S(16), S(820), S(36));
            box.TextChanged += delegate { pending = null; autoSelected = false; Ask(); };
            box.MouseDown += delegate { autoSelected = false; };
            box.HandleCreated += delegate { SendMessage(box.Handle, 0x1501, (IntPtr)1, "Gõ tên ứng dụng, file hoặc thư mục…"); };
            Controls.Add(box);

            int x = S(16);
            for (int i = 0; i < tabs.Length; i++)
            {
                Label t = new Label();
                int k = i;
                t.Text = FilterNames[i]; t.Font = new Font("Segoe UI", 9.5f); t.TextAlign = ContentAlignment.MiddleCenter; t.Cursor = Cursors.Hand;
                int w = TextRenderer.MeasureText(t.Text, t.Font).Width + S(18);
                t.SetBounds(x, S(62), w, S(26)); x += w + S(4);
                t.Click += delegate { SetFilter((Filter)k); };
                tabs[i] = t; Controls.Add(t);
            }

            list = new ResultList(z, theme);
            list.SetBounds(1, S(96), ClientSize.Width - 2, ClientSize.Height - S(96) - S(32));
            list.Icons = new IconLoader(S(32), delegate { Post(list.Invalidate); });
            list.Activated += delegate(Hit h) { Open(h, false); };
            list.Menu += ShowMenu;
            Controls.Add(list);

            status.Font = new Font("Segoe UI", 9f); status.ForeColor = theme.Dim; status.TextAlign = ContentAlignment.MiddleLeft; status.AutoEllipsis = true;
            status.UseMnemonic = false;
            status.SetBounds(S(16), ClientSize.Height - S(29), S(570), S(26));
            Controls.Add(status);
            grant.Text = "Cấp quyền xem toàn bộ máy"; grant.Font = status.Font; grant.LinkColor = grant.ActiveLinkColor = theme.Accent;
            grant.LinkBehavior = LinkBehavior.HoverUnderline; grant.TextAlign = ContentAlignment.MiddleRight; grant.Visible = false;
            grant.SetBounds(ClientSize.Width - S(250), status.Top, S(234), S(26));
            grant.LinkClicked += delegate { GrantFull(); };
            Controls.Add(grant);

            Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(theme.Line))
                {
                    e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
                    e.Graphics.DrawLine(p, 0, S(95), Width, S(95));
                    e.Graphics.DrawLine(p, 0, ClientSize.Height - S(31), Width, ClientSize.Height - S(31));
                }
            };

            BuildTray();
            SetFilter(Filter.All);
            timer.Interval = 1000; timer.Tick += delegate { OnTimer(); }; timer.Start();
            Thread th = new Thread(SearchLoop);
            th.IsBackground = true; th.Priority = ThreadPriority.AboveNormal; th.Start();
        }

        int S(int v) { return (int)Math.Round(v * z); }

        protected override CreateParams CreateParams
        {
            get { CreateParams p = base.CreateParams; p.ClassStyle |= 0x20000; p.ExStyle |= 0x80; return p; } // đổ bóng, ẩn khỏi Alt+Tab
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
            }
        }

        protected override void OnHandleDestroyed(EventArgs e) { UnregisterHotKey(Handle, 1); base.OnHandleDestroyed(e); }

        protected override void WndProc(ref Message m)
        {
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
            Rectangle a = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(a.X + (a.Width - Width) / 2, a.Y + Math.Max(0, (a.Height - Height) / 3));
            engine.Fast = true; apps.RefreshIfOld();
            Show(); WindowState = FormWindowState.Normal;
            SetForegroundWindow(Handle); Activate();
            box.Focus(); box.SelectAll(); autoSelected = true;
            OnTimer();
        }

        void HideNow() { engine.Fast = false; Hide(); }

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
        void CopyPath(Hit h) { Try(delegate { Clipboard.SetText(h.Path); status.Text = "Đã chép: " + h.Path; }); }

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
            for (int i = 0; i < tabs.Length; i++)
            {
                bool on = i == (int)f;
                tabs[i].BackColor = on ? theme.Row : theme.Back;
                tabs[i].ForeColor = on ? theme.Accent : theme.Dim;
            }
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
            list.EmptyText = q.Empty
                ? "Gõ một từ khoá, không cần dấu.\n\nEnter mở   ·   Ctrl+Enter mở thư mục chứa   ·   Ctrl+C chép đường dẫn   ·   Tab đổi bộ lọc   ·   Esc ẩn"
                    + (hotkey == "" ? "" : "\n\nGọi lại bất cứ lúc nào bằng " + hotkey)
                : engine.Scanning ? "Chưa thấy, đang quét tiếp…" : "Không tìm thấy";
            list.SetItems(r.Hits, q.Words.ToArray(), keep);
            ShowStatus();
            Action<Hit> p = pending; pending = null;
            if (p != null && Visible && list.Selected != null) p(list.Selected);
        }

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
            status.Text = s;
            grant.Visible = !granting && !ix.Full;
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

        // Dùng cho kiểm thử: chụp giao diện với một từ khoá, không đưa cửa sổ lên màn hình
        public Bitmap Snap(string text, Filter f)
        {
            Location = new Point(-5000, -5000); shown = true;
            Show(); box.Text = text; SetFilter(f);
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 2500) { Application.DoEvents(); Thread.Sleep(20); }
            Bitmap b = new Bitmap(Width, Height);
            DrawToBitmap(b, new Rectangle(0, 0, Width, Height));
            return b;
        }
    }
}
