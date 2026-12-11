using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SanCorder.Setup
{
    /// <summary>One small window, styled like the app: graphite, bone text, one coral accent.</summary>
    internal sealed class SetupForm : Form
    {
        internal static readonly Color Bg = Color.FromArgb(0x17, 0x19, 0x1D);
        internal static readonly Color Raise = Color.FromArgb(0x22, 0x25, 0x2A);
        internal static readonly Color Line = Color.FromArgb(0x30, 0x33, 0x39);
        internal static readonly Color Ink = Color.FromArgb(0xED, 0xE9, 0xE3);
        internal static readonly Color Ink2 = Color.FromArgb(0xA8, 0xA4, 0x9D);
        internal static readonly Color Ink3 = Color.FromArgb(0x70, 0x6D, 0x68);
        internal static readonly Color Coral = Color.FromArgb(0xFF, 0x5B, 0x45);

        private readonly bool _uninstall;
        private string _dir;
        private readonly float _s;
        private readonly Image _logo;
        private readonly Font _fTitle, _fBody, _fSmall, _fBtn;

        private Label _status, _path, _note;
        private Check _desktop, _data;
        private FlatButton _primary, _secondary, _change, _extra;
        private Bar _bar;
        private bool _busy, _finished;

        public SetupForm(bool uninstall, string dir)
        {
            _uninstall = uninstall;
            _dir = dir;
            using (var g = CreateGraphics()) _s = g.DpiX / 96f;
            string display = FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Display") ? "Segoe UI Variable Display" : "Segoe UI";
            string text = FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
            _fTitle = new Font(display, 17f, FontStyle.Bold);
            _fBody = new Font(text, 10f);
            _fSmall = new Font(text, 9f);
            _fBtn = new Font(text, 10f, FontStyle.Bold);
            using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png"))
                _logo = st != null ? Image.FromStream(st) : null;

            Text = uninstall ? S.T("unTitle") : "SanCorder";
            Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Bg;
            ForeColor = Ink;
            ClientSize = new Size(P(540), P(uninstall ? 300 : 330));
            DoubleBuffered = true;
            Build();
        }

        private int P(float v) { return (int)Math.Round(v * _s); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1, caption = 0x001D1917, txt = 0x00E3E9ED;
            try
            {
                DwmSetWindowAttribute(Handle, 20, ref on, 4);        // dark title bar
                DwmSetWindowAttribute(Handle, 35, ref caption, 4);   // caption color (Windows 11)
                DwmSetWindowAttribute(Handle, 36, ref txt, 4);
            }
            catch { }
        }

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            if (_logo != null) g.DrawImage(_logo, P(32), P(32), P(52), P(52));
            TextRenderer.DrawText(g, _uninstall ? S.T("unTitle") : "SanCorder", _fTitle, new Point(P(98), P(34)), Ink, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, S.T("version", Installer.Version), _fSmall, new Point(P(99), P(66)), Ink3, TextFormatFlags.NoPadding);
        }

        private void Build()
        {
            int left = P(32), width = ClientSize.Width - P(64);
            int y = P(112);

            if (_uninstall)
            {
                _note = MakeLabel(S.T("unText"), _fBody, Ink2, left, y, width, P(44));
                y += P(58);
                _data = new Check(S.T("unData"), _fBody, _s) { Location = new Point(left, y), Width = width };
                Controls.Add(_data);
            }
            else
            {
                MakeLabel(S.T("location"), _fSmall, Ink3, left, y, width, P(18));
                y += P(22);
                var box = new Panel { Location = new Point(left, y), Size = new Size(width, P(40)), BackColor = Raise };
                box.Paint += (s, e) => { using (var pen = new Pen(Line)) e.Graphics.DrawRectangle(pen, 0, 0, box.Width - 1, box.Height - 1); };
                _path = new Label { Text = _dir, Font = _fSmall, ForeColor = Ink2, AutoEllipsis = true, BackColor = Raise, Location = new Point(P(12), P(11)), Size = new Size(width - P(110), P(20)) };
                _change = new FlatButton(S.T("change"), _fSmall, FlatButton.Kind.Ghost, _s) { Size = new Size(P(88), P(30)), Location = new Point(width - P(94), P(5)), BackColor = Raise };
                _change.Click += (s, e) => PickFolder();
                box.Controls.Add(_path); box.Controls.Add(_change);
                Controls.Add(box);
                y += P(54);
                _desktop = new Check(S.T("desktop"), _fBody, _s) { Location = new Point(left, y), Width = width, Checked = !Installer.IsInstalled || File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SanCorder.lnk")) };
                Controls.Add(_desktop);
                if (Installer.IsInstalled) { y += P(34); _note = MakeLabel(S.T("running"), _fSmall, Ink3, left, y, width, P(18)); }
            }

            int by = ClientSize.Height - P(64);
            _status = MakeLabel("", _fSmall, Ink2, left, by + P(10), width - P(260), P(40));
            _bar = new Bar(_s) { Location = new Point(left, by + P(30)), Size = new Size(width - P(150), P(6)), Visible = false };
            Controls.Add(_bar);

            _primary = new FlatButton(_uninstall ? S.T("remove") : (Installer.IsInstalled ? S.T("update") : S.T("install")), _fBtn,
                _uninstall ? FlatButton.Kind.Danger : FlatButton.Kind.Primary, _s) { Size = new Size(P(124), P(40)) };
            _primary.Location = new Point(ClientSize.Width - P(32) - _primary.Width, by);
            _primary.Click += (s, e) => { if (_finished) Finish(); else Run(); };
            _secondary = new FlatButton(S.T("cancel"), _fBody, FlatButton.Kind.Ghost, _s) { Size = new Size(P(104), P(40)) };
            _secondary.Location = new Point(_primary.Left - P(8) - _secondary.Width, by);
            _secondary.Click += (s, e) => Close();
            Controls.Add(_primary); Controls.Add(_secondary);
            AcceptButton = null;
        }

        private Label MakeLabel(string text, Font f, Color c, int x, int y, int w, int h)
        {
            var l = new Label { Text = text, Font = f, ForeColor = c, BackColor = Bg, Location = new Point(x, y), Size = new Size(w, h) };
            Controls.Add(l);
            return l;
        }

        private void PickFolder()
        {
            using (var d = new FolderBrowserDialog { SelectedPath = Directory.Exists(_dir) ? _dir : Path.GetDirectoryName(_dir), ShowNewFolderButton = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string p = d.SelectedPath;
                // installing straight into a non-empty folder would mix files; use a SanCorder subfolder
                if (!p.EndsWith("SanCorder", StringComparison.OrdinalIgnoreCase)) p = Path.Combine(p, "SanCorder");
                _dir = p;
                _path.Text = p;
            }
        }

        private void Run()
        {
            if (_busy) return;
            _busy = true;
            _primary.Visible = false;
            _secondary.Visible = false;
            if (_change != null) _change.Enabled = false;
            if (_desktop != null) _desktop.Enabled = false;
            if (_data != null) _data.Enabled = false;
            _status.Top = _bar.Top - P(24);
            _status.Height = P(20);
            _bar.Visible = true;
            bool desk = _desktop != null && _desktop.Checked;
            bool data = _data != null && _data.Checked;
            var t = new Thread(() =>
            {
                string error = null;
                try
                {
                    Action<double, string> rep = (p, s) => BeginInvoke((Action)(() => { _bar.Value = p; _status.Text = s; }));
                    if (_uninstall) Installer.Uninstall(_dir, data, rep); else Installer.Install(_dir, desk, rep);
                }
                catch (Exception ex) { error = ex.Message; }
                BeginInvoke((Action)(() => Done(error)));
            }) { IsBackground = true };
            t.Start();
        }

        private void Done(string error)
        {
            _busy = false;
            _bar.Visible = false;
            _status.Top = _primary.Top + P(10);
            _status.Height = P(40);
            if (error != null)
            {
                _status.ForeColor = Coral;
                _status.Text = S.T("failed", error);
                _secondary.Text = S.T("close");
                _secondary.Visible = true;
                return;
            }
            _finished = true;
            _status.ForeColor = Ink;
            _status.Text = _uninstall ? S.T("removed") : S.T("done");
            if (_uninstall)
            {
                _primary.Text = S.T("close");
                _primary.SetKind(FlatButton.Kind.Primary);
                _primary.Visible = true;
                return;
            }
            _primary.Text = S.T("launch");
            _primary.Visible = true;
            _secondary.Text = S.T("close");
            _secondary.Visible = true;
            if (!Installer.WebView2Present())
            {
                _note = _note ?? MakeLabel("", _fSmall, Ink2, P(32), P(214), ClientSize.Width - P(64), P(36));
                _note.ForeColor = Coral;
                _note.Text = S.T("webview");
                _extra = new FlatButton(S.T("getwebview"), _fSmall, FlatButton.Kind.Ghost, _s) { Size = new Size(P(150), P(30)), Location = new Point(P(26), _note.Bottom) };
                _extra.Click += (s, e) => Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true });
                Controls.Add(_extra);
            }
        }

        private void Finish()
        {
            if (!_uninstall)
            {
                try { Process.Start(new ProcessStartInfo(Path.Combine(_dir, Installer.ExeName)) { UseShellExecute = true, WorkingDirectory = _dir }); } catch { }
            }
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy) { e.Cancel = true; return; }
            base.OnFormClosing(e);
        }
    }

    // ------------------------------------------------------------------ controls
    internal sealed class FlatButton : Control
    {
        public enum Kind { Primary, Ghost, Danger }
        private Kind _kind;
        private bool _hover, _down;
        private readonly float _s;

        public FlatButton(string text, Font font, Kind kind, float scale)
        {
            Text = text; Font = font; _kind = kind; _s = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            BackColor = SetupForm.Bg;
            TabStop = true;
        }

        public void SetKind(Kind k) { _kind = k; Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnKeyUp(KeyEventArgs e) { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) OnClick(EventArgs.Empty); base.OnKeyUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            Color fill, fg;
            switch (_kind)
            {
                case Kind.Primary: fill = _hover ? Color.White : SetupForm.Ink; fg = Color.FromArgb(0x14, 0x15, 0x18); break;
                case Kind.Danger: fill = _hover ? Color.FromArgb(0xFF, 0x70, 0x5C) : SetupForm.Coral; fg = Color.FromArgb(0x1A, 0x0B, 0x08); break;
                default: fill = _hover ? Color.FromArgb(0x2C, 0x2F, 0x35) : BackColor; fg = _hover ? SetupForm.Ink : SetupForm.Ink2; break;
            }
            if (!Enabled) { fg = SetupForm.Ink3; if (_kind == Kind.Ghost) fill = BackColor; }
            if (_down) fill = ControlPaint.Dark(fill, 0.05f);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Round(r, 8 * _s))
            using (var b = new SolidBrush(fill)) g.FillPath(b, path);
            if (Focused && ShowFocusCues)
                using (var path = Round(r, 8 * _s))
                using (var pen = new Pen(SetupForm.Ink2, 1.2f)) g.DrawPath(pen, path);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        internal static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    internal sealed class Check : Control
    {
        private bool _checked;
        private readonly float _s;
        public bool Checked { get { return _checked; } set { _checked = value; Invalidate(); } }

        public Check(string text, Font font, float scale)
        {
            Text = text; Font = font; _s = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = (int)(28 * scale);
            Cursor = Cursors.Hand;
            BackColor = SetupForm.Bg;
            TabStop = true;
        }

        protected override void OnClick(EventArgs e) { if (Enabled) Checked = !Checked; base.OnClick(e); }
        protected override void OnKeyUp(KeyEventArgs e) { if (e.KeyCode == Keys.Space) OnClick(EventArgs.Empty); base.OnKeyUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            float box = 18 * _s, y = (Height - box) / 2f;
            var r = new RectangleF(1, y, box, box);
            using (var path = FlatButton.Round(r, 5 * _s))
            {
                if (_checked) using (var b = new SolidBrush(Enabled ? SetupForm.Ink : SetupForm.Ink3)) g.FillPath(b, path);
                else using (var pen = new Pen(SetupForm.Ink3, 1.4f * _s)) g.DrawPath(pen, path);
            }
            if (_checked)
            {
                using (var pen = new Pen(SetupForm.Bg, 2f * _s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(pen, new[] { new PointF(r.X + box * 0.24f, y + box * 0.52f), new PointF(r.X + box * 0.43f, y + box * 0.70f), new PointF(r.X + box * 0.77f, y + box * 0.32f) });
            }
            var tr = new Rectangle((int)(box + 12 * _s), 0, Width - (int)(box + 12 * _s), Height);
            TextRenderer.DrawText(g, Text, Font, tr, Enabled ? SetupForm.Ink : SetupForm.Ink3, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (Focused && ShowFocusCues)
                using (var pen = new Pen(SetupForm.Ink2) { DashStyle = DashStyle.Dot }) g.DrawRectangle(pen, tr.X - 3, 2, TextRenderer.MeasureText(Text, Font).Width + 4, Height - 5);
        }
    }

    internal sealed class Bar : Control
    {
        private double _v;
        private readonly float _s;
        public double Value { get { return _v; } set { _v = Math.Max(0, Math.Min(1, value)); Invalidate(); } }
        public Bar(float scale)
        {
            _s = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = SetupForm.Bg;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            float rad = Height / 2f;
            using (var p = FlatButton.Round(new RectangleF(0, 0, Width - 1, Height - 1), rad))
            using (var b = new SolidBrush(Color.FromArgb(0x30, 0x34, 0x3B))) g.FillPath(b, p);
            float w = (float)Math.Max(Height, (Width - 1) * _v);
            using (var p = FlatButton.Round(new RectangleF(0, 0, w, Height - 1), rad))
            using (var b = new SolidBrush(SetupForm.Ink)) g.FillPath(b, p);
        }
    }
}
