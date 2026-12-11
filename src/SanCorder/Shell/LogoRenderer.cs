using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace SanCorder.UI;

/// <summary>Draws the SanCorder mark (viewfinder corners + S trail + record dot). Geometry matches ui/img/logo.svg.</summary>
public static class LogoRenderer
{
    public static readonly Color Tile = Color.FromArgb(0x17, 0x19, 0x1D);
    public static readonly Color Ink = Color.FromArgb(0xED, 0xE9, 0xE3);
    public static readonly Color Coral = Color.FromArgb(0xFF, 0x5B, 0x45);
    public static readonly Color Live = Color.FromArgb(0xFF, 0x3B, 0x30);
    public static readonly Color Idle = Color.FromArgb(0x8A, 0x87, 0x82);

    public static void Draw(Graphics g, float x, float y, float size, Color dot, bool tile = true)
    {
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TranslateTransform(x, y);
        g.ScaleTransform(size / 64f, size / 64f);
        bool small = size < 30;
        if (tile)
        {
            using var p = RoundRect(0, 0, 64, 64, 15);
            using var b = new SolidBrush(Tile);
            g.FillPath(b, p);
        }
        if (!small)
        {
            using var pen = new Pen(Color.FromArgb(128, Ink), 3.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            float[][] corners =
            {
                new float[] { 12, 21, 12, 17, 12, 12, 17, 12, 21, 12 },
                new float[] { 43, 12, 47, 12, 52, 12, 52, 17, 52, 21 },
                new float[] { 52, 43, 52, 47, 52, 52, 47, 52, 43, 52 },
                new float[] { 21, 52, 17, 52, 12, 52, 12, 47, 12, 43 },
            };
            foreach (var c in corners)
            {
                using var cp = new GraphicsPath();
                cp.AddLine(c[0], c[1], c[2], c[3]);
                cp.AddBezier(c[2], c[3], c[2] + (c[4] - c[2]) * 0.66f, c[3] + (c[5] - c[3]) * 0.66f,
                    c[6] + (c[4] - c[6]) * 0.66f, c[7] + (c[5] - c[7]) * 0.66f, c[6], c[7]);
                cp.AddLine(c[6], c[7], c[8], c[9]);
                g.DrawPath(pen, cp);
            }
        }
        // record dot: top-left, just inside the viewfinder frame (at small sizes there is no frame: same spot, bigger)
        using (var db = new SolidBrush(dot))
        {
            float r = small ? 4.4f : 3.7f, c = small ? 15.5f : 18.6f;
            g.FillEllipse(db, c - r, c - r, 2 * r, 2 * r);
        }
        float s = small ? 1.3f : 1f;
        g.TranslateTransform(32, 32); g.ScaleTransform(s, s); g.TranslateTransform(-32, -32);
        using (var sp = new GraphicsPath())
        {
            sp.AddArc(25.5f, 19f, 13f, 13f, -20, -250);
            sp.AddArc(25.5f, 32f, 13f, 13f, -90, 250);
            using var spen = new Pen(Ink, small ? 5.2f : 4.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawPath(spen, sp);
        }
        g.Restore(state);
    }

    public static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);

    public static Icon MakeIcon(int size, Color dot)
    {
        using var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            Draw(g, 0, 0, size, dot);
        }
        IntPtr h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return icon;
    }
}
