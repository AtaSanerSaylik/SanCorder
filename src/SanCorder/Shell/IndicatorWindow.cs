using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SanCorder.Interop;

namespace SanCorder.UI;

/// <summary>
/// Tiny red "recording" dot pinned to a corner of the game while instant replay runs.
/// Click-through, never takes focus and is left out of SanCorder's own captures.
/// </summary>
public sealed class IndicatorWindow : Form
{
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref Native.POINT pt);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint dpiX, out uint dpiY);

    private Bitmap? _bmp;
    private double _bmpScale;
    private Rectangle _last;
    private bool _shown;

    public IndicatorWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)(Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST);
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { SetWindowDisplayAffinity(Handle, 0x11 /* WDA_EXCLUDEFROMCAPTURE */); } catch { }
    }

    /// <summary>
    /// Shows the dot over <paramref name="target"/> (a window, or the monitor when zero) in the given corner,
    /// or hides it. Call it on a timer; it only touches the window when something changed.
    /// </summary>
    public void Update(bool show, IntPtr target, IntPtr monitor, string corner)
    {
        if (!show) { HideDot(); return; }
        Rectangle area;
        double scale;
        if (target != IntPtr.Zero)
        {
            if (!Native.IsWindow(target) || Native.IsIconic(target)) { HideDot(); return; }
            // only while the game is in front; a dot floating over other apps would be confusing
            var fg = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(fg, out uint fgPid);
            Native.GetWindowThreadProcessId(target, out uint tPid);
            if (fg != target && fgPid != tPid) { HideDot(); return; }
            Native.GetClientRect(target, out var rc);
            var pt = new Native.POINT();
            ClientToScreen(target, ref pt);
            area = new Rectangle(pt.X, pt.Y, rc.Width, rc.Height);
            uint dpi = 96;
            try { dpi = GetDpiForWindow(target); } catch { }
            scale = (dpi == 0 ? 96 : dpi) / 96.0;
        }
        else
        {
            if (monitor == IntPtr.Zero) { HideDot(); return; }
            var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
            Native.GetMonitorInfo(monitor, ref info);
            area = new Rectangle(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Width, info.rcMonitor.Height);
            scale = GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1.0;
        }
        if (area.Width < 80 || area.Height < 60) { HideDot(); return; }

        if (_bmp == null || Math.Abs(_bmpScale - scale) > 0.01) { _bmp?.Dispose(); _bmp = Render(scale); _bmpScale = scale; _last = Rectangle.Empty; }
        int m = (int)Math.Round(14 * scale), w = _bmp.Width, h = _bmp.Height;
        int x = corner.EndsWith("left") ? area.Left + m : area.Right - m - w;
        int y = corner.StartsWith("bottom") ? area.Bottom - m - h : area.Top + m;
        var r = new Rectangle(x, y, w, h);
        if (r != _last || !_shown)
        {
            Push(x, y);
            _last = r;
        }
        bool justShown = !_shown;
        if (!_shown)
        {
            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
            _shown = true;
        }
        // Games that grab "topmost" themselves can cover us. Re-assert only when the foreground window changes
        // (and now and then), not on every tick: each z-order change makes the compositor redo work over the game.
        var front = Native.GetForegroundWindow();
        long now = Environment.TickCount64;
        if (justShown || front != _lastFront || now - _lastTopmost > 5000)
        {
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            _lastFront = front;
            _lastTopmost = now;
        }
    }

    private IntPtr _lastFront;
    private long _lastTopmost;

    private void HideDot()
    {
        if (!_shown) return;
        Native.ShowWindow(Handle, Native.SW_HIDE);
        _shown = false;
    }

    /// <summary>A plain, solid red dot: no ring, no shadow, fully opaque. Only the corners around it are transparent.</summary>
    private static Bitmap Render(double scale)
    {
        float s = (float)scale;
        float d = 11f * s;
        int size = (int)Math.Ceiling(d) + 2;
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);
        float o = (size - d) / 2f;
        using (var red = new SolidBrush(DotColor)) g.FillEllipse(red, o, o, d, d);
        return bmp;
    }

    private static readonly Color DotColor = Color.FromArgb(255, 0xFF, 0x1F, 0x1F);

    private void Push(int x, int y)
    {
        if (_bmp == null) return;
        IntPtr screen = Native.GetDC(IntPtr.Zero);
        IntPtr mem = Native.CreateCompatibleDC(screen);
        IntPtr hbmp = _bmp.GetHbitmap(Color.FromArgb(0));
        IntPtr old = Native.SelectObject(mem, hbmp);
        try
        {
            var size = new Native.SIZE { cx = _bmp.Width, cy = _bmp.Height };
            var src = new Native.POINT();
            var dst = new Native.POINT { X = x, Y = y };
            var blend = new Native.BLENDFUNCTION { BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = Native.AC_SRC_ALPHA };
            Native.UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, Native.ULW_ALPHA);
        }
        finally
        {
            Native.SelectObject(mem, old);
            Native.DeleteObject(hbmp);
            Native.DeleteDC(mem);
            Native.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _bmp?.Dispose();
        base.Dispose(disposing);
    }
}
