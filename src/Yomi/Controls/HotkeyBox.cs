using System.Drawing.Drawing2D;
using Yomi.Core;

namespace Yomi.Controls;

/// <summary>
/// A field that shows a hotkey and lets the user rebind it: click, press the
/// new combination, done. Esc cancels, Delete clears. On hover a reset (↺) and
/// a clear (✕) affordance appear; F-keys can be bare, other keys need a modifier.
/// </summary>
public sealed class HotkeyBox : Control
{
    private HotkeyBinding _binding = HotkeyBinding.None;
    private bool _capturing;
    private bool _hover;

    public string Prefix { get; set; } = "";

    /// <summary>Binding restored by the ↺ affordance.</summary>
    public HotkeyBinding DefaultBinding { get; set; } = HotkeyBinding.None;

    public HotkeyBinding Binding
    {
        get => _binding;
        set
        {
            _binding = value;
            Invalidate();
        }
    }

    public event EventHandler? BindingChanged;

    public HotkeyBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Height = 30;
        Font = ApexTheme.Font(9f);
        TabStop = true;
        Cursor = Cursors.Hand;
    }

    private Rectangle ClearRect => new(Width - 22, (Height - 14) / 2, 14, 14);
    private Rectangle ResetRect => new(Width - 44, (Height - 14) / 2, 14, 14);

    private void SetBinding(HotkeyBinding binding)
    {
        _binding = binding;
        Invalidate();
        BindingChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var back = new SolidBrush(Parent?.BackColor ?? ApexTheme.Bg))
            g.FillRectangle(back, ClientRectangle);

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = ApexTheme.Rounded(rect, 3);
        using (var fill = new SolidBrush(ApexTheme.Panel)) g.FillPath(fill, path);
        using (var pen = new Pen(_capturing || _hover ? ApexTheme.Red : ApexTheme.Border, 1f)) g.DrawPath(pen, path);

        if (_capturing)
        {
            TextRenderer.DrawText(g, "按下新的快捷键… (Esc 取消 · Delete 清空)", Font,
                new Rectangle(10, 0, Width - 14, Height), ApexTheme.Red,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return;
        }

        var textRight = _hover ? Width - 50 : Width - 10;
        var x = 10;
        if (!string.IsNullOrEmpty(Prefix))
        {
            TextRenderer.DrawText(g, Prefix, Font, new Point(x, (Height - Font.Height) / 2), ApexTheme.Muted);
            x += TextRenderer.MeasureText(Prefix, Font).Width;
        }
        TextRenderer.DrawText(g, _binding.IsEmpty ? "<未设置>" : _binding.Text, Font,
            new Rectangle(x, 0, Math.Max(0, textRight - x), Height),
            _binding.IsEmpty ? ApexTheme.Muted : ApexTheme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

        if (_hover)
        {
            TextRenderer.DrawText(g, "↺", Font, ResetRect,
                _binding == DefaultBinding ? ApexTheme.Border : ApexTheme.Muted, TextFormatFlags.HorizontalCenter);
            TextRenderer.DrawText(g, "✕", Font, ClearRect,
                _binding.IsEmpty ? ApexTheme.Border : ApexTheme.Muted, TextFormatFlags.HorizontalCenter);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _capturing) return;
        if (_hover && ClearRect.Contains(e.Location))
        {
            SetBinding(HotkeyBinding.None);
            return;
        }
        if (_hover && ResetRect.Contains(e.Location))
        {
            SetBinding(DefaultBinding);
            return;
        }
        _capturing = true;
        Invalidate();
        Focus();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        if (!_capturing) return;
        _capturing = false;
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!_capturing) return base.ProcessCmdKey(ref msg, keyData);
        var key = keyData & Keys.KeyCode;
        if (key == Keys.Escape || key is Keys.Back or Keys.Delete)
        {
            _capturing = false;
            if (key is Keys.Back or Keys.Delete) SetBinding(HotkeyBinding.None);
            else Invalidate();
            return true;
        }
        if (HotkeyBinding.TryCreate(keyData, out var binding))
        {
            _capturing = false;
            SetBinding(binding);
        }
        // Swallow everything while capturing (including modifier-only presses).
        return true;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
}

