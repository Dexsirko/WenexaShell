using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui.Files;

public enum ViewMode { Grid, List }

/// <summary>Ce que montrent les colonnes 2 et 3 de la vue liste.</summary>
public enum ColumnSet { Folder, Search, Trash }

/// <summary>
/// Vue des fichiers virtualisee (grille ou liste) : seules les tuiles visibles existent, elles sont recyclees au defilement.
/// La geometrie est fixe (index -> rectangle), ce qui rend la selection au rectangle et le clavier simples et rapides.
/// </summary>
internal sealed class FileCanvas : Panel
{
    public ScrollViewer Scroller { get; }
    private IReadOnlyList<FileItem> _items = Array.Empty<FileItem>();
    private readonly Dictionary<FileItem, int> _index = new();
    private readonly Dictionary<FileItem, Tile> _live = new();
    private readonly Stack<Tile> _pool = new();
    private readonly Border _band = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1.5), IsHitTestVisible = false };
    private readonly TextBox _rename;
    private readonly StackPanel _empty = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TextBlock _emptyText = Kit.Text("", 15, "OnSurfaceVariant");

    public HashSet<FileItem> Selection { get; } = new();
    public FileItem? Cursor2 { get; private set; }
    public IReadOnlyList<FileItem> Items => _items;
    public ViewMode Mode { get; private set; } = ViewMode.Grid;
    public int IconSize { get; private set; } = 64;
    public bool Thumbs { get; set; } = true;
    public bool SystemIcons { get; set; }
    public ColumnSet Columns { get; set; } = ColumnSet.Folder;
    public HashSet<string> CutPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

    public event Action? SelectionChanged;
    public event Action<FileItem>? ItemActivated;
    public event Action<FileItem>? ItemMiddleClicked;
    public event Action<FileItem?, Point>? ContextRequested;
    public event Action<IReadOnlyList<FileItem>>? DragRequested;
    public event Action<FileItem, string>? RenameCommitted;
    public event Action? LayoutColumnsChanged;

    // geometrie
    private const double Pad = 12;
    private double _tileW = 120, _tileH = 130, _gapX = 6, _gapY = 6, _width, _extent;
    private int _cols = 1, _firstRow = -1, _lastRow = -1;
    public bool ShowC2 { get; private set; } = true;
    public bool ShowC3 { get; private set; } = true;
    public bool ShowC4 { get; private set; } = true;
    public const double C2W = 150, C3W = 180, C4W = 96, IconCol = 30, RowPadL = 10;

    // animations
    private long _animStamp;
    private int _animOrder;
    private HashSet<string>? _animOnly;

    public FileCanvas()
    {
        Background = Brushes.Transparent;
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = false;
        Scroller = new ScrollViewer
        {
            Content = this, CanContentScroll = false, Focusable = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Scroller.ScrollChanged += (_, e) =>
        {
            if (e.ViewportWidthChange != 0) InvalidateMeasure();
            if (RowsChanged()) InvalidateMeasure();
            else if (_renaming != null) InvalidateArrange();
        };
        _band.SetResourceReference(Border.BorderBrushProperty, "Primary");
        _band.SetResourceReference(Border.BackgroundProperty, "PrimaryContainer");
        _band.Opacity = 0.55;
        SetZIndex(_band, 100);
        Children.Add(_band);

        _rename = Field.Create("", 100);
        _rename.Visibility = Visibility.Collapsed;
        _rename.Width = double.NaN;
        _rename.Padding = new Thickness(6, 3, 6, 3);
        _rename.FontSize = 13;
        SetZIndex(_rename, 101);
        _rename.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; CommitRename(); }
            else if (e.Key == Key.Escape) { e.Handled = true; CancelRename(); }
        };
        _rename.LostKeyboardFocus += (_, _) => { if (_renaming != null) CommitRename(); };
        Children.Add(_rename);

        var ic = Kit.Icon(Icons.FolderOpen, 56, "SurfaceHighest");
        ic.Margin = new Thickness(0, 0, 0, 10);
        _empty.Children.Add(ic);
        _emptyText.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Children.Add(_emptyText);
        SetZIndex(_empty, 50);
        Children.Add(_empty);

        _scrollTimer.Tick += (_, _) => AutoScroll();
    }

    // ------------------------------------------------------------------ donnees

    public void SetItems(IReadOnlyList<FileItem> items, bool animate, ICollection<string>? keepSelected = null, string? cursorPath = null, HashSet<string>? previousPaths = null)
    {
        if (_renaming != null) CancelRename();
        _items = items;
        _index.Clear();
        for (int i = 0; i < items.Count; i++) _index[items[i]] = i;
        Selection.Clear();
        Cursor2 = null;
        _anchor = -1;
        if (keepSelected != null && keepSelected.Count > 0)
        {
            var set = keepSelected as HashSet<string> ?? new HashSet<string>(keepSelected, StringComparer.OrdinalIgnoreCase);
            foreach (var it in items) if (set.Contains(it.Path)) Selection.Add(it);
        }
        if (cursorPath != null) Cursor2 = items.FirstOrDefault(i => string.Equals(i.Path, cursorPath, StringComparison.OrdinalIgnoreCase));
        Cursor2 ??= Selection.FirstOrDefault();
        if (Cursor2 != null) _anchor = _index[Cursor2];
        RecycleAll();
        _animStamp = animate || previousPaths != null ? Environment.TickCount64 : 0;
        _animOrder = 0;
        _animOnly = animate ? null : previousPaths;
        _firstRow = _lastRow = -1;
        InvalidateMeasure();
        SelectionChanged?.Invoke();
    }

    public void SetEmptyText(string text) => _emptyText.Text = text;

    public void SetMode(ViewMode mode, int iconSize)
    {
        if (mode == Mode && iconSize == IconSize) return;
        bool sizeChanged = iconSize != IconSize || mode != Mode;
        Mode = mode;
        IconSize = iconSize;
        RecycleAll();
        ClearPool();
        if (sizeChanged) foreach (var it in _items) { it.Image = null; it.ImageIsThumb = false; }
        _firstRow = _lastRow = -1;
        InvalidateMeasure();
    }

    /// <summary>Redessine les tuiles visibles (selection, coupe, icones...).</summary>
    public void RefreshTiles() { foreach (var t in _live.Values) t.Render(); }

    public void RefreshIcons()
    {
        foreach (var it in _items) { it.Image = null; it.ImageIsThumb = false; }
        RecycleAll();
        ClearPool();
        _firstRow = _lastRow = -1;
        InvalidateMeasure();
    }

    public int IndexOf(FileItem it) => _index.TryGetValue(it, out int i) ? i : -1;

    public List<FileItem> SelectedInOrder() => Selection.OrderBy(IndexOf).ToList();

    // ------------------------------------------------------------------ geometrie

    private double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;

    private void ComputeLayout(double width)
    {
        _width = width;
        double inner = Math.Max(100, width - 2 * Pad);
        if (Mode == ViewMode.Grid)
        {
            _tileW = Math.Max(96, IconSize + 52);
            _tileH = IconSize + 66;
            _gapX = 6; _gapY = 6;
            _cols = Math.Max(1, (int)((inner + _gapX) / (_tileW + _gapX)));
            // on repartit le reste : la grille occupe toute la largeur, comme Nautilus
            if (_cols > 1) _gapX = Math.Min(40, (inner - _cols * _tileW) / (_cols - 1));
        }
        else
        {
            _tileW = inner;
            _tileH = 36;
            _gapX = 0; _gapY = 2;
            _cols = 1;
            bool c2 = inner > 430, c3 = inner > 640, c4 = inner > 330;
            if (c2 != ShowC2 || c3 != ShowC3 || c4 != ShowC4)
            {
                ShowC2 = c2; ShowC3 = c3; ShowC4 = c4;
                RecycleAll();
                ClearPool();
                Dispatcher.BeginInvoke(() => LayoutColumnsChanged?.Invoke());
            }
        }
        int rows = (_items.Count + _cols - 1) / _cols;
        _extent = rows == 0 ? 0 : 2 * Pad + rows * _tileH + (rows - 1) * _gapY;
    }

    public Rect ItemRect(int i)
    {
        int row = i / _cols, col = i % _cols;
        return new Rect(Pad + col * (_tileW + _gapX), Pad + row * (_tileH + _gapY), _tileW, _tileH);
    }

    public int IndexAt(Point p)
    {
        if (_items.Count == 0) return -1;
        int row = (int)Math.Floor((p.Y - Pad) / (_tileH + _gapY));
        int col = Mode == ViewMode.List ? 0 : (int)Math.Floor((p.X - Pad) / (_tileW + _gapX));
        if (row < 0 || col < 0 || col >= _cols) return -1;
        int i = row * _cols + col;
        if (i >= _items.Count) return -1;
        return ItemRect(i).Contains(p) ? i : -1;
    }

    public FileItem? ItemAt(Point p) { int i = IndexAt(p); return i >= 0 ? _items[i] : null; }

    private (int First, int Last) VisibleRows()
    {
        double off = Scroller.VerticalOffset, vh = Scroller.ViewportHeight > 0 ? Scroller.ViewportHeight : 1200;
        double rh = _tileH + _gapY;
        int over = Mode == ViewMode.List ? 6 : 2;
        int first = Math.Max(0, (int)Math.Floor((off - Pad) / rh) - over);
        int last = (int)Math.Floor((off + vh - Pad) / rh) + over;
        return (first, last);
    }

    private bool RowsChanged()
    {
        var (f, l) = VisibleRows();
        return f != _firstRow || l != _lastRow;
    }

    protected override Size MeasureOverride(Size available)
    {
        double w = double.IsInfinity(available.Width) || available.Width <= 0 ? Math.Max(200, Scroller.ViewportWidth) : available.Width;
        ComputeLayout(w);
        Realize();
        var tileSize = new Size(_tileW, _tileH);
        foreach (var t in _live.Values) t.Measure(tileSize);
        _band.Measure(available);
        _empty.Measure(new Size(w, double.PositiveInfinity));
        if (_renaming != null) _rename.Measure(new Size(RenameWidth(), double.PositiveInfinity));
        double vh = Scroller.ViewportHeight > 0 ? Scroller.ViewportHeight : 0;
        return new Size(w, Math.Max(_extent, vh > 0 ? vh - 1 : 0));
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var (item, t) in _live)
            if (_index.TryGetValue(item, out int i)) t.Arrange(ItemRect(i));
        if (_band.Visibility == Visibility.Visible) _band.Arrange(_bandRect);
        else _band.Arrange(new Rect(0, 0, 0, 0));
        bool empty = _items.Count == 0 && _emptyText.Text.Length > 0;
        _empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        double vh = Scroller.ViewportHeight > 0 ? Scroller.ViewportHeight : final.Height;
        _empty.Arrange(new Rect(0, Math.Max(40, vh / 2 - 70), final.Width, _empty.DesiredSize.Height));
        if (_renaming != null && _index.TryGetValue(_renaming, out int ri))
        {
            var r = ItemRect(ri);
            double w = RenameWidth();
            Rect box = Mode == ViewMode.Grid
                ? new Rect(r.X + (r.Width - w) / 2, r.Y + IconSize + 12, w, Math.Max(28, _rename.DesiredSize.Height))
                : new Rect(r.X + RowPadL + IconCol - 6, r.Y + 3, w, r.Height - 6);
            _rename.Arrange(box);
        }
        else _rename.Arrange(new Rect(0, 0, 0, 0));
        return final;
    }

    private double RenameWidth() => Mode == ViewMode.Grid ? _tileW + 24 : Math.Max(160, _tileW - RowPadL - IconCol - (ShowC2 ? C2W : 0) - (ShowC3 ? C3W : 0) - (ShowC4 ? C4W : 0) - 4);

    // ------------------------------------------------------------------ virtualisation

    private void Realize()
    {
        var (first, last) = VisibleRows();
        _firstRow = first; _lastRow = last;
        int from = first * _cols, to = Math.Min(_items.Count - 1, (last + 1) * _cols - 1);
        // on rend les tuiles sorties de la vue
        List<FileItem>? gone = null;
        foreach (var (item, t) in _live)
        {
            int i = _index.TryGetValue(item, out int k) ? k : -1;
            if (i < from || i > to) (gone ??= new()).Add(item);
        }
        if (gone != null) foreach (var g in gone) Recycle(g);
        if (from > to) return;
        bool animating = _animStamp != 0 && Environment.TickCount64 - _animStamp < 450;
        for (int i = from; i <= to; i++)
        {
            var item = _items[i];
            if (_live.ContainsKey(item)) continue;
            var t = _pool.Count > 0 ? _pool.Pop() : new Tile(this);
            if (t.Parent == null) Children.Add(t);
            t.Visibility = Visibility.Visible;
            _live[item] = t;
            t.Bind(item);
            if (animating && (_animOnly == null || !_animOnly.Contains(item.Path)))
                t.Appear(Math.Min(_animOrder++, 18) * 14);
        }
        if (!animating) _animStamp = 0;
    }

    private void Recycle(FileItem item)
    {
        if (!_live.Remove(item, out var t)) return;
        t.Unbind();
        t.Visibility = Visibility.Collapsed;
        _pool.Push(t);
    }

    private void RecycleAll()
    {
        foreach (var k in _live.Keys.ToList()) Recycle(k);
        if (_pool.Count > 0 && _pool.Peek().ModeBuilt != Mode) ClearPool();
    }

    private void ClearPool()
    {
        foreach (var t in _pool) Children.Remove(t);
        _pool.Clear();
    }

    internal void OnImageLoaded(FileItem item)
    {
        if (_live.TryGetValue(item, out var t)) t.RenderIcon(fade: true);
    }

    internal int RequestPx => Mode == ViewMode.Grid ? Bucket(IconSize * Dpi) : Bucket(22 * Dpi);
    private static int Bucket(double px) => px <= 24 ? 24 : px <= 32 ? 32 : px <= 48 ? 48 : px <= 64 ? 64 : px <= 96 ? 96 : px <= 128 ? 128 : px <= 192 ? 192 : 256;

    // ------------------------------------------------------------------ selection

    private int _anchor = -1;

    public void SelectOnly(FileItem? it, bool scroll = false)
    {
        Selection.Clear();
        if (it != null) { Selection.Add(it); Cursor2 = it; _anchor = IndexOf(it); if (scroll) ScrollIntoView(_anchor); }
        RefreshTiles();
        SelectionChanged?.Invoke();
    }

    public void SelectPaths(ICollection<string> paths, bool scroll = true)
    {
        Selection.Clear();
        var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        foreach (var it in _items) if (set.Contains(it.Path)) Selection.Add(it);
        Cursor2 = SelectedInOrder().FirstOrDefault();
        if (Cursor2 != null) { _anchor = IndexOf(Cursor2); if (scroll) ScrollIntoView(_anchor); }
        RefreshTiles();
        SelectionChanged?.Invoke();
    }

    public void SelectAll()
    {
        Selection.Clear();
        foreach (var it in _items) Selection.Add(it);
        RefreshTiles();
        SelectionChanged?.Invoke();
    }

    public void ClearSelection()
    {
        if (Selection.Count == 0) return;
        Selection.Clear();
        RefreshTiles();
        SelectionChanged?.Invoke();
    }

    private void SelectRange(int a, int b, bool add)
    {
        if (!add) Selection.Clear();
        if (a > b) (a, b) = (b, a);
        for (int i = Math.Max(0, a); i <= b && i < _items.Count; i++) Selection.Add(_items[i]);
    }

    private void SetCursor(int i)
    {
        Cursor2 = i >= 0 && i < _items.Count ? _items[i] : null;
    }

    public void ScrollIntoView(int i)
    {
        if (i < 0 || i >= _items.Count) return;
        var r = ItemRect(i);
        double off = Scroller.VerticalOffset, vh = Scroller.ViewportHeight;
        if (r.Top - Pad < off) Scroller.ScrollToVerticalOffset(Math.Max(0, r.Top - Pad));
        else if (r.Bottom + Pad > off + vh) Scroller.ScrollToVerticalOffset(r.Bottom + Pad - vh);
    }

    // ------------------------------------------------------------------ souris

    private Point _press;
    private FileItem? _pressItem, _deferSelect;
    private bool _banding;
    private Point _bandStart, _bandEnd;
    private Rect _bandRect;
    private HashSet<FileItem> _bandBase = new();
    private readonly System.Windows.Threading.DispatcherTimer _scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private FileItem? _dropTarget;

    public FileItem? DropTarget
    {
        get => _dropTarget;
        set
        {
            if (ReferenceEquals(_dropTarget, value)) return;
            var old = _dropTarget;
            _dropTarget = value;
            if (old != null && _live.TryGetValue(old, out var a)) a.Render();
            if (value != null && _live.TryGetValue(value, out var b)) b.Render();
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_renaming != null && !_rename.IsMouseOver) CommitRename();
        Focus();
        var p = e.GetPosition(this);
        int i = IndexAt(p);
        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) != 0, shift = (mods & ModifierKeys.Shift) != 0;
        if (i >= 0)
        {
            var it = _items[i];
            if (e.ClickCount == 2 && !ctrl && !shift)
            {
                e.Handled = true;
                _pressItem = null;
                ItemActivated?.Invoke(it);
                return;
            }
            if (ctrl && !shift)
            {
                if (!Selection.Remove(it)) Selection.Add(it);
                _anchor = i;
                SetCursor(i);
            }
            else if (shift)
            {
                SelectRange(_anchor >= 0 ? _anchor : i, i, add: ctrl);
                SetCursor(i);
            }
            else if (Selection.Contains(it)) { _deferSelect = it; SetCursor(i); }
            else { Selection.Clear(); Selection.Add(it); _anchor = i; SetCursor(i); }
            _press = p;
            _pressItem = it;
            CaptureMouse();
            RefreshTiles();
            SelectionChanged?.Invoke();
        }
        else
        {
            _bandBase = ctrl || shift ? new HashSet<FileItem>(Selection) : new HashSet<FileItem>();
            if (!ctrl && !shift) ClearSelection();
            _banding = true;
            _bandStart = _bandEnd = p;
            CaptureMouse();
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        if (_pressItem != null)
        {
            if (Math.Abs(p.X - _press.X) > SystemParameters.MinimumHorizontalDragDistance + 2 || Math.Abs(p.Y - _press.Y) > SystemParameters.MinimumVerticalDragDistance + 2)
            {
                _pressItem = null;
                _deferSelect = null;
                ReleaseMouseCapture();
                var sel = SelectedInOrder();
                if (sel.Count > 0) DragRequested?.Invoke(sel);
            }
            return;
        }
        if (_banding)
        {
            _bandEnd = p;
            UpdateBand();
            double y = e.GetPosition(Scroller).Y;
            if (y < 24 || y > Scroller.ViewportHeight - 24) { if (!_scrollTimer.IsEnabled) _scrollTimer.Start(); }
            else _scrollTimer.Stop();
        }
    }

    private void AutoScroll()
    {
        if (!_banding) { _scrollTimer.Stop(); return; }
        var y = Mouse.GetPosition(Scroller).Y;
        double dy = y < 24 ? -Math.Min(40, (24 - y) * 0.8 + 4) : y > Scroller.ViewportHeight - 24 ? Math.Min(40, (y - Scroller.ViewportHeight + 24) * 0.8 + 4) : 0;
        if (dy == 0) return;
        Scroller.ScrollToVerticalOffset(Math.Clamp(Scroller.VerticalOffset + dy, 0, Scroller.ScrollableHeight));
        _bandEnd = Mouse.GetPosition(this);
        UpdateBand();
    }

    private void UpdateBand()
    {
        var r = new Rect(_bandStart, _bandEnd);
        _bandRect = r;
        _band.Visibility = r.Width > 3 || r.Height > 3 ? Visibility.Visible : Visibility.Collapsed;
        Selection.Clear();
        foreach (var b in _bandBase) Selection.Add(b);
        if (_items.Count > 0 && (r.Width > 1 || r.Height > 1))
        {
            double rh = _tileH + _gapY, cw = _tileW + _gapX;
            int r0 = Math.Max(0, (int)Math.Floor((r.Top - Pad) / rh)), r1 = (int)Math.Floor((r.Bottom - Pad) / rh);
            int c0 = Mode == ViewMode.List ? 0 : Math.Max(0, (int)Math.Floor((r.Left - Pad) / cw));
            int c1 = Mode == ViewMode.List ? 0 : Math.Min(_cols - 1, (int)Math.Floor((r.Right - Pad) / cw));
            for (int row = r0; row <= r1; row++)
                for (int col = c0; col <= c1; col++)
                {
                    int i = row * _cols + col;
                    if (i >= _items.Count) break;
                    if (ItemRect(i).IntersectsWith(r)) Selection.Add(_items[i]);
                }
        }
        RefreshTiles();
        InvalidateArrange();
        SelectionChanged?.Invoke();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_deferSelect != null)
        {
            SelectOnly(_deferSelect);
            _deferSelect = null;
        }
        _pressItem = null;
        if (_banding)
        {
            _banding = false;
            _scrollTimer.Stop();
            _band.Visibility = Visibility.Collapsed;
            if (Cursor2 == null || !Selection.Contains(Cursor2)) Cursor2 = SelectedInOrder().FirstOrDefault();
            if (Cursor2 != null) _anchor = IndexOf(Cursor2);
            InvalidateArrange();
        }
        ReleaseMouseCapture();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (_renaming != null) CommitRename();
        Focus();
        var p = e.GetPosition(this);
        int i = IndexAt(p);
        FileItem? it = i >= 0 ? _items[i] : null;
        if (it != null && !Selection.Contains(it)) SelectOnly(it);
        else if (it == null) ClearSelection();
        if (it != null) { Cursor2 = it; _anchor = i; }
        e.Handled = true;
        ContextRequested?.Invoke(it, p);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton == MouseButton.Middle && ItemAt(e.GetPosition(this)) is { } it) { e.Handled = true; ItemMiddleClicked?.Invoke(it); }
    }

    // ------------------------------------------------------------------ clavier

    private string _typed = "";
    private long _typedAt;

    /// <summary>Navigation au clavier ; renvoie true si la touche a ete utilisee.</summary>
    public bool HandleKey(Key key, ModifierKeys mods)
    {
        if (_items.Count == 0) return false;
        bool shift = (mods & ModifierKeys.Shift) != 0, ctrl = (mods & ModifierKeys.Control) != 0;
        int cur = Cursor2 != null ? IndexOf(Cursor2) : -1;
        int perPage = Math.Max(1, (int)(Scroller.ViewportHeight / (_tileH + _gapY))) * _cols;
        int next;
        switch (key)
        {
            case Key.Left when Mode == ViewMode.Grid: next = cur < 0 ? 0 : cur - 1; break;
            case Key.Right when Mode == ViewMode.Grid: next = cur < 0 ? 0 : cur + 1; break;
            case Key.Up: next = cur < 0 ? 0 : cur - _cols; break;
            case Key.Down: next = cur < 0 ? 0 : cur + _cols; break;
            case Key.Home: next = 0; break;
            case Key.End: next = _items.Count - 1; break;
            case Key.PageUp: next = cur - perPage; break;
            case Key.PageDown: next = cur + perPage; break;
            case Key.Space when ctrl && cur >= 0:
                if (!Selection.Remove(_items[cur])) Selection.Add(_items[cur]);
                RefreshTiles();
                SelectionChanged?.Invoke();
                return true;
            default: return false;
        }
        if (key is Key.Up or Key.Down && (next < 0 || next >= _items.Count))
        {
            if (key == Key.Down && cur / _cols < (_items.Count - 1) / _cols) next = _items.Count - 1; // derniere ligne incomplete
            else return true;
        }
        next = Math.Clamp(next, 0, _items.Count - 1);
        if (shift) SelectRange(_anchor >= 0 ? _anchor : next, next, add: ctrl);
        else if (!ctrl) { Selection.Clear(); Selection.Add(_items[next]); _anchor = next; }
        SetCursor(next);
        _showRing = true;
        ScrollIntoView(next);
        RefreshTiles();
        SelectionChanged?.Invoke();
        return true;
    }

    /// <summary>Saisie rapide : taper le debut d'un nom selectionne l'element.</summary>
    public bool HandleText(string text)
    {
        if (_items.Count == 0 || string.IsNullOrEmpty(text) || char.IsControl(text[0])) return false;
        long now = Environment.TickCount64;
        _typed = now - _typedAt > 900 ? text : _typed + text;
        _typedAt = now;
        int start = Cursor2 != null ? IndexOf(Cursor2) : 0;
        var cmp = CultureInfo.CurrentCulture.CompareInfo;
        bool same = _typed.Distinct().Count() == 1 && _typed.Length > 1;
        string q = same ? _typed[..1] : _typed;
        int offset = same || _typed.Length == 1 ? 1 : 0;
        for (int k = 0; k < _items.Count; k++)
        {
            int i = (start + offset + k) % _items.Count;
            if (cmp.IsPrefix(_items[i].Display, q, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace))
            {
                SelectOnly(_items[i], scroll: true);
                return true;
            }
        }
        return true;
    }

    private bool _showRing;

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        if (_showRing && !IsKeyboardFocusWithin) { _showRing = false; RefreshTiles(); }
    }

    // ------------------------------------------------------------------ renommer en place

    private FileItem? _renaming;
    public bool IsRenaming => _renaming != null;

    public void BeginRename(FileItem it)
    {
        int i = IndexOf(it);
        if (i < 0) return;
        SelectOnly(it);
        ScrollIntoView(i);
        _renaming = it;
        _rename.Text = it.Display;
        _rename.TextWrapping = Mode == ViewMode.Grid ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _rename.TextAlignment = Mode == ViewMode.Grid ? TextAlignment.Center : TextAlignment.Left;
        _rename.Visibility = Visibility.Visible;
        if (_live.TryGetValue(it, out var t)) t.HideName(true);
        InvalidateMeasure();
        Dispatcher.BeginInvoke(() =>
        {
            if (_renaming != it) return;
            _rename.Focus();
            int dot = it.IsDir || it.Display != it.Name ? -1 : it.Display.LastIndexOf('.');
            if (dot > 0) _rename.Select(0, dot); else _rename.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void CommitRename()
    {
        var it = _renaming;
        if (it == null) return;
        string text = _rename.Text.Trim();
        EndRename();
        if (text.Length > 0 && text != it.Display)
            RenameCommitted?.Invoke(it, it.Display != it.Name ? text + it.Ext : text);
    }

    public void CancelRename()
    {
        if (_renaming == null) return;
        EndRename();
    }

    private void EndRename()
    {
        var it = _renaming;
        _renaming = null;
        _rename.Visibility = Visibility.Collapsed;
        if (it != null && _live.TryGetValue(it, out var t)) t.HideName(false);
        InvalidateArrange();
        if (_rename.IsKeyboardFocusWithin) Focus();
    }

    // ------------------------------------------------------------------ tuile

    private sealed class Tile : Border
    {
        private readonly FileCanvas _c;
        public ViewMode ModeBuilt { get; }
        public FileItem? Item { get; private set; }
        private readonly Grid _iconBox = new();
        private readonly Image _img = new() { Stretch = Stretch.Uniform };
        private readonly Border _thumb = new() { ClipToBounds = true };
        private readonly TextBlock _glyph, _badge;
        private readonly TextBlock _name;
        private readonly TextBlock? _c2, _c3, _c4;
        private readonly FrameworkElement _content;
        private readonly TranslateTransform _move = new();
        private bool _hover;

        public Tile(FileCanvas c)
        {
            _c = c;
            ModeBuilt = c.Mode;
            Background = Brushes.Transparent;
            RenderTransform = _move;
            RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.HighQuality);
            _glyph = new TextBlock { Style = (Style)Application.Current.FindResource("Icon") };
            _badge = new TextBlock { Style = (Style)Application.Current.FindResource("Icon"), Visibility = Visibility.Collapsed };
            _badge.SetResourceReference(TextBlock.ForegroundProperty, "OnPrimary");
            _iconBox.Children.Add(_glyph);
            _iconBox.Children.Add(_badge);
            _iconBox.Children.Add(_img);
            _iconBox.Children.Add(_thumb);
            _name = Kit.Text("", 13, "OnSurface");
            if (ModeBuilt == ViewMode.Grid)
            {
                double s = c.IconSize;
                CornerRadius = new CornerRadius(14);
                Padding = new Thickness(4, 6, 4, 4);
                _iconBox.Width = s; _iconBox.Height = s;
                _iconBox.Margin = new Thickness(0, 2, 0, 6);
                _name.TextWrapping = TextWrapping.Wrap;
                _name.TextAlignment = TextAlignment.Center;
                _name.FontSize = 12.5;
                _name.LineHeight = 16;
                _name.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                _name.MaxHeight = 32.5;
                _name.HorizontalAlignment = HorizontalAlignment.Center;
                var st = new StackPanel();
                _iconBox.HorizontalAlignment = HorizontalAlignment.Center;
                st.Children.Add(_iconBox);
                st.Children.Add(_name);
                _content = st;
            }
            else
            {
                CornerRadius = new CornerRadius(10);
                Padding = new Thickness(RowPadL, 0, 6, 0);
                _iconBox.Width = 22; _iconBox.Height = 22;
                _iconBox.HorizontalAlignment = HorizontalAlignment.Left;
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(IconCol) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c.ShowC2 ? C2W : 0) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c.ShowC3 ? C3W : 0) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c.ShowC4 ? C4W : 0) });
                _name.VerticalAlignment = VerticalAlignment.Center;
                _name.Margin = new Thickness(0, 0, 12, 0);
                Grid.SetColumn(_name, 1);
                g.Children.Add(_iconBox);
                g.Children.Add(_name);
                TextBlock Col(int col, bool right)
                {
                    var t = Kit.Text("", 12.5, "OnSurfaceVariant");
                    t.VerticalAlignment = VerticalAlignment.Center;
                    t.Margin = new Thickness(0, 0, 12, 0);
                    if (right) t.TextAlignment = TextAlignment.Right;
                    Grid.SetColumn(t, col);
                    g.Children.Add(t);
                    return t;
                }
                _c2 = Col(2, false); _c3 = Col(3, false); _c4 = Col(4, true);
                _content = g;
            }
            Child = _content;
            MouseEnter += (_, _) => { _hover = true; Render(); };
            MouseLeave += (_, _) => { _hover = false; Render(); };
        }

        public void Bind(FileItem it)
        {
            Item = it;
            _name.Text = it.Display;
            _name.Visibility = Visibility.Visible;
            ToolTip = null;
            if (ModeBuilt == ViewMode.List)
            {
                var fr = CultureInfo.GetCultureInfo("fr-FR");
                _c2!.Text = it.Modified == DateTime.MinValue ? "" : it.Modified.ToString("d MMM yyyy HH:mm", fr);
                _c3!.Text = _c.Columns == ColumnSet.Folder ? it.TypeName : it.Location ?? "";
                _c4!.Text = it.IsDir ? "" : it.Size >= 0 ? FileOps.HumanSize(it.Size) : "";
            }
            else if (_c.Columns != ColumnSet.Folder && it.Location != null) ToolTip = it.Display + "\n" + it.Location;
            else if (it.Display.Length > 22) ToolTip = it.Display;
            int px = _c.RequestPx;
            if (it.Image == null && FileIcons.WantsImage(it, _c.Thumbs, _c.SystemIcons))
            {
                if (FileIcons.TryCached(it, px, _c.Thumbs, _c.SystemIcons, out var img, out bool th))
                {
                    it.Image = img; it.ImageIsThumb = th; it.ImageSize = px;
                }
                else
                {
                    it.Requested = 1;
                    FileIcons.Request(it, px, _c.Thumbs, _c.SystemIcons, _c.OnImageLoaded);
                }
            }
            _move.BeginAnimation(TranslateTransform.YProperty, null);
            _move.Y = 0;
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
            RenderIcon(fade: false);
            Render();
        }

        public void Unbind()
        {
            if (Item != null) Item.Requested = 0;
            Item = null;
            _hover = false;
        }

        public void HideName(bool hide) => _name.Visibility = hide ? Visibility.Hidden : Visibility.Visible;

        public void Appear(int delayMs)
        {
            if (Motion.Scale <= 0) return;
            Opacity = 0;
            var begin = TimeSpan.FromMilliseconds(delayMs * Motion.Scale);
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Kit.Ms(200)) { BeginTime = begin });
            _move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, Kit.Ms(320)) { BeginTime = begin, EasingFunction = Motion.EmphasizedDecel });
        }

        public void RenderIcon(bool fade)
        {
            var it = Item;
            if (it == null) return;
            double s = ModeBuilt == ViewMode.Grid ? _c.IconSize : 22;
            _img.Visibility = _thumb.Visibility = _glyph.Visibility = _badge.Visibility = Visibility.Collapsed;
            if (it.Image != null && it.ImageIsThumb && ModeBuilt == ViewMode.Grid && it.Image is System.Windows.Media.Imaging.BitmapSource bs)
            {
                double ar = bs.PixelWidth / (double)Math.Max(1, bs.PixelHeight);
                double w = ar >= 1 ? s : s * ar, h = ar >= 1 ? s / ar : s;
                _thumb.Width = Math.Max(8, w); _thumb.Height = Math.Max(8, h);
                _thumb.CornerRadius = new CornerRadius(Math.Max(4, s * 0.09));
                _thumb.Background = new ImageBrush(bs) { Stretch = Stretch.UniformToFill };
                _thumb.VerticalAlignment = VerticalAlignment.Bottom;
                _thumb.Visibility = Visibility.Visible;
                if (fade) _thumb.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Kit.Ms(180)));
            }
            else if (it.Image != null)
            {
                _img.Source = it.Image;
                _img.Width = _img.Height = s;
                _img.Visibility = Visibility.Visible;
                if (fade) _img.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Kit.Ms(160)));
            }
            else
            {
                var (glyph, brush) = FileKinds.Style(it.Kind);
                _glyph.Text = glyph;
                _glyph.FontSize = it.IsDir ? s * 1.04 : s * 0.88;
                _glyph.SetResourceReference(TextBlock.ForegroundProperty, brush);
                _glyph.Visibility = Visibility.Visible;
                if (it.IsDir && it.Badge != null && s >= 32)
                {
                    _badge.Text = it.Badge;
                    _badge.FontSize = s * 0.34;
                    _badge.Margin = new Thickness(0, s * 0.1, 0, 0);
                    _badge.Visibility = Visibility.Visible;
                }
                _glyph.Opacity = it.Hidden ? 0.55 : 1;
            }
        }

        public void Render()
        {
            var it = Item;
            if (it == null) return;
            bool sel = _c.Selection.Contains(it);
            bool drop = ReferenceEquals(_c._dropTarget, it);
            if (sel || drop) SetResourceReference(BackgroundProperty, "PrimaryContainer");
            else if (_hover) SetResourceReference(BackgroundProperty, "SurfaceHigh");
            else Background = Brushes.Transparent;
            bool ring = drop || (_c._showRing && ReferenceEquals(_c.Cursor2, it) && _c.IsKeyboardFocusWithin);
            BorderThickness = new Thickness(ring ? 1.5 : 0);
            if (ring) SetResourceReference(BorderBrushProperty, "Primary");
            _name.SetResourceReference(TextBlock.ForegroundProperty, sel ? "OnPrimaryContainer" : "OnSurface");
            string sub = sel ? "OnPrimaryContainer" : "OnSurfaceVariant";
            _c2?.SetResourceReference(TextBlock.ForegroundProperty, sub);
            _c3?.SetResourceReference(TextBlock.ForegroundProperty, sub);
            _c4?.SetResourceReference(TextBlock.ForegroundProperty, sub);
            _content.Opacity = _c.CutPaths.Contains(it.Path) ? 0.45 : it.Hidden ? 0.7 : 1;
        }
    }
}

