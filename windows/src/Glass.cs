using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SuperFind
{
    class Theme
    {
        public bool Dark, Solid;   // Solid: người dùng tắt hiệu ứng trong suốt hoặc bật tương phản cao
        public Color Back, Text, Dim, Accent, Select, Track;

        public static Theme Current()
        {
            const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            object light = Registry.GetValue(key, "AppsUseLightTheme", 1), glass = Registry.GetValue(key, "EnableTransparency", 1);
            return Make(light is int && (int)light == 0, SystemInformation.HighContrast || (glass is int && (int)glass == 0));
        }

        public static Theme Make(bool dark, bool solid)
        {
            Theme t = new Theme();
            t.Dark = dark; t.Solid = solid;
            t.Back = dark ? Color.FromArgb(30, 31, 35) : Color.FromArgb(250, 250, 252);
            t.Text = dark ? Color.FromArgb(248, 249, 251) : Color.FromArgb(18, 20, 24);
            t.Dim = dark ? Color.FromArgb(208, 212, 220) : Color.FromArgb(66, 70, 80);
            t.Accent = dark ? Color.FromArgb(160, 203, 255) : Color.FromArgb(0, 62, 168);
            t.Select = dark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0);
            t.Track = dark ? Color.FromArgb(16, 255, 255, 255) : Color.FromArgb(12, 0, 0, 0);
            return t;
        }
    }

    // Tấm kính: chụp phần màn hình phía sau một lần khi mở, làm mờ phần thân, bẻ cong ánh sáng ở viền.
    // Ảnh chỉ nằm trong RAM và bị bỏ ngay khi cửa sổ ẩn.
    unsafe class Glass
    {
        readonly int w, h, m, band;   // kích thước lớn nhất của cửa sổ, phần lề chụp thêm, bề rộng viền khúc xạ
        readonly float z;
        readonly Theme theme;
        readonly int[] raw, rim, body;
        readonly int pw, ph;
        public double TintAlpha;

        public static int Margin(float z) { return (int)(36 * z); }

        // back: ảnh nền rộng hơn cửa sổ mỗi phía Margin(z) điểm ảnh; null = nền đặc
        public Glass(Bitmap back, int w, int h, float z, Theme theme)
        {
            this.w = w; this.h = h; this.z = z; this.theme = theme;
            m = Margin(z); band = (int)(20 * z);
            pw = w + 2 * m; ph = h + 2 * m;
            raw = new int[pw * ph]; body = new int[w * h];
            if (back == null || theme.Solid)
            {
                int c = theme.Back.ToArgb();
                for (int i = 0; i < raw.Length; i++) raw[i] = c;
                for (int i = 0; i < body.Length; i++) body[i] = c;
                rim = raw; TintAlpha = 1;
                return;
            }
            BitmapData d = back.LockBits(new Rectangle(0, 0, pw, ph), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            for (int y = 0; y < ph; y++) Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), raw, y * pw, pw);
            back.UnlockBits(d);

            rim = (int[])raw.Clone();
            Blur(rim, pw, ph, Math.Max(1, (int)(1.5f * z)));
            // Thân kính: thu nhỏ 4 lần, làm mờ mạnh, tăng độ rực màu
            int sw = (pw + 3) / 4, sh = (ph + 3) / 4;
            int[] small = Shrink(sw, sh);
            int r = Math.Max(2, (int)(5 * z));
            for (int k = 0; k < 3; k++) Blur(small, sw, sh, r);
            Saturate(small, 1.5f);
            TintAlpha = PickAlpha(small, theme.Dark);
            Fill(small, sw, sh);
        }

        // Kính tự đậm lên khi nền phía sau làm chữ khó đọc: chữ phụ luôn đạt tương phản tối thiểu 4,5:1
        static double PickAlpha(int[] px, bool dark)
        {
            // Kiểm tra từng kênh màu, vì một kênh quá tối/sáng cũng đủ kéo độ chói lệch đi
            int[] hist = new int[256];
            foreach (int p in px) hist[Luma(p)]++;
            int cut = px.Length / 200, sum = 0, v;
            if (dark)
            {
                for (v = 255; v > 0; v--) { sum += hist[v]; if (sum > cut) break; }
                return Clamp((v - 58.0) / Math.Max(1, v - 31.0), 0.42, 0.90);
            }
            for (v = 0; v < 255; v++) { sum += hist[v]; if (sum > cut) break; }
            return Clamp((206.0 - v) / Math.Max(1, 251.0 - v), 0.42, 0.86);
        }
        static double Clamp(double v, double a, double b) { return v < a ? a : v > b ? b : v; }
        static int Luma(int p) { return (54 * ((p >> 16) & 255) + 183 * ((p >> 8) & 255) + 19 * (p & 255)) >> 8; }

        int[] Shrink(int sw, int sh)
        {
            int[] s = new int[sw * sh];
            Parallel.For(0, sh, delegate(int y)
            {
                for (int x = 0; x < sw; x++)
                {
                    int a = 0, b = 0, c = 0, n = 0;
                    for (int j = y * 4; j < Math.Min(ph, y * 4 + 4); j++)
                        for (int i = x * 4; i < Math.Min(pw, x * 4 + 4); i++) { int p = raw[j * pw + i]; a += (p >> 16) & 255; b += (p >> 8) & 255; c += p & 255; n++; }
                    s[y * sw + x] = (a / n << 16) | (b / n << 8) | (c / n);
                }
            });
            return s;
        }

        static void Saturate(int[] s, float k)
        {
            for (int i = 0; i < s.Length; i++)
            {
                int p = s[i], l = Luma(p);
                s[i] = Pack(l + (((p >> 16) & 255) - l) * k, l + (((p >> 8) & 255) - l) * k, l + ((p & 255) - l) * k);
            }
        }
        static int Pack(float r, float g, float b) { return (B(r) << 16) | (B(g) << 8) | B(b); }
        static int B(float v) { return v <= 0 ? 0 : v >= 255 ? 255 : (int)(v + 0.5f); }

        static void Blur(int[] p, int w, int h, int r)
        {
            int[] t = new int[p.Length];
            Parallel.For(0, h, delegate(int y) { Line(p, t, y * w, 1, w, r); });
            Parallel.For(0, w, delegate(int x) { Line(t, p, x, w, h, r); });
        }
        static void Line(int[] src, int[] dst, int o, int step, int n, int r)
        {
            int a = 0, b = 0, c = 0, d = 2 * r + 1;
            for (int i = -r; i <= r; i++) { int p = src[o + Math.Max(0, Math.Min(n - 1, i)) * step]; a += (p >> 16) & 255; b += (p >> 8) & 255; c += p & 255; }
            for (int i = 0; i < n; i++)
            {
                dst[o + i * step] = (a / d << 16) | (b / d << 8) | (c / d);
                int q = src[o + Math.Min(n - 1, i + r + 1) * step], e = src[o + Math.Max(0, i - r) * step];
                a += ((q >> 16) & 255) - ((e >> 16) & 255); b += ((q >> 8) & 255) - ((e >> 8) & 255); c += (q & 255) - (e & 255);
            }
        }

        void Fill(int[] s, int sw, int sh)
        {
            float t = (float)TintAlpha;
            float tr = theme.Back.R * t, tg = theme.Back.G * t, tb = theme.Back.B * t, k = 1 - t;
            Parallel.For(0, h, delegate(int y)
            {
                float fy = Math.Max(0, (y + m) / 4f - 0.5f); int y0 = Math.Min(sh - 2, (int)fy); fy -= y0;
                for (int x = 0; x < w; x++)
                {
                    float fx = Math.Max(0, (x + m) / 4f - 0.5f); int x0 = Math.Min(sw - 2, (int)fx); float ax = fx - x0;
                    int i = y0 * sw + x0;
                    int a = s[i], b = s[i + 1], c = s[i + sw], d = s[i + sw + 1];
                    float wa = (1 - ax) * (1 - fy), wb = ax * (1 - fy), wc = (1 - ax) * fy, wd = ax * fy;
                    body[y * w + x] = Pack(
                        (((a >> 16) & 255) * wa + ((b >> 16) & 255) * wb + ((c >> 16) & 255) * wc + ((d >> 16) & 255) * wd) * k + tr,
                        (((a >> 8) & 255) * wa + ((b >> 8) & 255) * wb + ((c >> 8) & 255) * wc + ((d >> 8) & 255) * wd) * k + tg,
                        ((a & 255) * wa + (b & 255) * wb + (c & 255) * wc + (d & 255) * wd) * k + tb);
                }
            });
        }

        // Vẽ tấm kính cao `height`, bo góc `radius`
        public Bitmap Render(int height, float radius)
        {
            Bitmap bmp = new Bitmap(w, height, PixelFormat.Format32bppRgb);
            BitmapData d = bmp.LockBits(new Rectangle(0, 0, w, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            byte* p0 = (byte*)d.Scan0;
            int stride = d.Stride;
            Parallel.For(0, height, delegate(int y)
            {
                int* row = (int*)(p0 + (long)y * stride);
                bool edge = y < band + 1 || y >= height - band - 1;
                int side = edge ? w : (int)Math.Max(band, radius) + 1;
                for (int x = 0; x < w; x++)
                {
                    if (x >= side && x < w - side) { row[x] = body[y * w + x]; continue; }
                    row[x] = Edge(x, y, height, radius);
                }
            });
            bmp.UnlockBits(d);
            return bmp;
        }

        int Edge(int x, int y, int height, float radius)
        {
            float cx = x + 0.5f - w / 2f, cy = y + 0.5f - height / 2f;
            float qx = Math.Abs(cx) - (w / 2f - radius), qy = Math.Abs(cy) - (height / 2f - radius);
            float nx, ny, dist;   // pháp tuyến hướng ra ngoài, khoảng cách tới mép (dương = bên trong)
            if (qx > 0 && qy > 0) { float l = (float)Math.Sqrt(qx * qx + qy * qy); nx = qx / l; ny = qy / l; dist = radius - l; }
            else if (qx > qy) { nx = 1; ny = 0; dist = radius - qx; }
            else { nx = 0; ny = 1; dist = radius - qy; }
            if (cx < 0) nx = -nx;
            if (cy < 0) ny = -ny;

            int under = raw[(y + m) * pw + x + m];
            if (dist <= -0.5f) return under;
            int bc = body[y * w + x];
            float r = (bc >> 16) & 255, g = (bc >> 8) & 255, b = bc & 255;
            if (theme.Solid || TintAlpha >= 1)
            {
                if (dist < 1.2f * z) { r += (theme.Text.R - r) * 0.35f; g += (theme.Text.G - g) * 0.35f; b += (theme.Text.B - b) * 0.35f; }
            }
            else if (dist < band)
            {
                // Khúc xạ: càng sát mép càng kéo hình ảnh từ bên ngoài vào, mỗi màu lệch một chút
                float t = 1 - Math.Max(0, dist) / band, bend = 30 * z * t * t, mix = 0.85f * t;
                float k = 1 - (float)TintAlpha * 0.62f, tint = (float)TintAlpha * 0.62f;
                float lr = Sample(x + nx * bend * 1.08f, y + ny * bend * 1.08f, 16) * k + theme.Back.R * tint;
                float lg = Sample(x + nx * bend, y + ny * bend, 8) * k + theme.Back.G * tint;
                float lb = Sample(x + nx * bend * 0.92f, y + ny * bend * 0.92f, 0) * k + theme.Back.B * tint;
                r += (lr - r) * mix; g += (lg - g) * mix; b += (lb - b) * mix;
                // Ánh sáng từ phía trên bên trái, dội nhẹ ở góc đối diện
                float dot = nx * -0.55f + ny * -0.835f;
                float shine = (dot > 0 ? dot * dot : dot * dot * 0.45f);
                float line = Math.Max(0, 1 - Math.Abs(dist - 0.9f * z) / (1.1f * z));
                float glow = t * t * t * 0.16f;
                float light = Math.Min(1, line * (0.22f + 0.68f * shine) + glow * shine) * (theme.Dark ? 0.72f : 1f);
                r += (255 - r) * light; g += (255 - g) * light; b += (255 - b) * light;
                // Đường viền tối rất mảnh để tấm kính sáng vẫn tách khỏi nền trắng
                if (dist < 0.9f * z) { float s = theme.Dark ? 0.30f : 0.16f; r *= 1 - s; g *= 1 - s; b *= 1 - s; }
            }
            if (dist < 0.5f)
            {
                float a = dist + 0.5f; // khử răng cưa ở mép
                r = r * a + ((under >> 16) & 255) * (1 - a); g = g * a + ((under >> 8) & 255) * (1 - a); b = b * a + (under & 255) * (1 - a);
            }
            return Pack(r, g, b);
        }

        float Sample(float x, float y, int shift)
        {
            x = Math.Max(0, Math.Min(pw - 1.001f, x + m)); y = Math.Max(0, Math.Min(ph - 1.001f, y + m));
            int x0 = (int)x, y0 = (int)y; float ax = x - x0, ay = y - y0;
            int i = y0 * pw + x0;
            return (((rim[i] >> shift) & 255) * (1 - ax) + ((rim[i + 1] >> shift) & 255) * ax) * (1 - ay)
                 + (((rim[i + pw] >> shift) & 255) * (1 - ax) + ((rim[i + pw + 1] >> shift) & 255) * ax) * ay;
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Color c, RectangleF r, float rad)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Round(r, rad)) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
            g.SmoothingMode = old;
        }

        // Màu thân kính tại một điểm, dùng trong kiểm thử
        public Color At(int x, int y) { return Color.FromArgb(255, Color.FromArgb(body[y * w + x])); }

        // Tỉ lệ tương phản WCAG, dùng trong kiểm thử
        public static double Contrast(Color a, Color b)
        {
            double x = Lum(a), y = Lum(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }
        static double Lum(Color c) { return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B); }
        static double Lin(int v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
    }

    // Ô gõ chữ có nền là chính mảnh kính phía sau nó. Vẫn là TextBox thật nên bộ gõ tiếng Việt dùng bình thường.
    class GlassBox : TextBox
    {
        [DllImport("gdi32")] static extern IntPtr CreatePatternBrush(IntPtr bmp);
        [DllImport("gdi32")] static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32")] static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport("gdi32")] static extern int SetTextColor(IntPtr dc, int c);
        [DllImport("gdi32")] static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
        IntPtr brush;

        public void SetBackground(Bitmap glass)
        {
            IntPtr old = brush;
            Rectangle r = Rectangle.Intersect(Bounds, new Rectangle(0, 0, glass.Width, glass.Height));
            if (r.Width < 1 || r.Height < 1) return;
            using (Bitmap part = glass.Clone(r, PixelFormat.Format32bppRgb))
            {
                IntPtr h = part.GetHbitmap();
                brush = CreatePatternBrush(h);
                DeleteObject(h);
            }
            if (old != IntPtr.Zero) DeleteObject(old);
            Invalidate();
        }

        // Cửa sổ cha gọi khi nhận WM_CTLCOLOREDIT
        public bool Color(ref Message msg)
        {
            if (brush == IntPtr.Zero || !IsHandleCreated || msg.LParam != Handle) return false;
            SetBkMode(msg.WParam, 1);
            SetTextColor(msg.WParam, ColorTranslator.ToWin32(ForeColor));
            SetBrushOrgEx(msg.WParam, 0, 0, IntPtr.Zero);
            msg.Result = brush;
            return true;
        }

        protected override void WndProc(ref Message msg)
        {
            base.WndProc(ref msg);
            // Nền trong suốt nên chữ cũ phải được xoá bằng cách vẽ lại cả ô
            if (msg.Msg == 0x100 || msg.Msg == 0x102 || msg.Msg == 0x201 || msg.Msg == 0x202 || msg.Msg == 0xB1 || (msg.Msg == 0x200 && MouseButtons != MouseButtons.None)) Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (brush != IntPtr.Zero) { DeleteObject(brush); brush = IntPtr.Zero; }
            base.Dispose(disposing);
        }
    }

    // Bóng đổ mềm, là một cửa sổ riêng nằm ngay dưới tấm kính và không nhận chuột.
    unsafe class Shadow : Form
    {
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
        [DllImport("user32", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pos, ref POINT size, IntPtr src, ref POINT from, int key, ref BLEND b, int flags);
        [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
        [DllImport("user32")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32")] static extern bool DeleteObject(IntPtr o);
        readonly float z;

        public Shadow(float z) { this.z = z; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams p = base.CreateParams; p.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x08000000; return p; } // layered, xuyên chuột, tool, không kích hoạt
        }

        public static int Pad(float z) { return (int)(44 * z); }

        // Ảnh bóng: mờ dần theo khoảng cách tới mép, lệch xuống dưới
        public static Bitmap Draw(int w, int h, float radius, float z)
        {
            int pad = Pad(z), bw = w + 2 * pad, bh = h + 2 * pad;
            Bitmap b = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
            BitmapData d = b.LockBits(new Rectangle(0, 0, bw, bh), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            byte* p0 = (byte*)d.Scan0; int stride = d.Stride;
            float drop = 12 * z, reach = 30 * z;
            Parallel.For(0, bh, delegate(int y)
            {
                int* row = (int*)(p0 + (long)y * stride);
                for (int x = 0; x < bw; x++)
                {
                    float qx = Math.Abs(x + 0.5f - bw / 2f) - (w / 2f - radius), qy = Math.Abs(y + 0.5f - drop - bh / 2f) - (h / 2f - radius);
                    float ox = Math.Max(qx, 0), oy = Math.Max(qy, 0);
                    float s = (float)Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0) - radius; // âm = bên trong
                    float t = Math.Max(0, Math.Min(1, 0.5f - s / (2 * reach)));
                    row[x] = (int)(t * t * (3 - 2 * t) * 88) << 24;
                }
            });
            b.UnlockBits(d);
            return b;
        }

        public void Place(Form owner, float radius)
        {
            int pad = Pad(z);
            IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen), hb = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                using (Bitmap b = Draw(owner.Width, owner.Height, radius, z))
                {
                    hb = b.GetHbitmap(Color.FromArgb(0));
                    old = SelectObject(dc, hb);
                    POINT pos = new POINT { X = owner.Left - pad, Y = owner.Top - pad }, size = new POINT { X = b.Width, Y = b.Height }, from = new POINT();
                    BLEND bl = new BLEND { Alpha = 255, Format = 1 };
                    UpdateLayeredWindow(Handle, screen, ref pos, ref size, dc, ref from, 0, ref bl, 2);
                }
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(dc, old);
                if (hb != IntPtr.Zero) DeleteObject(hb);
                DeleteDC(dc); ReleaseDC(IntPtr.Zero, screen);
            }
            SetWindowPos(Handle, owner.Handle, 0, 0, 0, 0, 0x53); // ngay dưới cửa sổ chính, không đổi cỡ/vị trí, hiện lên
        }
    }
}
