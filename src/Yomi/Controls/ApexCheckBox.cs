using System.Drawing.Drawing2D;

namespace Yomi.Controls;

/// <summary>Checkbox drawn as a sharp square with an Apex-red fill when checked.</summary>
public sealed class ApexCheckBox : CheckBox
{
    private bool _hover;

    public ApexCheckBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoSize = false;
        Height = 22;
        Font = ApexTheme.Font(9f);
        Cursor = Cursors.Hand;
        BackColor = ApexTheme.Bg;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // AllPaintingInWmPaint skips automatic background painting: clear it ourselves,
        // otherwise old text pixels survive under new ones ("ghosting").
        using (var back = new SolidBrush(BackColor))
            g.FillRectangle(back, ClientRectangle);

        var box = new Rectangle(0, (Height - 15) / 2, 15, 15);
        using (var path = ApexTheme.Rounded(box, 2))
        {
            var fill = Checked ? ApexTheme.Red : Color.FromArgb(24, 24, 24);
            using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
            using var pen = new Pen(Checked ? ApexTheme.Red : (_hover ? ApexTheme.Muted : ApexTheme.Border), 1f);
            g.DrawPath(pen, path);
        }

        if (Checked)
        {
            using var check = new Pen(Color.White, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            var x = box.X + 3.5f;
            var y = box.Y + 7.8f;
            g.DrawLines(check, new[]
            {
                new PointF(x, y),
                new PointF(x + 3f, y + 3f),
                new PointF(x + 7.5f, y - 4f),
            });
        }

        var fore = Enabled ? ApexTheme.Text : ApexTheme.Muted;
        TextRenderer.DrawText(g, Text, Font, new Rectangle(22, 0, Width - 22, Height), fore,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
}

