using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace TrayHub;

static class Art
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    static readonly Color Accent = Color.FromArgb(0, 120, 212);
    static readonly Color Busy = Color.FromArgb(118, 118, 118);
    static readonly Color Awake = Color.FromArgb(16, 137, 62);

    /// Tray icon: circle with a download arrow; red badge with the update count.
    public static Icon Make(int count, bool busy, bool awake, int size = 32)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            float k = size / 32f;
            using (var b = new SolidBrush(busy ? Busy : awake ? Awake : Accent))
                g.FillEllipse(b, 1 * k, 1 * k, 30 * k, 30 * k);
            using (var pen = new Pen(Color.White, 3.2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLine(pen, 16 * k, 7 * k, 16 * k, 19 * k);
                g.DrawLines(pen, new[] { new PointF(10.5f * k, 14 * k), new PointF(16 * k, 19.5f * k), new PointF(21.5f * k, 14 * k) });
                g.DrawLine(pen, 10 * k, 24.5f * k, 22 * k, 24.5f * k);
            }
            if (count > 0 && !busy)
            {
                var text = count > 9 ? "9+" : count.ToString();
                float d = 17 * k;
                var r = new RectangleF(size - d, 0, d, d);
                using (var red = new SolidBrush(Color.FromArgb(220, 38, 38))) g.FillEllipse(red, r);
                using var f = new Font("Segoe UI", (count > 9 ? 7.5f : 9.5f) * k, FontStyle.Bold, GraphicsUnit.Pixel);
                using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(text, f, Brushes.White, new RectangleF(r.X, r.Y + 0.5f * k, r.Width, r.Height), sf);
            }
        }
        IntPtr h = bmp.GetHicon();
        try { using var tmp = Icon.FromHandle(h); return (Icon)tmp.Clone(); }
        finally { DestroyIcon(h); }
    }
}
