using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui;

/// <summary>Fond proposé : image du dossier de fonds ou fond Wallpaper Engine.</summary>
public sealed record WallChoice(string Title, string? Preview, string Target, bool Engine, string Kind)
{
    /// <summary>Clé de comparaison avec le fond actuel : chemin de l'image, ou dossier du projet Wallpaper Engine.</summary>
    public string Key => Engine ? Path.GetDirectoryName(Target) ?? Target : Target;

    public string KindLabel => !Engine ? "Image" : Kind switch { "video" => "Vidéo", "web" => "Web", "application" => "Application", _ => "Scène" };

    /// <summary>Commande du shell qui applique ce fond.</summary>
    public string Command => (Engine ? "wallpaper.engine " : "wallpaper.set ") + Target;

    public static WallChoice FromImage(string path) => new(Path.GetFileNameWithoutExtension(path), path, path, false, "image");

    public static WallChoice FromEngine(WeWallpaper w) => new(w.Title, w.Preview.Length > 0 ? w.Preview : null, w.Project, true, w.Kind);

    /// <summary>Images du dossier puis fonds Wallpaper Engine installés, chacun par ordre alphabétique.</summary>
    public static List<WallChoice> All(string imagesDir)
    {
        var list = Wallpaper.List(imagesDir).Select(FromImage).OrderBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (WallpaperEngine.Installed) list.AddRange(WallpaperEngine.Projects().Select(FromEngine));
        return list;
    }

    /// <summary>Clé du fond affiché en ce moment (Wallpaper Engine s'il tourne, sinon le fond Windows).</summary>
    public static string? CurrentKey()
    {
        try { return WallpaperEngine.Running ? WallpaperEngine.CurrentProjectDir() ?? Wallpaper.CurrentPath() : Wallpaper.CurrentPath(); }
        catch { return null; }
    }
}

/// <summary>
/// Vignettes des fonds, décodées en arrière-plan à taille réduite (première image pour les GIF), gardées en mémoire.
/// Load s'appelle depuis le fil d'interface ; le rappel y revient aussi.
/// </summary>
public static class WallThumbs
{
    public const int DecodeWidth = 480;
    private const int MaxCached = 160;
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> Order = new();
    private static readonly Dictionary<string, List<Action<ImageSource?>>> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Gate = new(3);

    public static bool TryGet(string path, out ImageSource? img) => Cache.TryGetValue(path, out img);

    public static void Load(string path, Action<ImageSource?> done)
    {
        if (Cache.TryGetValue(path, out var hit)) { done(hit); return; }
        if (Pending.TryGetValue(path, out var waiting)) { waiting.Add(done); return; }
        Pending[path] = [done];
        var ui = Dispatcher.CurrentDispatcher;
        _ = Task.Run(async () =>
        {
            ImageSource? img;
            await Gate.WaitAsync().ConfigureAwait(false);
            try { img = Decode(path); }
            finally { Gate.Release(); }
            _ = ui.BeginInvoke(() =>
            {
                // repli : miniature de l'Explorateur (formats sans décodeur WIC, ex. certains WebP)
                img ??= ShellIcons.Thumbnail(path, 256);
                Put(path, img);
                if (Pending.Remove(path, out var cbs))
                    foreach (var cb in cbs)
                        try { cb(img); } catch (Exception ex) { Log.Error("Vignette de fond", ex); }
            }, DispatcherPriority.Background);
        });
    }

    private static void Put(string path, ImageSource? img)
    {
        if (Cache.ContainsKey(path)) { Cache[path] = img; return; }
        Cache[path] = img;
        Order.Enqueue(path);
        while (Order.Count > MaxCached) Cache.Remove(Order.Dequeue());
    }

    private static ImageSource? Decode(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad; // lit tout de suite : le fichier peut être refermé
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bi.DecodePixelWidth = DecodeWidth;
            bi.StreamSource = fs;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }
}

/// <summary>
/// Carrousel de fonds comme dans Caelestia (&gt;wallpaper) : le fond sélectionné au centre, en grand,
/// les voisins plus petits et estompés ; défilement animé (flèches, molette, clic).
/// Seules les vignettes proches de l'écran existent : la liste peut contenir des centaines de fonds.
/// </summary>
public sealed class WallpaperCarousel : Grid
{
    public const double TileW = 336, TileH = 210, LabelH = 32, SideScale = 0.66, Gap = 18, Pad = 14;
    public static double PreferredHeight => TileH + LabelH + 2 * Pad;

    private const string MovieGlyph = "\ue02c";

    private sealed class Tile
    {
        public required Grid Root;
        public required ScaleTransform Scale;
        public required Border Ring;
        public required TextBlock Label;
    }

    private readonly Canvas _canvas = new() { ClipToBounds = true };
    private readonly StackPanel _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
    private readonly TextBlock _emptyTitle = Kit.Text("", 15, "OnSurface", FontWeights.Medium);
    private readonly TextBlock _emptyDetail = Kit.Text("", 12, "OnSurfaceVariant");
    private readonly Dictionary<int, Tile> _tiles = new();
    private IReadOnlyList<WallChoice> _items = [];
    private string? _current;
    private int _sel;
    private int _wheel;

