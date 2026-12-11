using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SanCorder.Interop;

namespace SanCorder.UI;

/// <summary>
/// Click-through, non-activating notice in the top-left corner ("SanCorder is recording").
/// Drawn once into a premultiplied bitmap; only position and opacity animate.
/// </summary>
public sealed class ToastWindow : Form
{
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint dpiX, out uint dpiY);

    private readonly Timer _anim = new() { Interval = 15 };
    private Bitmap? _bmp;
    private DateTime _shownAt;
    private int _baseX, _baseY;
    private double _scale = 1;
    private const int HoldMs = 3000, InMs = 200, OutMs = 260;

    public ToastWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        _anim.Tick += (_, _) => Animate();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassName = null;
            cp.ExStyle |= (int)(Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST);
            return cp;
        }
    }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // keep the notice out of our own clips, recordings and screenshots (Windows 10 2004+)
        try { SetWindowDisplayAffinity(Handle, WDA_EXCLUDEFROMCAPTURE); } catch { }
    }

    public void ShowNotice(string kind, string title, string? sub)
    {
        // place on the monitor that holds the foreground window (usually the game)
        var fg = Native.GetForegroundWindow();
        var hmon = Native.MonitorFromWindow(fg != IntPtr.Zero ? fg : Handle, Native.MONITOR_DEFAULTTOPRIMARY);
        var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
        Native.GetMonitorInfo(hmon, ref info);
        _scale = GetDpiForMonitor(hmon, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1.0;
        _baseX = info.rcMonitor.Left + (int)(22 * _scale);
        _baseY = info.rcMonitor.Top + (int)(22 * _scale);

        _bmp?.Dispose();
        _bmp = Render(kind, title, sub, _scale);
        _shownAt = DateTime.Now;
        if (!Visible)
        {
            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
        }
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        _anim.Start();
        Animate();
    }

    private static Bitmap Render(string kind, string title, string? sub, double scale)
    {
        float s = (float)scale;
        using var titleFont = new Font(PickFont("Segoe UI Variable Display Semib", "Segoe UI Semibold"), 17.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        using var subFont = new Font(PickFont("Segoe UI Variable Text", "Segoe UI"), 14.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        Size tsz, ssz;
        using (var probe = new Bitmap(1, 1))
        using (var pg = Graphics.FromImage(probe))
        {
            tsz = TextRenderer.MeasureText(pg, title, titleFont, Size.Empty, TextFormatFlags.NoPadding);
            ssz = string.IsNullOrEmpty(sub) ? Size.Empty : TextRenderer.MeasureText(pg, sub, subFont, Size.Empty, TextFormatFlags.NoPadding);
        }
        int pad = (int)(18 * s), icon = (int)(42 * s), gap = (int)(15 * s);
        int textW = Math.Max(tsz.Width, ssz.Width);
        int w = Math.Max((int)(250 * s), pad + icon + gap + textW + (int)(28 * s));
        int h = (int)(76 * s);
        var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);
        using (var path = LogoRenderer.RoundRect(0.5f, 0.5f, w - 1, h - 1, 17 * s))
        {
            using var bg = new SolidBrush(Color.FromArgb(242, 0x15, 0x17, 0x1A));
            g.FillPath(bg, path);
            using var border = new Pen(Color.FromArgb(34, 255, 255, 255), 1f);
            g.DrawPath(border, path);
        }
        Color dot = kind switch
        {
            "recording" => LogoRenderer.Live,
            "stopped" or "replayOff" or "info" => LogoRenderer.Idle,
            "error" => LogoRenderer.Live,
            _ => LogoRenderer.Coral,
        };
        LogoRenderer.Draw(g, pad, (h - icon) / 2f, icon, dot);
        float tx = pad + icon + gap;
        using var titleBrush = new SolidBrush(Color.FromArgb(0xEE, 0xEB, 0xE6));
        using var subBrush = new SolidBrush(Color.FromArgb(0x9B, 0x98, 0x92));
        if (string.IsNullOrEmpty(sub))
        {
            g.DrawString(title, titleFont, titleBrush, tx, (h - tsz.Height) / 2f - 1);
        }
        else
        {
            float total = tsz.Height + ssz.Height + 2 * s;
            float ty = (h - total) / 2f - 1;
            g.DrawString(title, titleFont, titleBrush, tx, ty);
            g.DrawString(sub, subFont, subBrush, tx, ty + tsz.Height + 2 * s);
        }
        return bmp;
    }

    private static FontFamily PickFont(string preferred, string fallback)
    {
        try
        {
            using var col = new InstalledFontCollection();
            foreach (var f in col.Families) if (string.Equals(f.Name, preferred, StringComparison.OrdinalIgnoreCase)) return new FontFamily(preferred);
        }
        catch { }
        return new FontFamily(fallback);
    }

    private static double Ease(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    private void Animate()
    {
        if (_bmp == null) return;
        double ms = (DateTime.Now - _shownAt).TotalMilliseconds;
        double alpha, dx;
        if (ms < InMs) { double e = Ease(ms / InMs); alpha = e; dx = -14 * (1 - e); }
        else if (ms < InMs + HoldMs) { alpha = 1; dx = 0; }
        else if (ms < InMs + HoldMs + OutMs) { double e = Ease((ms - InMs - HoldMs) / OutMs); alpha = 1 - e; dx = -8 * e; }
        else
        {
            _anim.Stop();
            Native.ShowWindow(Handle, Native.SW_HIDE);
            return;
        }
        Push((int)(_baseX + dx * _scale), _baseY, (byte)(alpha * 255));
    }

    private void Push(int x, int y, byte alpha)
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
            var blend = new Native.BLENDFUNCTION { BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = alpha, AlphaFormat = Native.AC_SRC_ALPHA };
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
        if (disposing) { _anim.Dispose(); _bmp?.Dispose(); }
        base.Dispose(disposing);
    }
}
