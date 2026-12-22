// フォルダのタブの並び（ツールバーの下。タブが 1 つのときは MainForm が隠す）。フォーカスは取らない
namespace ImageViewer.App.Chrome;

public sealed class TabBar : Control
{
    private IReadOnlyList<(string Title, string Path)> _tabs = Array.Empty<(string, string)>();
    private int _active = -1;
    private int _hover = -1;      // タブの番号。_tabs.Count なら ＋
    private bool _hoverClose;
    private int _middleDown = -1;
    private readonly ToolTip _toolTip = new();
    private string _tip = "";

    /// <summary>タブがクリックされた（番号）</summary>
    public event EventHandler<int>? TabSelected;
    /// <summary>✕ のクリック・中クリックで閉じる（番号）</summary>
    public event EventHandler<int>? TabCloseRequested;
    /// <summary>＋ がクリックされた</summary>
    public event EventHandler? NewTabRequested;

    public TabBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Dock = DockStyle.Top;
        Height = LogicalToDeviceUnits(34);
        AccessibleName = "タブ";
        AccessibleRole = AccessibleRole.PageTabList;
        ApplyTheme();
    }

    public void ApplyTheme()
    {
        BackColor = Theming.Theme.Current.Surface;
        Invalidate();
    }

    public void SetTabs(IReadOnlyList<(string Title, string Path)> tabs, int active)
    {
        _tabs = tabs;
        _active = active;
        UpdateHover(IsHandleCreated ? PointToClient(MousePosition) : new Point(-1, -1));
        Invalidate();
    }

    // ---- 配置 ----

    /// <summary>タブの位置（数が増えて入りきらなければ、同じ幅ずつ縮める）</summary>
    private Rectangle TabBounds(int index)
    {
        int left = LogicalToDeviceUnits(6), gap = LogicalToDeviceUnits(2), top = LogicalToDeviceUnits(3);
        int available = Width - left * 2 - PlusSize - gap;
        int w = Math.Clamp(available / Math.Max(1, _tabs.Count) - gap, 1, LogicalToDeviceUnits(200));
        return new Rectangle(left + index * (w + gap), top, w, Height - top * 2);
    }

    private int PlusSize => LogicalToDeviceUnits(28);

    private Rectangle PlusBounds
    {
        get
        {
            var next = TabBounds(_tabs.Count);
            return next with { Width = PlusSize };
        }
    }

    /// <summary>✕ の位置。タブが細くて入らないときは空（中クリック・Ctrl+W で閉じる）</summary>
    private Rectangle CloseBounds(Rectangle tab)
    {
        int size = LogicalToDeviceUnits(20);
        if (tab.Width < LogicalToDeviceUnits(56)) return Rectangle.Empty;
        return new Rectangle(tab.Right - size - LogicalToDeviceUnits(4), tab.Y + (tab.Height - size) / 2, size, size);
    }

    private int HitTest(Point p)
    {
        for (int i = 0; i < _tabs.Count; i++)
            if (TabBounds(i).Contains(p)) return i;
        return PlusBounds.Contains(p) ? _tabs.Count : -1;
    }

    // ---- 描画 ----

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theming.Theme.Current;
        var g = e.Graphics;
        int radius = LogicalToDeviceUnits(6), pad = LogicalToDeviceUnits(10);
        for (int i = 0; i < _tabs.Count; i++)
        {
            var r = TabBounds(i);
            bool active = i == _active, hover = i == _hover;
            if (active) Icons.FillRounded(g, r, radius, p.SelectionFill);
            else if (hover) Icons.FillRounded(g, r, radius, p.Hover);

            var close = CloseBounds(r);
            bool showClose = !close.IsEmpty && (active || hover);
            var text = Rectangle.FromLTRB(r.X + Math.Min(pad, r.Width / 6), r.Y, showClose ? close.Left : r.Right - Math.Min(pad, r.Width / 6), r.Bottom);
            TextRenderer.DrawText(g, _tabs[i].Title, Font, text, active ? p.SelectionText : p.TextSecondary,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (!showClose) continue;
            if (hover && _hoverClose) Icons.FillRounded(g, close, LogicalToDeviceUnits(4), p.Pressed);
            DrawIcon(g, Icons.Close, close, 12, active ? p.SelectionText : p.TextSecondary);
        }
        var plus = PlusBounds;
        if (_hover == _tabs.Count) Icons.FillRounded(g, plus, radius, p.Hover);
        DrawIcon(g, Icons.Plus, plus, 14, p.TextStrong);

        using var pen = new Pen(p.Border);
        g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }

    private void DrawIcon(Graphics g, IconPainter icon, Rectangle area, int logicalSize, Color color)
    {
        int size = LogicalToDeviceUnits(logicalSize);
        icon(g, new RectangleF(area.X + (area.Width - size) / 2f, area.Y + (area.Height - size) / 2f, size, size), color);
    }

    // ---- マウス ----

    private void UpdateHover(Point p)
    {
        int hover = ClientRectangle.Contains(p) ? HitTest(p) : -1;
        bool close = hover >= 0 && hover < _tabs.Count && CloseBounds(TabBounds(hover)).Contains(p);
        string tip = hover < 0 ? "" : hover == _tabs.Count ? "新しいタブ (Ctrl+Shift+T)" : close ? "タブを閉じる (Ctrl+W)" : _tabs[hover].Path;
        if (tip != _tip) _toolTip.SetToolTip(this, _tip = tip);
        if (hover == _hover && close == _hoverClose) return;
        _hover = hover;
        _hoverClose = close;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        UpdateHover(e.Location);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        UpdateHover(new Point(-1, -1));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        int i = HitTest(e.Location);
        _middleDown = e.Button == MouseButtons.Middle ? i : -1;
        if (e.Button != MouseButtons.Left || i < 0) return;
        if (i == _tabs.Count) NewTabRequested?.Invoke(this, EventArgs.Empty);
        else if (CloseBounds(TabBounds(i)).Contains(e.Location)) TabCloseRequested?.Invoke(this, i);
        else if (i != _active) TabSelected?.Invoke(this, i);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Middle) return;
        int i = HitTest(e.Location);
        if (i >= 0 && i == _middleDown && i < _tabs.Count) TabCloseRequested?.Invoke(this, i);
        _middleDown = -1;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _toolTip.Dispose();
        base.Dispose(disposing);
    }
}
