using System.Drawing.Drawing2D;

namespace Yomi.Controls;

/// <summary>Flat, angular button with hover states. Accent = Apex red.</summary>
public sealed class ApexButton : Button
{
    private bool _hover;
    private bool _down;

    public bool Accent { get; set; }

    public ApexButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Font = ApexTheme.Font(8.5f, FontStyle.Bold);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // Clear background (AllPaintingInWmPaint disables the automatic fill).
        using (var back = new SolidBrush(Parent?.BackColor ?? ApexTheme.Bg))
            g.FillRectangle(back, ClientRectangle);

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = ApexTheme.Rounded(rect, 3);

        Color fill;
        if (!Enabled) fill = Color.FromArgb(24, 24, 24);
        else if (Accent) fill = _down ? ApexTheme.RedDown : _hover ? ApexTheme.RedHover : ApexTheme.Red;
        else fill = _down ? ApexTheme.PanelHover : _hover ? Color.FromArgb(38, 38, 38) : ApexTheme.Panel;

        using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        if (!Accent)
        {
            using var pen = new Pen(_hover && Enabled ? ApexTheme.Red : ApexTheme.Border, 1f);
            g.DrawPath(pen, path);
        }

        var fore = Enabled ? (Accent ? Color.White : ApexTheme.Text) : ApexTheme.Muted;
        TextRenderer.DrawText(g, Text, Font, rect, fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) _down = true;
        Invalidate();
        base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
}