    /// <summary>Clic sur le fond déjà sélectionné.</summary>
    public event Action<WallChoice>? Activated;
    public event Action? SelectionChanged;

    public static readonly DependencyProperty OffsetProperty = DependencyProperty.Register(nameof(Offset), typeof(double), typeof(WallpaperCarousel),
        new PropertyMetadata(0.0, (d, _) => ((WallpaperCarousel)d).LayoutTiles()));

    /// <summary>Position (fractionnaire) du centre du carrousel, animée vers l'index sélectionné.</summary>
    public double Offset { get => (double)GetValue(OffsetProperty); set => SetValue(OffsetProperty, value); }

    public int SelectedIndex => _sel;
    public int Count => _items.Count;
    public WallChoice? Selected => _items.Count > 0 ? _items[_sel] : null;

    public WallpaperCarousel()
    {
        Height = PreferredHeight;
        Background = Brushes.Transparent; // reçoit la molette partout
        // bords estompés, comme les voisins qui disparaissent dans Caelestia
        var mask = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        mask.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
        mask.GradientStops.Add(new GradientStop(Colors.Black, 0.08));
        mask.GradientStops.Add(new GradientStop(Colors.Black, 0.92));
        mask.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        mask.Freeze();
        _canvas.OpacityMask = mask;
        _canvas.SizeChanged += (_, _) => LayoutTiles();
        Children.Add(_canvas);

        var icon = Kit.Icon(Icons.Wallpaper, 40, "Outline");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyTitle.Margin = new Thickness(0, 8, 0, 4);
        _emptyDetail.TextWrapping = TextWrapping.Wrap;
        _emptyDetail.TextAlignment = TextAlignment.Center;
        _empty.Children.Add(icon);
        _empty.Children.Add(_emptyTitle);
        _empty.Children.Add(_emptyDetail);
        _empty.Visibility = Visibility.Collapsed;
        Children.Add(_empty);
    }

