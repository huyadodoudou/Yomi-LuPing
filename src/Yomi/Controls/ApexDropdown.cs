using System.Drawing.Drawing2D;

namespace Yomi.Controls;

/// <summary>
/// Fully owner-drawn dropdown: dark field, red border on hover, dark popup list
/// with the selected entry highlighted in Apex red. The popup is an in-form
/// panel (not a separate window), so it never steals focus or reorders windows.
/// </summary>
public sealed class ApexDropdown : Control, IMessageFilter
{
    private const int WmLButtonDown = 0x0201;
    private const int WmRButtonDown = 0x0204;

    private readonly List<object> _items = new();
    private int _selectedIndex = -1;
    private bool _hover;
    private Panel? _popupPanel;
    private ListBox? _popupList;
    private Form? _hookForm;
    private EventHandler? _formDeactivate;

    public string DisplayMember { get; set; } = string.Empty;

    public IReadOnlyList<object> Items => _items;

    public object? SelectedItem =>
        _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (value == _selectedIndex) return;
            _selectedIndex = value;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? SelectedIndexChanged;

    /// <summary>Raised just before the popup list is shown (used to lazily load data).</summary>
    public event EventHandler? PopupOpening;

    public ApexDropdown()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 30;
        Font = ApexTheme.Font(9f);
        Cursor = Cursors.Hand;
    }

    public void SetItems(IEnumerable<object> items, object? select = null)
    {
        // An open popup holds the old items; close it so a click cannot select
        // a stale index from the replaced list.
        ClosePopup();
        _items.Clear();
        _items.AddRange(items);
        var index = select is null ? -1 : _items.IndexOf(select);
        _selectedIndex = index;
        Invalidate();
    }

    public string GetText(object item)
    {
        if (!string.IsNullOrEmpty(DisplayMember))
        {
            var property = item.GetType().GetProperty(DisplayMember);
            if (property is not null) return property.GetValue(item)?.ToString() ?? "";
        }
        return item.ToString() ?? "";
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using (var back = new SolidBrush(Parent?.BackColor ?? ApexTheme.Bg))
            g.FillRectangle(back, ClientRectangle);

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = ApexTheme.Rounded(rect, 3);
        using (var brush = new SolidBrush(Enabled ? ApexTheme.Panel : Color.FromArgb(23, 23, 23)))
            g.FillPath(brush, path);
        using (var pen = new Pen(_hover && Enabled ? ApexTheme.Red : ApexTheme.Border, 1f))
            g.DrawPath(pen, path);

        var text = SelectedItem is null ? "" : GetText(SelectedItem);
        TextRenderer.DrawText(g, text, Font, new Rectangle(10, 0, Width - 34, Height),
            Enabled ? ApexTheme.Text : ApexTheme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

        var cx = Width - 15;
        var cy = Height / 2;
        using var chevron = new Pen(Enabled ? ApexTheme.Muted : Color.DimGray, 1.6f);
        g.DrawLines(chevron, new[]
        {
            new Point(cx - 4, cy - 2), new Point(cx, cy + 2), new Point(cx + 4, cy - 2),
        });
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && Enabled) OpenPopup();
    }

    /// <summary>Opens the popup list (also used by the automated UI test).</summary>
    public void OpenPopup()
    {
        if (_popupPanel is not null)
        {
            ClosePopup();
            return;
        }
        if (_items.Count == 0 || !Enabled) return;
        var form = FindForm();
        if (form is null) return;

        PopupOpening?.Invoke(this, EventArgs.Empty);

        var list = new ListBox
        {
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 24,
            BorderStyle = BorderStyle.None,
            BackColor = Color.FromArgb(22, 22, 22),
            ForeColor = ApexTheme.Text,
            IntegralHeight = false,
            Font = Font,
            Dock = DockStyle.Fill,
        };
        foreach (var item in _items) list.Items.Add(item);
        if (_selectedIndex >= 0) list.SelectedIndex = _selectedIndex;
        list.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            using var back = new SolidBrush(list.BackColor);
            e.Graphics.FillRectangle(back, e.Bounds);
            var item = list.Items[e.Index];
            var text = item is null ? "" : GetText(item);
            using var fore = new SolidBrush(e.Index == list.SelectedIndex ? ApexTheme.Red : ApexTheme.Text);
            e.Graphics.DrawString(text, list.Font, fore, e.Bounds.X + 8, e.Bounds.Y + 4);
        };
        list.MouseClick += (_, _) =>
        {
            if (list.SelectedIndex >= 0)
            {
                SelectedIndex = list.SelectedIndex;
                ClosePopup();
            }
        };
        list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && list.SelectedIndex >= 0)
            {
                SelectedIndex = list.SelectedIndex;
                ClosePopup();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                ClosePopup();
            }
        };

        var panel = new Panel
        {
            BackColor = ApexTheme.Border,
            Padding = new Padding(1),
            Size = new Size(Width, Math.Min(_items.Count, 8) * list.ItemHeight + 2),
        };
        panel.Controls.Add(list);

        var origin = PointToScreen(Point.Empty);
        var formPoint = form.PointToClient(origin);
        var y = formPoint.Y + Height;
        if (y + panel.Height > form.ClientSize.Height - 2) y = formPoint.Y - panel.Height;
        panel.Location = new Point(formPoint.X, Math.Max(2, y));

        form.Controls.Add(panel);
        panel.BringToFront();
        // Give the list focus so Enter/Escape actually reach its KeyDown handler
        // (a ListBox without focus never sees the keys).
        list.Focus();

        _popupPanel = panel;
        _popupList = list;
        _hookForm = form;
        _formDeactivate = (_, _) => ClosePopup();
        form.Deactivate += _formDeactivate;
        // The popup is positioned in form coordinates: moving or resizing the
        // window would leave it floating in the wrong place.
        form.LocationChanged += _formDeactivate;
        form.SizeChanged += _formDeactivate;
        Application.AddMessageFilter(this);
    }

    /// <summary>Closes the popup list.</summary>
    public void ClosePopup()
    {
        var panel = _popupPanel;
        _popupPanel = null;
        _popupList = null;
        Application.RemoveMessageFilter(this);
        if (_hookForm is not null && _formDeactivate is not null)
        {
            _hookForm.Deactivate -= _formDeactivate;
            _hookForm.LocationChanged -= _formDeactivate;
            _hookForm.SizeChanged -= _formDeactivate;
        }
        _hookForm = null;
        _formDeactivate = null;
        if (panel is null) return;
        panel.Dispose();
    }

    bool IMessageFilter.PreFilterMessage(ref Message m)
    {
        if (_popupPanel is null) return false;
        if (m.Msg != WmLButtonDown && m.Msg != WmRButtonDown) return false;
        var target = Control.FromHandle(m.HWnd);
        // Clicks inside the popup list or on the dropdown itself are handled normally.
        if (target is not null && (target == this || target == _popupPanel || target == _popupList))
            return false;
        ClosePopup();
        return false;
    }

    internal bool HasPopupForTest => _popupPanel is not null;

    internal void SelectForTest(int index)
    {
        if (_popupList is null) return;
        _popupList.SelectedIndex = index;
        if (_popupList.SelectedIndex >= 0)
        {
            SelectedIndex = _popupList.SelectedIndex;
            ClosePopup();
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        ClosePopup();
        base.OnHandleDestroyed(e);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
}

