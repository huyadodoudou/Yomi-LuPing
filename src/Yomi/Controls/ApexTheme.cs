using System.Drawing.Drawing2D;

namespace Yomi.Controls;

/// <summary>Shared Apex-inspired palette, fonts and drawing helpers.</summary>
public static class ApexTheme
{
    public static readonly Color Bg = Color.FromArgb(16, 16, 16);
    public static readonly Color HeaderBg = Color.FromArgb(21, 21, 21);
    public static readonly Color Panel = Color.FromArgb(28, 28, 28);
    public static readonly Color PanelHover = Color.FromArgb(42, 42, 42);
    public static readonly Color Red = Color.FromArgb(218, 41, 42);
    public static readonly Color RedHover = Color.FromArgb(236, 55, 56);
    public static readonly Color RedDown = Color.FromArgb(184, 30, 31);
    public static readonly Color Text = Color.FromArgb(237, 237, 237);
    public static readonly Color Muted = Color.FromArgb(138, 138, 138);
    public static readonly Color Border = Color.FromArgb(56, 56, 56);

    /// <summary>
    /// Sizes are given in points at 96 DPI and converted to pixels on purpose:
    /// the layout below uses fixed pixel coordinates, so a font that grew with
    /// the display DPI (150 %, 200 %) would overflow its boxes. Pixel-sized text
    /// keeps the UI identical and readable on every scaling factor.
    /// </summary>
    public static Font Font(float size, FontStyle style = FontStyle.Regular)
    {
        var pixels = size * 96f / 72f;
        var font = new Font("Bahnschrift", pixels, style, GraphicsUnit.Pixel);
        if (!font.Name.Equals("Bahnschrift", StringComparison.OrdinalIgnoreCase))
        {
            font.Dispose();
            font = new Font("Segoe UI", pixels, style, GraphicsUnit.Pixel);
        }
        return font;
    }

    public static GraphicsPath Rounded(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0)
        {
            path.AddRectangle(rect);
            return path;
        }
        var d = radius * 2;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