    /// <summary>Remplace la liste. select = index à mettre au centre ; current = clé du fond actuel (badge « Actuel »).</summary>
    public void SetItems(IReadOnlyList<WallChoice> items, int select, string? current, string emptyTitle, string emptyDetail, bool animate)
    {
        ClearTiles();
        _items = items;
        _current = current;
        _sel = items.Count == 0 ? 0 : Math.Clamp(select, 0, items.Count - 1);
        BeginAnimation(OffsetProperty, null);
        Offset = _sel;
        _emptyTitle.Text = emptyTitle;
        _emptyDetail.Text = emptyDetail;
        _empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LayoutTiles();
        if (animate && Motion.Scale > 0)
        {
            // les vignettes arrivent en glissant depuis la droite
            var shift = new TranslateTransform(36, 0);
            _canvas.RenderTransform = shift;
            shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(36, 0, Motion.Ms(450)) { EasingFunction = Motion.EmphasizedDecel });
            _canvas.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Motion.Ms(300)) { EasingFunction = Motion.Standard });
        }
        SelectionChanged?.Invoke();
    }

    public void Clear()
    {
        ClearTiles();
        _items = [];
        _sel = 0;
    }

    /// <summary>Marque un fond comme actuel (après l'avoir appliqué).</summary>
    public void MarkCurrent(string key)
    {
        _current = key;
        ClearTiles();
        LayoutTiles();
    }

    public void Step(int delta) => Select(_sel + delta);

    public void Select(int index)
    {
        if (_items.Count == 0) return;
        index = Math.Clamp(index, 0, _items.Count - 1);
        if (index == _sel) return;
        _sel = index;
        BeginAnimation(OffsetProperty, new DoubleAnimation(_sel, Motion.Ms(420)) { EasingFunction = Motion.EmphasizedDecel });
        if (Motion.Scale <= 0) { BeginAnimation(OffsetProperty, null); Offset = _sel; }
        foreach (var (i, t) in _tiles) Highlight(t, i == _sel);
        SelectionChanged?.Invoke();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        _wheel += e.Delta;
        int steps = 0;
        while (_wheel >= 120) { steps--; _wheel -= 120; }
        while (_wheel <= -120) { steps++; _wheel += 120; }
        if (steps != 0) Step(steps);
        e.Handled = true;
    }

    private void ClearTiles()
    {
        _canvas.Children.Clear();
        _tiles.Clear();
    }

    private void LayoutTiles()
    {
        double w = _canvas.ActualWidth, h = _canvas.ActualHeight;
        if (w <= 0 || h <= 0 || _items.Count == 0) { if (_items.Count == 0) ClearTiles(); return; }
        double off = Offset;
        double near = TileW / 2 + Gap + TileW * SideScale / 2;   // centre -> voisin
        double far = TileW * SideScale + Gap;                    // voisin -> voisin
        int reach = (int)Math.Ceiling(Math.Max(0, w / 2 - near) / far) + 2;
        int lo = Math.Max(0, (int)Math.Floor(off) - reach), hi = Math.Min(_items.Count - 1, (int)Math.Ceiling(off) + reach);

        foreach (var k in _tiles.Keys.Where(k => k < lo || k > hi).ToList())
        {
            _canvas.Children.Remove(_tiles[k].Root);
            _tiles.Remove(k);
        }

        double top = (h - (TileH + LabelH)) / 2;
        for (int i = lo; i <= hi; i++)
        {
            if (!_tiles.TryGetValue(i, out var t))
            {
                t = CreateTile(i);
                _tiles[i] = t;
                _canvas.Children.Add(t.Root);
            }
            double d = i - off, a = Math.Abs(d);
            double x = (a <= 1 ? a * near : near + (a - 1) * far) * Math.Sign(d);
            double s = 1 - (1 - SideScale) * Math.Min(a, 1);
            t.Scale.ScaleX = t.Scale.ScaleY = s;
            t.Root.Opacity = a <= 1 ? 1 - 0.42 * a : Math.Max(0.12, 0.58 - 0.16 * (a - 1));
            Canvas.SetLeft(t.Root, w / 2 + x - TileW / 2);
            Canvas.SetTop(t.Root, top);
            Panel.SetZIndex(t.Root, 1000 - (int)Math.Round(a * 10));
        }
    }

    private static void Highlight(Tile t, bool on)
    {
        t.Ring.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        t.Label.SetResourceReference(TextBlock.ForegroundProperty, on ? "OnSurface" : "OnSurfaceVariant");
        t.Label.FontWeight = on ? FontWeights.Medium : FontWeights.Normal;
    }

    private static Border Badge(string? glyph, string text, string bg, string fg)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != null)
        {
            var ic = Kit.Icon(glyph, 13, fg);
            ic.Margin = new Thickness(0, 0, 4, 0);
            ic.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(ic);
        }
        var tx = Kit.Text(text, 11, fg, FontWeights.Bold);
        tx.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(tx);
        var b = new Pill { Child = row, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0) };
        b.SetResourceReference(Border.BackgroundProperty, bg);
        return b;
    }

    private static string KindGlyph(WallChoice it) => !it.Engine ? Icons.Image : it.Kind switch
    {
        "video" => MovieGlyph,
        "web" => Icons.Web,
        "application" => Icons.Apps,
        _ => Icons.Layers,
    };

    private Tile CreateTile(int index)
    {
        var it = _items[index];
        var frame = new Grid
        {
            Width = TileW, Height = TileH,
            Clip = new RectangleGeometry(new Rect(0, 0, TileW, TileH), 20, 20),
        };
        var bg = new Border();
        bg.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        frame.Children.Add(bg);

        var placeholder = Kit.Icon(KindGlyph(it), 44, "Outline");
        placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        frame.Children.Add(placeholder);

        var img = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        frame.Children.Add(img);

        var badges = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
        if (it.Engine)
        {
            badges.Children.Add(Badge(null, "WE", "Primary", "OnPrimary"));
            badges.Children.Add(Badge(KindGlyph(it), it.KindLabel, "SurfaceContainer", "OnSurface"));
        }
        frame.Children.Add(badges);

        if (_current != null && string.Equals(_current, it.Key, StringComparison.OrdinalIgnoreCase))
        {
            var cur = Badge(Icons.Check, "Actuel", "PrimaryContainer", "OnPrimaryContainer");
            cur.Margin = new Thickness(10);
            cur.HorizontalAlignment = HorizontalAlignment.Right;
            cur.VerticalAlignment = VerticalAlignment.Top;
            frame.Children.Add(cur);
        }

        var ring = new Border { CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(3), IsHitTestVisible = false };
        ring.SetResourceReference(Border.BorderBrushProperty, "Primary");
        frame.Children.Add(ring);

        var label = Kit.Text(it.Title, 13.5, "OnSurfaceVariant");
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.MaxWidth = TileW - 16;
        label.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(label, 1);

        var root = new Grid { Width = TileW, Height = TileH + LabelH, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = it.Title };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TileH) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(LabelH) });
        root.Children.Add(frame);
        root.Children.Add(label);
        var scale = new ScaleTransform(1, 1, TileW / 2, TileH / 2);
        root.RenderTransform = scale;
        root.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (index == _sel) Activated?.Invoke(it);
            else Select(index);
        };

        var tile = new Tile { Root = root, Scale = scale, Ring = ring, Label = label };
        Highlight(tile, index == _sel);

        if (it.Preview is { } path)
        {
            if (WallThumbs.TryGet(path, out var cached))
            {
                img.Source = cached;
                if (cached != null) placeholder.Visibility = Visibility.Collapsed;
            }
            else
            {
                img.Opacity = 0;
                WallThumbs.Load(path, src =>
                {
                    if (src == null) return;
                    img.Source = src;
                    placeholder.Visibility = Visibility.Collapsed;
                    img.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Motion.Ms(280)) { EasingFunction = Motion.Standard });
                    if (Motion.Scale <= 0) { img.BeginAnimation(OpacityProperty, null); img.Opacity = 1; }
                });
            }
        }
        return tile;
    }
}
