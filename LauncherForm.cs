using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TerrariaFpsUnlock
{
    internal sealed class LauncherSettings
    {
        public int Mode = 1;            // 1 = VSync, 2 = custom limit (VSync off), 3 = original (no patches)
        public int FpsLimit = 240;      // 0 = unlimited (mode 2 only)
        public string GameDir = "";
        public string Lang = "";        // "en" / "es" ("" = auto-detect)
        public bool ShowConsole;
        public bool SkipWindow;
    }

    // ---------- Localization (English / Spanish) ----------

    internal static class Loc
    {
        public static string Lang = "en";

        static readonly Dictionary<string, string> En = new Dictionary<string, string>
        {
            { "subtitle", "High-refresh-rate launcher" },
            { "mode", "SYNC & FRAME RATE" },
            { "m1t", "VSync" },
            { "m1d", "Syncs to monitor refresh rate · No tearing" },
            { "m2t", "Custom Cap" },
            { "m2d", "VSync off · Lowest input latency" },
            { "m3t", "Vanilla" },
            { "m3d", "Default 60 FPS · No patches applied" },
            { "capSync", "Synced to display" },
            { "capLimit", "Target frame rate (click number to type)" },
            { "capUnlimited", "Uncapped frame rate (click to set limit)" },
            { "capOriginal", "Original game cap" },
            { "optLog", "Console log" },
            { "optLogD", "Show technical output window" },
            { "optSkip", "Skip launcher next time" },
            { "optSkipD", "Hold Shift on launch to reopen" },
            { "play", "LAUNCH TERRARIA" },
            { "folder", "Path:" },
            { "change", "Browse" },
            { "notFound", "Terraria.exe not found — click Browse" },
            { "pick", "Select the Terraria folder (containing Terraria.exe)" },
            { "bad", "Terraria.exe was not found in that folder." },
            { "disclaimer", "Unofficial · Not affiliated with Re-Logic" },
            { "unknownHz", "Auto" }
        };

        static readonly Dictionary<string, string> Es = new Dictionary<string, string>
        {
            { "subtitle", "Lanzador de alta tasa de refresco" },
            { "mode", "SINCRONIZACI\u00D3N Y FPS" },
            { "m1t", "VSync" },
            { "m1d", "Sincronizado al monitor · Sin tearing" },
            { "m2t", "L\u00EDmite FPS" },
            { "m2d", "Sin VSync · M\u00EDnima latencia de entrada" },
            { "m3t", "Original" },
            { "m3d", "60 FPS por defecto · Sin parches" },
            { "capSync", "Sincronizado con el monitor" },
            { "capLimit", "L\u00EDmite de fotogramas (clic al n\u00FAmero para escribir)" },
            { "capUnlimited", "Sin l\u00EDmite de fotogramas (clic para escribir)" },
            { "capOriginal", "L\u00EDmite original del juego" },
            { "optLog", "Consola de registro" },
            { "optLogD", "Mostrar salida t\u00E9cnica al iniciar" },
            { "optSkip", "Omitir ventana la pr\u00F3xima vez" },
            { "optSkipD", "Mant\u00E9n Shift al abrir para volver aqu\u00ED" },
            { "play", "INICIAR TERRARIA" },
            { "folder", "Ruta:" },
            { "change", "Explorar" },
            { "notFound", "No se encontr\u00F3 Terraria.exe — pulsa Explorar" },
            { "pick", "Selecciona la carpeta de Terraria (donde est\u00E1 Terraria.exe)" },
            { "bad", "No se encontr\u00F3 Terraria.exe en esa carpeta." },
            { "disclaimer", "No oficial · Sin afiliaci\u00F3n con Re-Logic" },
            { "unknownHz", "Auto" }
        };

        public static string T(string key)
        {
            Dictionary<string, string> d = Lang == "es" ? Es : En;
            string v;
            if (d.TryGetValue(key, out v)) return v;
            return En.TryGetValue(key, out v) ? v : key;
        }

        public static string DetectDefault()
        {
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant() == "es" ? "es" : "en";
        }
    }

    // ---------- In-Memory "FPS" Icon Builder ----------

    internal static class AppIconBuilder
    {
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool DestroyIcon(IntPtr hIcon);

        public static Icon CreateIcon()
        {
            IntPtr hIcon = IntPtr.Zero;
            try
            {
                using (Bitmap bmp = RenderIconBitmap(64))
                {
                    hIcon = bmp.GetHicon();
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
            }
            catch
            {
                return null;
            }
            finally
            {
                if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
            }
        }

        static Bitmap RenderIconBitmap(int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                float pad = Math.Max(1f, size * 0.05f);
                float w = size - pad * 2f;

                using (SolidBrush fill = new SolidBrush(Color.FromArgb(18, 21, 30)))
                using (Pen border = new Pen(Color.FromArgb(88, 124, 255), Math.Max(1.2f, size * 0.045f)))
                {
                    g.FillRectangle(fill, pad, pad, w, w);
                    g.DrawRectangle(border, pad, pad, w, w);
                }

                float fontSize = size * 0.34f;
                using (Font f = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush tb = new SolidBrush(Color.FromArgb(244, 246, 250)))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    sf.FormatFlags |= StringFormatFlags.NoWrap;
                    g.DrawString("FPS", f, tb, new RectangleF(0f, size * 0.03f, size, size), sf);
                }
            }
            return bmp;
        }
    }

    // ---------- Native helpers ----------

    internal static class Native
    {
        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        public static int GetRefreshRate()
        {
            try
            {
                DEVMODE dm = new DEVMODE();
                dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                if (EnumDisplaySettings(null, -1, ref dm) && dm.dmDisplayFrequency > 1)
                    return dm.dmDisplayFrequency;
            }
            catch { }
            return 0;
        }
    }

    // ---------- Minimalist Theme & Drawing Helpers ----------

    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(13, 14, 18);
        public static readonly Color Surface = Color.FromArgb(20, 22, 28);
        public static readonly Color SurfaceHover = Color.FromArgb(27, 30, 38);
        public static readonly Color SurfaceActive = Color.FromArgb(30, 35, 48);

        public static readonly Color Border = Color.FromArgb(38, 42, 52);
        public static readonly Color BorderActive = Color.FromArgb(99, 132, 255);

        public static readonly Color Accent = Color.FromArgb(88, 124, 255);
        public static readonly Color AccentHover = Color.FromArgb(106, 139, 255);
        public static readonly Color AccentDim = Color.FromArgb(34, 45, 82);

        public static readonly Color TextPrimary = Color.FromArgb(244, 246, 250);
        public static readonly Color TextSecondary = Color.FromArgb(148, 155, 172);
        public static readonly Color TextMuted = Color.FromArgb(96, 102, 118);
        public static readonly Color Danger = Color.FromArgb(239, 98, 98);

        public static readonly Font TitleFont = new Font("Segoe UI Semibold", 13.5f);
        public static readonly Font SubFont = new Font("Segoe UI", 8.75f);
        public static readonly Font SectionFont = new Font("Segoe UI Semibold", 7.5f);
        public static readonly Font TabFont = new Font("Segoe UI Semibold", 9.5f);
        public static readonly Font RowTitleFont = new Font("Segoe UI Semibold", 9.5f);
        public static readonly Font BodyFont = new Font("Segoe UI", 8.75f);
        public static readonly Font SmallFont = new Font("Segoe UI", 8f);
        public static readonly Font HeroFont = new Font("Segoe UI Semibold", 34f);
        public static readonly Font InputFont = new Font("Segoe UI Semibold", 22f);
        public static readonly Font UnitFont = new Font("Segoe UI Semibold", 11.5f);
        public static readonly Font ChipFont = new Font("Segoe UI Semibold", 8.75f);
        public static readonly Font ActionFont = new Font("Segoe UI Semibold", 10f);

        public static void Prep(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            GraphicsPath p = new GraphicsPath();
            if (d <= 0f)
            {
                p.AddRectangle(r);
                return p;
            }
            p.AddArc(r.X, r.Y, d, d, 180f, 90f);
            p.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
            p.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
            p.CloseFigure();
            return p;
        }

        public static void DrawText(Graphics g, string s, Font f, Color c, RectangleF r,
            StringAlignment h, StringAlignment v)
        {
            if (string.IsNullOrEmpty(s)) return;
            using (StringFormat sf = new StringFormat())
            using (SolidBrush b = new SolidBrush(c))
            {
                sf.Alignment = h;
                sf.LineAlignment = v;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags |= StringFormatFlags.NoWrap;
                g.DrawString(s, f, b, r, sf);
            }
        }
    }

    // ---------- Clean Minimal Controls ----------

    internal abstract class MinimalControl : Control
    {
        protected bool Hover;
        protected bool Down;
        public bool Dimmed;
        bool locked;

        public bool Locked
        {
            get { return locked; }
            set
            {
                if (locked == value) return;
                locked = value;
                if (locked)
                {
                    Hover = false;
                    Down = false;
                }
                Cursor = locked ? Cursors.Default : Cursors.Hand;
                Invalidate();
            }
        }

        protected MinimalControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw | ControlStyles.StandardClick, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (locked) return;
            Hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            Hover = false;
            Down = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (locked) return;
            if (e.Button == MouseButtons.Left) { Down = true; Invalidate(); }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (locked) return;
            Down = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnClick(EventArgs e)
        {
            if (locked) return;
            base.OnClick(e);
        }
    }

    internal sealed class SegmentedTab : MinimalControl
    {
        public bool Selected;

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prep(g);
            RectangleF r = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            using (GraphicsPath path = Theme.Round(r, 7f))
            {
                Color bg = Selected ? Theme.SurfaceActive : (Hover ? Theme.SurfaceHover : Color.Transparent);
                if (bg != Color.Transparent)
                {
                    using (SolidBrush br = new SolidBrush(bg)) g.FillPath(br, path);
                }
                if (Selected)
                {
                    using (Pen pen = new Pen(Theme.BorderActive, 1f)) g.DrawPath(pen, path);
                }
            }
            Color fg = Selected ? Theme.TextPrimary : (Hover ? Theme.TextPrimary : Theme.TextSecondary);
            Theme.DrawText(g, Text, Theme.TabFont, fg, new RectangleF(0f, 0f, Width, Height),
                StringAlignment.Center, StringAlignment.Center);
        }
    }

    internal sealed class PresetPill : MinimalControl
    {
        public bool Selected;
        public int Value;

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prep(g);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (GraphicsPath path = Theme.Round(r, 6f))
            {
                Color fill;
                Color border;
                Color text;

                if (Locked)
                {
                    fill = Theme.Surface;
                    border = Theme.Border;
                    text = Theme.TextMuted;
                }
                else if (Dimmed)
                {
                    fill = Selected ? Color.FromArgb(24, 28, 38) : Theme.Surface;
                    border = Selected ? Color.FromArgb(52, 64, 96) : Theme.Border;
                    text = Selected ? Color.FromArgb(130, 145, 185) : Theme.TextMuted;
                }
                else
                {
                    fill = Selected ? Theme.AccentDim : (Hover ? Theme.SurfaceHover : Theme.Surface);
                    border = Selected ? Theme.BorderActive : Theme.Border;
                    text = Selected ? Theme.TextPrimary : (Hover ? Theme.TextPrimary : Theme.TextSecondary);
                }

                using (SolidBrush br = new SolidBrush(fill)) g.FillPath(br, path);
                using (Pen pen = new Pen(border, 1f)) g.DrawPath(pen, path);
                Theme.DrawText(g, Text, Theme.ChipFont, text, new RectangleF(0f, 0f, Width, Height),
                    StringAlignment.Center, StringAlignment.Center);
            }
        }
    }

    internal sealed class CleanSlider : MinimalControl
    {
        public int Minimum = 30;
        public int Maximum = 500;
        int val = 240;
        bool dragging;
        const int Pad = 10;
        public event EventHandler ValueChanged;

        public int Value
        {
            get { return val; }
            set
            {
                int v = Math.Max(Minimum, Math.Min(Maximum, value));
                if (v == val) return;
                val = v;
                Invalidate();
                EventHandler h = ValueChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        void SetFromX(int x)
        {
            float t = (x - Pad) / (float)Math.Max(1, Width - 2 * Pad);
            Value = Minimum + (int)Math.Round(t * (Maximum - Minimum));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (Locked) return;
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                Capture = true;
                SetFromX(e.X);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (Locked) return;
            base.OnMouseMove(e);
            if (dragging)
            {
                SetFromX(e.X);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging)
            {
                dragging = false;
                Capture = false;
            }
            if (Locked) return;
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prep(g);
            float cy = Height / 2f;
            float left = Pad;
            float right = Width - Pad;
            float t = (val - Minimum) / (float)Math.Max(1, Maximum - Minimum);
            float tx = left + t * (right - left);

            RectangleF track = new RectangleF(left, cy - 2f, right - left, 4f);
            using (GraphicsPath tp = Theme.Round(track, 2f))
            using (SolidBrush tb = new SolidBrush(Theme.Border))
                g.FillPath(tb, tp);

            if (!Locked && tx - left >= 2f)
            {
                RectangleF fill = new RectangleF(left, cy - 2f, tx - left, 4f);
                Color fillCol = Dimmed ? Color.FromArgb(62, 74, 110) : Theme.Accent;
                using (GraphicsPath fp = Theme.Round(fill, 2f))
                using (SolidBrush fb = new SolidBrush(fillCol))
                    g.FillPath(fb, fp);
            }

            float r = 7f;
            Color thumbCol = (Locked || Dimmed) ? Theme.TextMuted : Theme.TextPrimary;
            using (SolidBrush thumb = new SolidBrush(thumbCol))
                g.FillEllipse(thumb, tx - r, cy - r, r * 2f, r * 2f);
            if (!Locked && !Dimmed)
            {
                using (Pen ring = new Pen(Theme.Accent, 1.5f))
                    g.DrawEllipse(ring, tx - r, cy - r, r * 2f, r * 2f);
            }
        }
    }

    internal sealed class SettingRow : MinimalControl
    {
        public string Title = "";
        public string Desc = "";
        bool isChecked;
        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked == value) return;
                isChecked = value;
                Invalidate();
                EventHandler h = CheckedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        protected override void OnClick(EventArgs e)
        {
            Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prep(g);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (GraphicsPath path = Theme.Round(r, 8f))
            {
                using (SolidBrush br = new SolidBrush(Hover ? Theme.SurfaceHover : Theme.Surface))
                    g.FillPath(br, path);
                using (Pen pen = new Pen(Theme.Border, 1f))
                    g.DrawPath(pen, path);
            }

            Theme.DrawText(g, Title, Theme.RowTitleFont, Theme.TextPrimary, new RectangleF(14f, 6f, Width - 74f, 18f),
                StringAlignment.Near, StringAlignment.Near);
            Theme.DrawText(g, Desc, Theme.SmallFont, Theme.TextSecondary, new RectangleF(14f, 24f, Width - 74f, 16f),
                StringAlignment.Near, StringAlignment.Near);

            RectangleF track = new RectangleF(Width - 52f, Height / 2f - 10f, 38f, 20f);
            using (GraphicsPath tp = Theme.Round(track, 10f))
            using (SolidBrush br = new SolidBrush(isChecked ? Theme.Accent : Theme.Border))
                g.FillPath(br, tp);

            float kx = isChecked ? track.Right - 17f : track.Left + 3f;
            using (SolidBrush knob = new SolidBrush(isChecked ? Color.White : Theme.TextSecondary))
                g.FillEllipse(knob, kx, track.Y + 3f, 14f, 14f);
        }
    }

    internal sealed class PrimaryButton : MinimalControl
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prep(g);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (GraphicsPath path = Theme.Round(r, 8f))
            {
                Color bg = Dimmed
                    ? Theme.Surface
                    : (Down ? Color.FromArgb(72, 104, 224) : (Hover ? Theme.AccentHover : Theme.Accent));
                using (SolidBrush br = new SolidBrush(bg)) g.FillPath(br, path);
                if (Dimmed)
                {
                    using (Pen pen = new Pen(Theme.Border, 1f)) g.DrawPath(pen, path);
                }
            }
            Theme.DrawText(g, Text, Theme.ActionFont, Dimmed ? Theme.TextMuted : Color.White,
                new RectangleF(0f, 0f, Width, Height), StringAlignment.Center, StringAlignment.Center);
        }
    }

    internal sealed class WindowButton : MinimalControl
    {
        public int Kind; // 0 = minimize, 1 = close

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prep(g);
            if (Hover)
            {
                RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
                using (GraphicsPath p = Theme.Round(r, 6f))
                {
                    Color hc = Kind == 1 ? Color.FromArgb(200, 56, 68) : Theme.SurfaceHover;
                    using (SolidBrush b = new SolidBrush(hc)) g.FillPath(b, p);
                }
            }
            Color stroke = (Hover && Kind == 1) ? Color.White : Theme.TextSecondary;
            using (Pen pen = new Pen(stroke, 1.4f))
            {
                float m = Width * 0.34f;
                if (Kind == 1)
                {
                    g.DrawLine(pen, m, m, Width - m, Height - m);
                    g.DrawLine(pen, Width - m, m, m, Height - m);
                }
                else
                {
                    g.DrawLine(pen, m, Height / 2f, Width - m, Height / 2f);
                }
            }
        }
    }

    // ---------- Main Minimal Launcher Window ----------

    internal sealed class LauncherForm : Form
    {
        internal const string Version = "1.0.0";

        readonly LauncherSettings S;
        readonly int monitorHz;
        bool updating;
        bool editingFps;
        public bool Launch;

        readonly Rectangle segmentBox = new Rectangle(24, 92, 412, 36);
        readonly Rectangle heroBox = new Rectangle(24, 162, 412, 168);
        readonly Rectangle fpsClickArea = new Rectangle(110, 170, 240, 56);
        static readonly int[] Presets = { 60, 90, 120, 144, 165, 240, 0 };

        readonly SegmentedTab[] modeTabs = new SegmentedTab[3];
        readonly PresetPill[] presetPills = new PresetPill[7];
        readonly CleanSlider slider;
        readonly TextBox fpsInput;
        readonly SettingRow rowLog;
        readonly SettingRow rowSkip;
        readonly PrimaryButton btnPlay;
        readonly PresetPill btnBrowse;
        readonly PresetPill btnEn;
        readonly PresetPill btnEs;

        static string T(string key) { return Loc.T(key); }

        static bool ValidDir(string d)
        {
            try { return !string.IsNullOrWhiteSpace(d) && File.Exists(Path.Combine(d, "Terraria.exe")); }
            catch { return false; }
        }

        public LauncherForm(LauncherSettings settings)
        {
            S = settings;
            monitorHz = Native.GetRefreshRate();

            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Terraria FPS Unlock";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(460, 560);
            BackColor = Theme.Bg;
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

            Icon customIcon = AppIconBuilder.CreateIcon();
            if (customIcon != null) Icon = customIcon;

            // Top bar controls
            WindowButton btnClose = new WindowButton { Kind = 1, Bounds = new Rectangle(412, 16, 26, 26) };
            btnClose.Click += delegate { Close(); };
            WindowButton btnMin = new WindowButton { Kind = 0, Bounds = new Rectangle(382, 16, 26, 26) };
            btnMin.Click += delegate { WindowState = FormWindowState.Minimized; };

            btnEs = new PresetPill { Text = "ES", Bounds = new Rectangle(338, 17, 34, 24) };
            btnEs.Click += delegate { SetLang("es"); };
            btnEn = new PresetPill { Text = "EN", Bounds = new Rectangle(300, 17, 34, 24) };
            btnEn.Click += delegate { SetLang("en"); };

            // Segmented mode selector
            int tabW = (segmentBox.Width - 6) / 3;
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                SegmentedTab tab = new SegmentedTab
                {
                    Bounds = new Rectangle(segmentBox.X + 3 + i * tabW, segmentBox.Y + 3, tabW, segmentBox.Height - 6)
                };
                tab.Click += delegate
                {
                    CommitFpsInput(false);
                    S.Mode = idx + 1;
                    RefreshUi();
                };
                modeTabs[i] = tab;
            }

            // Direct numeric input over FPS number
            fpsInput = new TextBox
            {
                Visible = false,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Theme.SurfaceActive,
                ForeColor = Theme.TextPrimary,
                Font = Theme.InputFont,
                TextAlign = HorizontalAlignment.Center,
                MaxLength = 4,
                Bounds = new Rectangle(heroBox.X + (heroBox.Width - 130) / 2, heroBox.Y + 14, 130, 44)
            };
            fpsInput.KeyDown += FpsInput_KeyDown;
            fpsInput.KeyPress += FpsInput_KeyPress;
            fpsInput.Leave += delegate { CommitFpsInput(true); };

            // Slider
            slider = new CleanSlider
            {
                Minimum = 30,
                Maximum = 500,
                Bounds = new Rectangle(heroBox.X + 16, heroBox.Y + 94, heroBox.Width - 32, 22)
            };
            slider.ValueChanged += delegate
            {
                if (updating || S.Mode == 3) return;
                S.FpsLimit = slider.Value;
                S.Mode = 2;
                SyncSelectionState();
                Invalidate(new Rectangle(heroBox.X + 20, heroBox.Y + 8, heroBox.Width - 40, 76));
            };

            // Preset pills
            int pillW = 48;
            int gap = 6;
            int totalW = Presets.Length * pillW + (Presets.Length - 1) * gap;
            int startX = heroBox.X + (heroBox.Width - totalW) / 2;
            for (int i = 0; i < Presets.Length; i++)
            {
                int value = Presets[i];
                PresetPill p = new PresetPill
                {
                    Value = value,
                    Text = value == 0 ? "\u221E" : value.ToString(),
                    Bounds = new Rectangle(startX + i * (pillW + gap), heroBox.Y + 126, pillW, 26)
                };
                p.Click += delegate
                {
                    if (S.Mode == 3) return;
                    CommitFpsInput(false);
                    S.FpsLimit = value;
                    S.Mode = 2;
                    RefreshUi();
                };
                presetPills[i] = p;
            }

            // Option rows
            rowLog = new SettingRow { Bounds = new Rectangle(24, 346, 412, 46), Checked = S.ShowConsole };
            rowLog.CheckedChanged += delegate { S.ShowConsole = rowLog.Checked; };
            rowSkip = new SettingRow { Bounds = new Rectangle(24, 400, 412, 46), Checked = S.SkipWindow };
            rowSkip.CheckedChanged += delegate { S.SkipWindow = rowSkip.Checked; };

            // Launch + folder
            btnPlay = new PrimaryButton { Bounds = new Rectangle(24, 462, 412, 42) };
            btnPlay.Click += delegate
            {
                CommitFpsInput(true);
                TryLaunch();
            };

            btnBrowse = new PresetPill { Bounds = new Rectangle(372, 516, 64, 22) };
            btnBrowse.Click += delegate { ChooseFolder(); };

            Controls.Add(btnClose);
            Controls.Add(btnMin);
            Controls.Add(btnEs);
            Controls.Add(btnEn);
            foreach (SegmentedTab t in modeTabs) Controls.Add(t);
            Controls.Add(fpsInput);
            Controls.Add(slider);
            foreach (PresetPill p in presetPills) Controls.Add(p);
            Controls.Add(rowLog);
            Controls.Add(rowSkip);
            Controls.Add(btnPlay);
            Controls.Add(btnBrowse);

            ApplyLanguage();
            RefreshUi();
        }

        void FpsInput_KeyPress(object sender, KeyPressEventArgs e)
        {
            if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar))
            {
                e.Handled = true;
            }
        }

        void FpsInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                CommitFpsInput(true);
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                CommitFpsInput(false);
            }
        }

        void BeginFpsEdit()
        {
            if (editingFps || S.Mode == 3) return;
            S.Mode = 2;
            RefreshUi();
            editingFps = true;
            fpsInput.Text = S.FpsLimit > 0 ? S.FpsLimit.ToString() : "";
            fpsInput.Visible = true;
            fpsInput.Focus();
            fpsInput.SelectAll();
            Invalidate(heroBox);
        }

        void CommitFpsInput(bool apply)
        {
            if (!editingFps) return;
            editingFps = false;
            string raw = fpsInput.Text.Trim();
            fpsInput.Visible = false;

            if (apply && S.Mode != 3 && int.TryParse(raw, out int parsed))
            {
                if (parsed <= 0)
                {
                    S.FpsLimit = 0;
                }
                else
                {
                    S.FpsLimit = Math.Max(30, Math.Min(1000, parsed));
                }
            }
            RefreshUi();
        }

        // ----- window behavior -----

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000;    // CS_DROPSHADOW
                cp.Style |= 0x00020000;         // WS_MINIMIZEBOX
                return cp;
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                if (editingFps && !fpsInput.Bounds.Contains(e.Location))
                {
                    CommitFpsInput(true);
                }

                if (S.Mode != 3 && fpsClickArea.Contains(e.Location))
                {
                    BeginFpsEdit();
                    return;
                }

                Native.ReleaseCapture();
                Native.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!editingFps && S.Mode != 3 && fpsClickArea.Contains(e.Location))
            {
                Cursor = Cursors.IBeam;
            }
            else if (Cursor == Cursors.IBeam)
            {
                Cursor = Cursors.Default;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (editingFps)
            {
                base.OnKeyDown(e);
                return;
            }
            if (e.KeyCode == Keys.Escape) Close();
            else if (e.KeyCode == Keys.Enter) TryLaunch();
            base.OnKeyDown(e);
        }

        // ----- logic -----

        void SetLang(string lang)
        {
            S.Lang = lang;
            Loc.Lang = lang;
            ApplyLanguage();
            RefreshUi();
        }

        void ApplyLanguage()
        {
            modeTabs[0].Text = T("m1t");
            modeTabs[1].Text = T("m2t");
            modeTabs[2].Text = T("m3t");
            rowLog.Title = T("optLog");
            rowLog.Desc = T("optLogD");
            rowSkip.Title = T("optSkip");
            rowSkip.Desc = T("optSkipD");
            btnPlay.Text = T("play");
            btnBrowse.Text = T("change");
        }

        void SyncSelectionState()
        {
            for (int i = 0; i < modeTabs.Length; i++) modeTabs[i].Selected = S.Mode == i + 1;
            bool isVanilla = S.Mode == 3;
            bool isCustom = S.Mode == 2;

            slider.Locked = isVanilla;
            slider.Dimmed = !isCustom;

            foreach (PresetPill p in presetPills)
            {
                p.Locked = isVanilla;
                p.Dimmed = !isCustom;
                p.Selected = !isVanilla && S.FpsLimit == p.Value;
            }
        }

        void RefreshUi()
        {
            updating = true;
            SyncSelectionState();
            int sv = S.Mode == 3
                ? 60
                : (S.FpsLimit <= 0 ? slider.Maximum : Math.Max(slider.Minimum, Math.Min(slider.Maximum, S.FpsLimit)));
            slider.Value = sv;

            if (S.Mode == 3 && Cursor == Cursors.IBeam)
            {
                Cursor = Cursors.Default;
            }

            btnPlay.Dimmed = !ValidDir(S.GameDir);
            btnEn.Selected = Loc.Lang == "en";
            btnEs.Selected = Loc.Lang == "es";
            updating = false;
            Invalidate();
        }

        void ChooseFolder()
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = T("pick");
                if (ValidDir(S.GameDir)) dlg.SelectedPath = S.GameDir;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    if (ValidDir(dlg.SelectedPath)) S.GameDir = dlg.SelectedPath;
                    else MessageBox.Show(this, T("bad"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            RefreshUi();
        }

        void TryLaunch()
        {
            if (!ValidDir(S.GameDir))
            {
                ChooseFolder();
                if (!ValidDir(S.GameDir)) return;
            }
            Launch = true;
            Close();
        }

        // ----- painting -----

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prep(g);

            // Header
            using (SolidBrush dot = new SolidBrush(Theme.Accent))
                g.FillEllipse(dot, 24f, 24f, 8f, 8f);

            Theme.DrawText(g, "Terraria FPS Unlock", Theme.TitleFont, Theme.TextPrimary,
                new RectangleF(40f, 15f, 250f, 24f), StringAlignment.Near, StringAlignment.Center);
            Theme.DrawText(g, T("subtitle") + " · v" + Version, Theme.SubFont, Theme.TextSecondary,
                new RectangleF(24f, 41f, 340f, 18f), StringAlignment.Near, StringAlignment.Center);

            // Divider line
            using (Pen div = new Pen(Theme.Border, 1f))
                g.DrawLine(div, 24, 68, Width - 24, 68);

            // Section label
            Theme.DrawText(g, T("mode"), Theme.SectionFont, Theme.TextMuted,
                new RectangleF(24f, 75f, 250f, 14f), StringAlignment.Near, StringAlignment.Center);

            // Segmented control container
            using (GraphicsPath segPath = Theme.Round(new RectangleF(segmentBox.X + 0.5f, segmentBox.Y + 0.5f, segmentBox.Width - 1f, segmentBox.Height - 1f), 9f))
            {
                using (SolidBrush sb = new SolidBrush(Theme.Surface)) g.FillPath(sb, segPath);
                using (Pen sp = new Pen(Theme.Border, 1f)) g.DrawPath(sp, segPath);
            }

            // Mode subtitle line right below segmented control
            string modeDesc = S.Mode == 1 ? T("m1d") : (S.Mode == 2 ? T("m2d") : T("m3d"));
            Theme.DrawText(g, modeDesc, Theme.SmallFont, Theme.TextSecondary,
                new RectangleF(24f, 134f, 412f, 18f), StringAlignment.Center, StringAlignment.Center);

            // Hero FPS Card
            using (GraphicsPath card = Theme.Round(new RectangleF(heroBox.X + 0.5f, heroBox.Y + 0.5f, heroBox.Width - 1f, heroBox.Height - 1f), 10f))
            {
                using (SolidBrush cb = new SolidBrush(Theme.Surface)) g.FillPath(cb, card);
                using (Pen cp = new Pen(Theme.Border, 1f)) g.DrawPath(cp, card);
            }

            string num;
            string unit;
            string cap;
            if (S.Mode == 1)
            {
                num = monitorHz > 0 ? monitorHz.ToString() : T("unknownHz");
                unit = monitorHz > 0 ? "Hz" : "";
                cap = T("capSync");
            }
            else if (S.Mode == 2)
            {
                if (S.FpsLimit <= 0) { num = "\u221E"; unit = ""; cap = T("capUnlimited"); }
                else { num = S.FpsLimit.ToString(); unit = "FPS"; cap = T("capLimit"); }
            }
            else
            {
                num = "60";
                unit = "FPS";
                cap = T("capOriginal");
            }

            if (!editingFps)
            {
                Color numColor = S.Mode == 3 ? Theme.TextSecondary : Theme.TextPrimary;
                using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
                {
                    sf.FormatFlags |= StringFormatFlags.NoWrap;
                    float nw = g.MeasureString(num, Theme.HeroFont, PointF.Empty, sf).Width;
                    float uw = unit.Length > 0 ? g.MeasureString(unit, Theme.UnitFont, PointF.Empty, sf).Width + 6f : 0f;
                    float x = heroBox.X + (heroBox.Width - nw - uw) / 2f;
                    float y = heroBox.Y + 12f;
                    using (SolidBrush nb = new SolidBrush(numColor))
                        g.DrawString(num, Theme.HeroFont, nb, x, y, sf);
                    if (unit.Length > 0)
                    {
                        using (SolidBrush ub = new SolidBrush(Theme.TextSecondary))
                            g.DrawString(unit, Theme.UnitFont, ub, x + nw + 6f, y + 22f, sf);
                    }
                }
            }

            Theme.DrawText(g, cap, Theme.BodyFont, Theme.TextSecondary,
                new RectangleF(heroBox.X, heroBox.Y + 64f, heroBox.Width, 18f), StringAlignment.Center, StringAlignment.Center);

            // Footer path
            bool ok = ValidDir(S.GameDir);
            string pathText = ok ? T("folder") + " " + S.GameDir : T("notFound");
            Color pathColor = ok ? Theme.TextMuted : Theme.Danger;
            Theme.DrawText(g, pathText, Theme.SmallFont, pathColor,
                new RectangleF(24f, 516f, 340f, 22f), StringAlignment.Near, StringAlignment.Center);
        }
    }
}