/// <summary>
/// ScrollViewer avec defilement doux (molette animee) et barre fine qui n'apparait qu'au defilement ou au survol.
/// </summary>
internal sealed class SlimScroll : Grid
{
    public ScrollViewer Viewer { get; }
    private readonly Border _thumb = new() { Width = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Opacity = 0, Cursor = System.Windows.Input.Cursors.Arrow };
    private readonly Border _track = new() { Width = 14, HorizontalAlignment = HorizontalAlignment.Right, Background = Brushes.Transparent };
    private readonly System.Windows.Threading.DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(1100) };
    private double _target = -1;
    private bool _animating, _dragging, _shown;
    private double _dragStartY, _dragStartOffset;

    public SlimScroll(ScrollViewer viewer)
    {
        Viewer = viewer;
        viewer.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        Children.Add(viewer);
        _thumb.SetResourceReference(Border.BackgroundProperty, "Outline");
        _thumb.Margin = new Thickness(0, 0, 3, 0);
        _track.Child = _thumb;
        Children.Add(_track);
        viewer.ScrollChanged += (_, e) =>
        {
            if (!_animating && !_dragging) _target = -1;
            Update();
            if (e.VerticalChange != 0 || e.ExtentHeightChange != 0) Flash();
        };
        SizeChanged += (_, _) => Update();
        viewer.PreviewMouseWheel += OnWheel;
        _hide.Tick += (_, _) => { if (!_dragging && !_track.IsMouseOver) Fade(false); _hide.Stop(); };
        _track.MouseEnter += (_, _) => Fade(true);
        _track.MouseLeave += (_, _) => _hide.Start();
        _thumb.MouseLeftButtonDown += (_, e) =>
        {
            _dragging = true; _dragStartY = e.GetPosition(this).Y; _dragStartOffset = viewer.VerticalOffset;
            _thumb.CaptureMouse(); e.Handled = true;
        };
        _thumb.MouseMove += (_, e) =>
        {
            if (!_dragging) return;
            double track = ActualHeight - _thumb.Height;
            if (track <= 0) return;
            double dy = e.GetPosition(this).Y - _dragStartY;
            viewer.ScrollToVerticalOffset(_dragStartOffset + dy * viewer.ScrollableHeight / track);
        };
        _thumb.MouseLeftButtonUp += (_, _) => { _dragging = false; _thumb.ReleaseMouseCapture(); _hide.Start(); };
        _track.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource == _thumb) return;
            double y = e.GetPosition(this).Y;
            double page = viewer.ViewportHeight * 0.9;
            ScrollTo(viewer.VerticalOffset + (y < _thumb.Margin.Top ? -page : page));
            e.Handled = true;
        };
        Unloaded += (_, _) => StopAnim();
    }

    public void ScrollTo(double offset)
    {
        _target = Math.Clamp(offset, 0, Viewer.ScrollableHeight);
        if (Motion.Scale <= 0) { Viewer.ScrollToVerticalOffset(_target); return; }
        if (!_animating) { _animating = true; CompositionTarget.Rendering += Step; }
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) return;
        e.Handled = true;
        double from = _target >= 0 ? _target : Viewer.VerticalOffset;
        ScrollTo(from - e.Delta * 0.85);
    }

    private void Step(object? sender, EventArgs e)
    {
        double cur = Viewer.VerticalOffset, d = _target - cur;
        if (_target < 0 || Math.Abs(d) < 0.5) { if (_target >= 0) Viewer.ScrollToVerticalOffset(_target); StopAnim(); return; }
        Viewer.ScrollToVerticalOffset(cur + d * 0.22);
    }

    private void StopAnim()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= Step;
        _target = -1;
    }

    private void Update()
    {
        double vh = Viewer.ViewportHeight, ext = Viewer.ExtentHeight;
        if (ext <= vh + 1 || vh <= 0) { _thumb.Visibility = Visibility.Collapsed; return; }
        _thumb.Visibility = Visibility.Visible;
        double h = Math.Max(36, ActualHeight * vh / ext);
        _thumb.Height = h;
        double top = (ActualHeight - h) * (Viewer.VerticalOffset / Math.Max(1, Viewer.ScrollableHeight));
        _thumb.Margin = new Thickness(0, Math.Max(0, top), 3, 0);
    }

    private void Flash() { Fade(true); _hide.Stop(); _hide.Start(); }

    private void Fade(bool show)
    {
        if (show == _shown) return;
        _shown = show;
        _thumb.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 0.75 : 0, Kit.Ms(show ? 120 : 300)));
    }
}
