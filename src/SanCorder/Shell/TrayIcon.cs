using System;
using System.Drawing;
using System.Windows.Forms;
using SanCorder.Capture;
using SanCorder.Core;

namespace SanCorder.UI;

public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _open, _replay, _save, _record, _shot, _exit;
    private readonly Icon _idle, _buffer, _live, _liveDim;
    private readonly Timer _blink = new() { Interval = 700 };
    private bool _blinkOn;
    private string _mode = "";

    public event Action? OpenRequested, ReplayToggleRequested, SaveRequested, RecordRequested, ShotRequested, ExitRequested;

    public TrayIcon()
    {
        int size = SystemInformation.SmallIconSize.Width;
        _idle = LogoRenderer.MakeIcon(size, LogoRenderer.Idle);
        _buffer = LogoRenderer.MakeIcon(size, LogoRenderer.Coral);
        _live = LogoRenderer.MakeIcon(size, LogoRenderer.Live);
        _liveDim = LogoRenderer.MakeIcon(size, Color.FromArgb(0x7A, 0x2A, 0x24));

        _menu = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, Font = new Font("Segoe UI", 9.5f) };
        _open = new ToolStripMenuItem("", null, (_, _) => OpenRequested?.Invoke()) { Font = new Font("Segoe UI Semibold", 9.5f) };
        _replay = new ToolStripMenuItem("", null, (_, _) => ReplayToggleRequested?.Invoke());
        _save = new ToolStripMenuItem("", null, (_, _) => SaveRequested?.Invoke());
        _record = new ToolStripMenuItem("", null, (_, _) => RecordRequested?.Invoke());
        _shot = new ToolStripMenuItem("", null, (_, _) => ShotRequested?.Invoke());
        _exit = new ToolStripMenuItem("", null, (_, _) => ExitRequested?.Invoke());
        _menu.Items.AddRange(new ToolStripItem[] { _open, new ToolStripSeparator(), _replay, _save, _record, _shot, new ToolStripSeparator(), _exit });
        foreach (ToolStripItem i in _menu.Items) { i.ForeColor = Color.FromArgb(0xEC, 0xE9, 0xE4); i.Padding = new Padding(4, 3, 4, 3); }

        _icon = new NotifyIcon { Icon = _idle, Visible = true, Text = "SanCorder", ContextMenuStrip = _menu };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenRequested?.Invoke(); };
        _blink.Tick += (_, _) => { _blinkOn = !_blinkOn; _icon.Icon = _blinkOn ? _live : _liveDim; };
        Relabel(null);
    }

    public void Update(EngineState st, HotkeySettings keys, bool replayOn)
    {
        _replay.Text = (replayOn ? Loc.T("tray.replayOff") : Loc.T("tray.replayOn")) + Hint(keys.ToggleReplay);
        string mode = st.Recording ? "rec" : st.Phase == "buffering" ? "buf" : "idle";
        if (mode != _mode)
        {
            _mode = mode;
            _blink.Enabled = mode == "rec";
            _icon.Icon = mode == "rec" ? _live : mode == "buf" ? _buffer : _idle;
        }
        string tip = "SanCorder · " + (st.Recording ? Loc.T("recording") : st.Phase == "buffering" ? Loc.T("sub.replay") : Loc.T("tray.idle"));
        if (st.TargetName != null) tip += " · " + st.TargetName;
        _icon.Text = tip.Length > 120 ? tip[..120] : tip;
        _record.Text = (st.Recording ? Loc.T("tray.stop") : Loc.T("tray.record")) + Hint(keys.ToggleRecord);
        _save.Enabled = st.Phase == "buffering";
    }

    public void Relabel(HotkeySettings? keys)
    {
        keys ??= new HotkeySettings();
        _open.Text = Loc.T("tray.open");
        _replay.Text = Loc.T("tray.replayOff") + Hint(keys.ToggleReplay);
        _save.Text = Loc.T("tray.save") + Hint(keys.SaveReplay);
        _record.Text = Loc.T("tray.record") + Hint(keys.ToggleRecord);
        _shot.Text = Loc.T("tray.shot") + Hint(keys.Screenshot);
        _exit.Text = Loc.T("tray.exit");
    }

    private static string Hint(string? key) => string.IsNullOrEmpty(key) ? "" : "    " + key;

    public void Dispose()
    {
        _blink.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _idle.Dispose(); _buffer.Dispose(); _live.Dispose(); _liveDim.Dispose();
    }

    private sealed class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(0xEC, 0xE9, 0xE4) : Color.FromArgb(0x6E, 0x6C, 0x68);
            base.OnRenderItemText(e);
        }
    }

    private sealed class DarkColors : ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(0x1B, 0x1D, 0x21);
        private static readonly Color Hover = Color.FromArgb(0x2A, 0x2D, 0x33);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color MenuBorder => Color.FromArgb(0x30, 0x33, 0x39);
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color SeparatorDark => Color.FromArgb(0x2C, 0x2F, 0x35);
        public override Color SeparatorLight => Color.FromArgb(0x2C, 0x2F, 0x35);
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
    }
}
