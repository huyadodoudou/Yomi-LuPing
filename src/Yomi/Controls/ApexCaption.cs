namespace Yomi.Controls;

/// <summary>Section caption with the Apex-red tick: "▌ GAME WINDOW".</summary>
public sealed class ApexCaption : Control
{
    public ApexCaption(string text)
    {
        Text = text;
        Font = ApexTheme.Font(8.5f, FontStyle.Bold);
        ForeColor = ApexTheme.Muted;
        BackColor = ApexTheme.Bg;
        Height = 16;
        Width = 14 + TextRenderer.MeasureText(text, Font).Width;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        // Clear background (AllPaintingInWmPaint disables the automatic fill).
        using (var back = new SolidBrush(BackColor))
            g.FillRectangle(back, ClientRectangle);

        using (var red = new SolidBrush(ApexTheme.Red))
            g.FillRectangle(red, 0, (Height - 10) / 2, 3, 10);
        TextRenderer.DrawText(g, Text, Font, new Point(10, (Height - Font.Height) / 2), ForeColor);
    }
}

