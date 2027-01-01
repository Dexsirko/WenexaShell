using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui;

/// <summary>
/// Parametres de WenexaShell : tout se regle ici, sans toucher au fichier shell.json.
/// Chaque changement est ecrit dans shell.json et applique tout de suite.
/// </summary>
public sealed class SettingsWindow : Window
{
    private readonly ShellHost _host;
    private readonly StackPanel _nav = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly StackPanel _page = new() { Margin = new Thickness(6, 0, 18, 24) };
    private readonly TextBlock _pageTitle = Kit.Text("", 26, "OnSurface", FontWeights.Medium);
    private readonly ScrollViewer _scroll;
    private string _current = "appearance";

    private static readonly (string Key, string Glyph, string Label)[] Pages =
    [
        ("appearance", Icons.Palette, "Apparence"),
        ("bar", Icons.Sidebar, "Barre et cadre"),
        ("windows", Icons.Quilt, "Fenêtres"),
        ("keys", Icons.Keyboard, "Raccourcis"),
        ("favorites", Icons.Star, "Favoris"),
        ("integrations", Icons.Extension, "Intégrations"),
        ("system", Icons.Settings, "Système"),
        ("about", Icons.Info, "À propos"),
    ];

    public SettingsWindow(ShellHost host)
    {
        _host = host;
        Title = "Paramètres de WenexaShell";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        Width = 1000; Height = 700; MinWidth = 760; MinHeight = 480;
        ShowInTaskbar = false; // sinon la barre des taches masquee reapparait
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 14;
        UseLayoutRounding = true;
        SetResourceReference(ForegroundProperty, "OnSurface");
        using (var s = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/wenexa.ico")).Stream)
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(s, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not TextBox && _recording == null) Close(); };
        Closed += (_, _) => StopRecording();

        // colonne de gauche
        var logo = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 4, 0, 6) };
        logo.Children.Add(Kit.Icon(Icons.Sparkle, 26, "Primary"));
        var lt = Kit.Text("WenexaShell", 18, "OnSurface", FontWeights.Medium);
        lt.Margin = new Thickness(10, 0, 0, 0);
        lt.VerticalAlignment = VerticalAlignment.Center;
        logo.Children.Add(lt);
        var side = new DockPanel { Width = 230, Margin = new Thickness(14, 18, 10, 14) };
        DockPanel.SetDock(logo, Dock.Top);
        side.Children.Add(logo);
        side.Children.Add(_nav);

        // en-tete de la page (sert aussi a deplacer la fenetre)
        var close = Kit.Ghost(Kit.Icon(Icons.Close, 20), Close, "Fermer (Échap)", 8);
        var head = new DockPanel { Margin = new Thickness(6, 18, 14, 12), Background = Brushes.Transparent };
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(_pageTitle);
        head.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 1 && e.OriginalSource is not TextBlock { Parent: Button }) DragMove(); };
        // seulement le logo et le fond de la colonne : un clic sur un onglet doit rester un clic
        logo.Background = Brushes.Transparent;
        logo.MouseLeftButtonDown += (_, _) => DragMove();

        _scroll = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var right = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        right.Children.Add(head);
        right.Children.Add(_scroll);

        var sideBg = new Border { Child = side, CornerRadius = new CornerRadius(22, 0, 0, 22) };
        sideBg.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
        sideBg.MouseLeftButtonDown += (_, e) => { if (ReferenceEquals(e.OriginalSource, sideBg) || ReferenceEquals(e.OriginalSource, side)) DragMove(); };
        _page.RenderTransform = _pageMove;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        grid.Children.Add(sideBg);
        grid.Children.Add(right);

        var root = new Border { Child = grid, CornerRadius = new CornerRadius(22) };
        root.Background = new SolidColorBrush(Theme.Current.Surface);
        Theme.Changed += OnTheme;
        Closed += (_, _) => Theme.Changed -= OnTheme;
        Content = root;
        Show("appearance");
    }

    private void OnTheme(Palette p)
    {
        if (Content is Border b) b.Background = new SolidColorBrush(p.Surface);
    }

    // ------------------------------------------------------------------ navigation

    private void BuildNav()
    {
        _nav.Children.Clear();
        foreach (var (key, glyph, label) in Pages)
        {
            bool on = key == _current;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = Kit.Icon(glyph, 20, on ? "OnPrimaryContainer" : "OnSurfaceVariant");
            ic.Margin = new Thickness(0, 0, 12, 0);
            row.Children.Add(ic);
            row.Children.Add(Kit.Text(label, 14, on ? "OnPrimaryContainer" : "OnSurface", on ? FontWeights.Medium : FontWeights.Normal));
            var item = new Pill { Child = row, Padding = new Thickness(16, 10, 16, 10), Margin = new Thickness(0, 2, 0, 2), Cursor = Cursors.Hand };
            if (on) item.SetResourceReference(Border.BackgroundProperty, "PrimaryContainer");
            else
            {
                item.Background = Brushes.Transparent;
                item.MouseEnter += (_, _) => item.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
                item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
            }
            string k = key;
            item.MouseLeftButtonDown += (_, e) => { e.Handled = true; if (k != _current) Show(k); };
            _nav.Children.Add(item);
        }
    }

    private readonly TranslateTransform _pageMove = new();

    public void Show(string page) => Show(page, keepScroll: false);

    private void Show(string page, bool keepScroll)
    {
        StopRecording();
        double offset = _scroll.VerticalOffset;
        _current = Pages.Any(p => p.Key == page) ? page : "appearance";
        BuildNav();
        _pageTitle.Text = Pages.First(p => p.Key == _current).Label;
        _page.Children.Clear();
        try
        {
            switch (_current)
            {
                case "appearance": Appearance(); break;
                case "bar": Bar(); break;
                case "windows": Windows(); break;
                case "keys": Keys(); break;
                case "favorites": Favorites(); break;
                case "integrations": Integrations(); break;
                case "system": SystemPage(); break;
                case "about": About(); break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Page de parametres " + _current, ex);
            Note("Cette page n'a pas pu s'afficher : " + ex.Message);
        }
        if (keepScroll) { _scroll.UpdateLayout(); _scroll.ScrollToVerticalOffset(offset); return; }
        _scroll.ScrollToTop();
        // petite entree en fondu : le changement de page se voit sans attendre
        _page.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, Kit.Ms(160)));
        _pageMove.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(14, 0, Kit.Ms(220)) { EasingFunction = Kit.EaseOut });
    }

    /// <summary>Rafraichit la page courante (configuration changee ailleurs) sans revenir en haut.</summary>
    public void Refresh() => Show(_current, keepScroll: true);

    // ------------------------------------------------------------------ briques

    private static readonly HashSet<string> Redraw = ["appearance.scheme", "appearance.variant", "appearance.mode", "keybindPreset", "launcher.favorites"];

    private void Set(string path, JsonNode? value)
    {
        ShellHost.SetConfig((path, value));
        // la page montre la selection (carte de theme, puce...) : on la redessine une fois la config appliquee
        if (Redraw.Contains(path)) Dispatcher.BeginInvoke(Refresh, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private void Section(string title)
    {
        var t = Kit.Text(title, 13, "Primary", FontWeights.SemiBold);
        t.Margin = new Thickness(6, _page.Children.Count == 0 ? 0 : 22, 0, 8);
        _page.Children.Add(t);
    }

    private void Row(string title, string? desc, UIElement control)
    {
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        var t = Kit.Text(title, 14, "OnSurface", FontWeights.Medium);
        t.TextWrapping = TextWrapping.Wrap;
        texts.Children.Add(t);
        if (!string.IsNullOrEmpty(desc))
        {
            var d = Kit.Text(desc, 12, "OnSurfaceVariant");
            d.TextWrapping = TextWrapping.Wrap;
            d.TextTrimming = TextTrimming.None;
            d.Margin = new Thickness(0, 2, 0, 0);
            texts.Children.Add(d);
        }
        var dock = new DockPanel();
        if (control is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(control, Dock.Right);
        dock.Children.Add(control);
        dock.Children.Add(texts);
        var card = new Border { Child = dock, Padding = new Thickness(18, 12, 14, 12), Margin = new Thickness(0, 2, 0, 2), CornerRadius = new CornerRadius(16) };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
        _page.Children.Add(card);
    }

    private void Note(string text)
    {
        var t = Kit.Text(text, 12, "OnSurfaceVariant");
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        t.Margin = new Thickness(8, 6, 8, 4);
        _page.Children.Add(t);
    }

    private void ButtonsRow(params Button[] buttons)
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var b in buttons) { b.Margin = new Thickness(0, 0, 8, 8); wrap.Children.Add(b); }
        _page.Children.Add(wrap);
    }

    private Toggle Switch(bool value, string path, Action<bool>? after = null)
    {
        var t = new Toggle(value);
        t.Changed += v => { Set(path, v); after?.Invoke(v); };
        return t;
    }

    private Segmented Choice(string value, string path, params (string, string)[] options)
    {
        var s = new Segmented(options, value);
        s.Changed += v => Set(path, v);
        return s;
    }

    /// <summary>Curseur avec sa valeur : la configuration s'ecrit quand on arrete de bouger.</summary>
    private FrameworkElement Number(double value, double min, double max, double step, string path, string format = "0", double factor = 1)
    {
        double v0 = Math.Clamp(value * factor, min, max);
        var track = new Track(10) { Width = 220, VerticalAlignment = VerticalAlignment.Center };
        track.Value = (v0 - min) / (max - min);
        var label = Kit.Text(v0.ToString(format), 13, "OnSurfaceVariant", FontWeights.Medium);
        label.Width = 60; label.TextAlignment = TextAlignment.Right; label.VerticalAlignment = VerticalAlignment.Center;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        double pending = v0;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Set(path, factor == 1 ? JsonValue.Create(pending) : JsonValue.Create(Math.Round(pending / factor, 3)));
        };
        track.ValueChanged += f =>
        {
            double v = Math.Round((min + f * (max - min)) / step) * step;
            v = Math.Clamp(Math.Round(v, 3), min, max);
            label.Text = v.ToString(format);
            if (v == pending) return;
            pending = v;
            timer.Stop(); timer.Start();
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(track); row.Children.Add(label);
        return row;
    }

    // ------------------------------------------------------------------ pages

    private void Appearance()
    {
        var c = App.Config;
        Section("Préréglages");
        var presets = new WrapPanel();
        void Preset(string glyph, string name, string desc, params (string, JsonNode?)[] values)
        {
            var st = new StackPanel { Width = 170 };
            st.Children.Add(Kit.Icon(glyph, 26, "Primary"));
            var n = Kit.Text(name, 14, "OnSurface", FontWeights.Medium); n.Margin = new Thickness(0, 8, 0, 2); n.HorizontalAlignment = HorizontalAlignment.Center;
            var d = Kit.Text(desc, 11, "OnSurfaceVariant"); d.TextWrapping = TextWrapping.Wrap; d.TextAlignment = TextAlignment.Center; d.TextTrimming = TextTrimming.None;
            st.Children.Add(n); st.Children.Add(d);
            var card = new Border { Child = st, Padding = new Thickness(14), Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(18), Cursor = Cursors.Hand };
            card.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
            card.MouseEnter += (_, _) => card.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
            card.MouseLeave += (_, _) => card.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
            card.MouseLeftButtonUp += (_, _) => { ShellHost.SetConfig(values); _host.Notify("Préréglage appliqué", name); };
            presets.Children.Add(card);
        }
        Preset(Icons.Sidebar, "Caelestia", "Barre à gauche, cadre arrondi, comme sur Linux",
            ("bar.enabled", true), ("bar.position", "left"), ("bar.size", 44), ("border.enabled", true), ("border.thickness", 8), ("appearance.rounding", 20));
        Preset(Icons.Dashboard, "Île en haut", "Barre en haut, cadre fin",
            ("bar.enabled", true), ("bar.position", "top"), ("bar.size", 40), ("border.enabled", true), ("border.thickness", 6), ("appearance.rounding", 18));
        Preset(Icons.BorderOuter, "Minimal", "Cadre seul, sans barre (touche Windows pour tout)",
            ("bar.enabled", false), ("border.enabled", true), ("border.thickness", 8));
        Preset(Icons.Bolt, "Performance", "Sans animations ni transparence, espaces réduits",
            ("windowManager.animations", false), ("windowManager.opacity.enabled", false), ("windowManager.gapsIn", 4), ("windowManager.gapsOut", 6), ("appearance.animationScale", 0.0));
        _page.Children.Add(presets);

        Section("Thème");
        _page.Children.Add(ThemeGrid(c));
        if (c.Appearance.Scheme == "dynamic")
        {
            var variants = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
            foreach (var (key, label) in Theme.Variants)
                variants.Children.Add(Chip(label, key == c.Appearance.Variant, () => Set("appearance.variant", key)));
            Row("Variante des couleurs", "Façon de transformer la couleur du fond d'écran en palette", variants);
        }
        Row("Mode", null, Choice(c.Appearance.Mode, "appearance.mode", ("dark", "Sombre"), ("light", "Clair")));

        Section("Formes et effets");
        Row("Arrondi des panneaux", null, Number(c.Appearance.Rounding, 0, 36, 1, "appearance.rounding", "0' px'"));
        Row("Opacité de la barre et des panneaux", null, Number(c.Appearance.Transparency, 50, 100, 1, "appearance.transparency", "0' %'", 100));
        Row("Vitesse des animations", "0 = aucune animation", Number(c.Appearance.AnimationScale, 0, 2, 0.1, "appearance.animationScale", "0.0'×'"));

        Section("Icônes des applis");
        var packs = new WrapPanel();
        packs.Children.Add(Chip("Icônes de Windows", string.IsNullOrEmpty(c.Appearance.IconPack), () => Set("appearance.iconPack", "")));
        foreach (var pk in IconPacks.Available())
            packs.Children.Add(Chip(pk, pk.Equals(c.Appearance.IconPack, StringComparison.OrdinalIgnoreCase), () => Set("appearance.iconPack", pk)));
        _page.Children.Add(packs);
        var dl = Kit.Text("", 12, "OnSurfaceVariant");
        ButtonsRow(
            Buttons.Filled(Icons.Download, "Télécharger Papirus", () =>
            {
                dl.Text = "Téléchargement…";
                var prog = new Progress<string>(m => dl.Text = m);
                _ = Task.Run(async () =>
                {
                    var err = await IconPacks.DownloadPapirusAsync(prog);
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (err != null) { dl.Text = err; return; }
                        Set("appearance.iconPack", "Papirus");
                        Refresh();
                    });
                });
            }, primary: false),
            Buttons.Filled(Icons.Folder, "Ouvrir le dossier des packs", IconPacks.OpenFolder, primary: false));
        _page.Children.Add(dl);
        Note("Un pack = un dossier dans " + IconPacks.PackFolder + " (thème d'icônes Linux comme Papirus ou Tela, ou simples images : spotify.png, discord.svg…).");

        Section("Fond d'écran");
        _page.Children.Add(WallpaperGrid(c));
        ButtonsRow(
            Buttons.Filled(Icons.Casino, "Fond aléatoire", () => _host.Command("wallpaper.random")),
            Buttons.Filled(Icons.Folder, "Ouvrir le dossier", () => { Directory.CreateDirectory(c.WallpapersDir); Launch.Run($"explorer.exe \"{c.WallpapersDir}\""); }, primary: false),
            Buttons.Filled(Icons.Wallpaper, "Wallpaper Engine…", () => { Close(); _host.Command("launcher.open >fond "); }, primary: false));
        Note($"Mets tes images dans {c.WallpapersDir} : elles apparaissent ici. Les fonds de Wallpaper Engine sont dans le lanceur (>fond).");
    }

    // ------------------------------------------------------------------ apparence : cartes

    private static UIElement Chip(string label, bool on, Action click)
    {
        var t = Kit.Text(label, 13, on ? "OnPrimary" : "OnSurface", on ? FontWeights.Medium : FontWeights.Normal);
        var p = new Pill { Child = t, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand };
        p.SetResourceReference(Border.BackgroundProperty, on ? "Primary" : "SurfaceHigh");
        if (!on)
        {
            p.MouseEnter += (_, _) => p.SetResourceReference(Border.BackgroundProperty, "SurfaceHighest");
            p.MouseLeave += (_, _) => p.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        }
        p.MouseLeftButtonDown += (_, e) => { e.Handled = true; if (!on) click(); };
        return p;
    }

    /// <summary>Un apercu par theme : fond, fenetre, couleurs d'accent.</summary>
    private UIElement ThemeGrid(ShellConfig c)
    {
        var wrap = new WrapPanel();
        bool dark = c.Appearance.Mode != "light";
        foreach (var name in Theme.Names)
        {
            Palette? pal = name == "dynamic" ? Theme.Current : Theme.Named(name, dark);
            if (pal == null) continue;
            bool on = name == c.Appearance.Scheme;
            Brush B(Color col) { var b = new SolidColorBrush(col); b.Freeze(); return b; }

            var canvas = new Grid { Height = 74 };
            var win = new Border { Background = B(pal.SurfaceHigh), CornerRadius = new CornerRadius(8), Margin = new Thickness(10, 10, 34, 10) };
            var lines = new StackPanel { Margin = new Thickness(8, 8, 8, 0) };
            lines.Children.Add(new Border { Height = 6, Width = 46, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(3), Background = B(pal.Primary) });
            lines.Children.Add(new Border { Height = 4, Width = 60, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2), Background = B(pal.OnSurfaceVariant) });
            lines.Children.Add(new Border { Height = 4, Width = 38, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2), Background = B(pal.Outline) });
            win.Child = lines;
            var dots = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            foreach (var col in new[] { pal.Primary, pal.Secondary, pal.Tertiary })
                dots.Children.Add(new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 2, 0, 2), Background = B(col) });
            canvas.Children.Add(win);
            canvas.Children.Add(dots);
            if (name == "dynamic")
            {
                var ic = Kit.Icon(Icons.Wallpaper, 18, "OnPrimary");
                var badge = new Border { Child = ic, Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = B(pal.Primary), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6) };
                ic.HorizontalAlignment = HorizontalAlignment.Center; ic.VerticalAlignment = VerticalAlignment.Center;
                canvas.Children.Add(badge);
            }
            var preview = new Border { Child = canvas, Background = B(pal.Surface), CornerRadius = new CornerRadius(12), ClipToBounds = true };

            var label = Kit.Text(Theme.Label(name), 12, on ? "Primary" : "OnSurface", on ? FontWeights.SemiBold : FontWeights.Normal);
            label.Margin = new Thickness(4, 6, 0, 0);
            var st = new StackPanel();
            st.Children.Add(preview); st.Children.Add(label);
            var card = new Border { Child = st, Width = 156, Padding = new Thickness(5), Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(2), Cursor = Cursors.Hand, ToolTip = name };
            card.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
            if (on) card.SetResourceReference(Border.BorderBrushProperty, "Primary");
            else
            {
                card.BorderBrush = Brushes.Transparent;
                card.MouseEnter += (_, _) => card.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
                card.MouseLeave += (_, _) => card.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
            }
            string n = name;
            card.MouseLeftButtonDown += (_, e) => { e.Handled = true; if (!on) Set("appearance.scheme", n); };
            wrap.Children.Add(card);
        }
        return wrap;
    }


    /// <summary>Vignettes des fonds d'ecran (chargees en arriere-plan).</summary>
    private UIElement WallpaperGrid(ShellConfig c)
    {
        // images du dossier + fonds Wallpaper Engine (memes vignettes en cache que le carrousel du lanceur)
        var wrap = new WrapPanel();
        List<WallChoice> walls;
        try { walls = WallChoice.All(c.WallpapersDir).Take(90).ToList(); } catch { walls = new(); }
        string? current = WallChoice.CurrentKey();
        foreach (var w in walls)
        {
            bool on = string.Equals(w.Key, current, StringComparison.OrdinalIgnoreCase);
            var img = new Image { Stretch = Stretch.UniformToFill };
            var inner = new Grid();
            inner.Children.Add(img);
            if (w.Engine)
            {
                var badge = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(6),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = Kit.Text("WE · " + w.KindLabel, 10, "OnPrimary", FontWeights.SemiBold) };
                badge.SetResourceReference(Border.BackgroundProperty, "Primary");
                inner.Children.Add(badge);
            }
            var box = new Border { Child = inner, Width = 170, Height = 96, CornerRadius = new CornerRadius(12), ClipToBounds = true };
            box.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
            var frame = new Border { Child = box, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(3), CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(2), Cursor = Cursors.Hand,
                ToolTip = w.Title + (w.Engine ? " · Wallpaper Engine" : "") };
            if (on) frame.SetResourceReference(Border.BorderBrushProperty, "Primary"); else frame.BorderBrush = Brushes.Transparent;
            frame.MouseEnter += (_, _) => { if (!on) frame.SetResourceReference(Border.BorderBrushProperty, "Outline"); };
            frame.MouseLeave += (_, _) => { if (!on) frame.BorderBrush = Brushes.Transparent; };
            var choice = w;
            frame.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                _host.Command(choice.Command);
                foreach (var other in wrap.Children.OfType<Border>()) other.BorderBrush = Brushes.Transparent;
                frame.SetResourceReference(Border.BorderBrushProperty, "Primary");
            };
            wrap.Children.Add(frame);
            if (w.Preview is { } p)
                WallThumbs.Load(p, src =>
                {
                    if (src == null) return;
                    img.Source = src;
                    img.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, Kit.Ms(200)));
                });
        }
        if (walls.Count == 0) Note("Aucune image dans le dossier des fonds d'écran ni fond Wallpaper Engine pour l'instant.");
        return wrap;
    }

    private void Bar()
    {
        var c = App.Config;
        Section("Barre");
        Row("Afficher la barre", null, Switch(c.Bar.Enabled, "bar.enabled"));
        Row("Position", null, Choice(c.Bar.Position, "bar.position", ("left", "Gauche"), ("top", "Haut"), ("right", "Droite"), ("bottom", "Bas")));
        Row("Épaisseur", null, Number(c.Bar.Size, 28, 80, 2, "bar.size"));
        Row("Bureaux affichés", null, Number(c.Bar.Workspaces, 1, 10, 1, "bar.workspaces"));
        Row("Style des bureaux", null, Choice(c.Bar.WorkspaceStyle, "bar.workspaceStyle", ("dots", "Points"), ("numbers", "Numéros")));
        Row("Fenêtre active", "Icône et titre de la fenêtre au centre de la barre", Switch(c.Bar.ShowActiveWindow, "bar.showActiveWindow"));
        Row("Favoris", "Tes applis épinglées, avec un point sous celles qui sont ouvertes", Switch(c.Bar.ShowFavorites, "bar.showFavorites"));
        Row("Applis ouvertes", "Après les favoris : les autres applis ouvertes, avec un point par fenêtre (clic : y aller, clic milieu : fermer, clic droit : menu)", Switch(c.Bar.ShowOpenApps, "bar.showOpenApps"));
        Row("Zone de notification", "Icônes des applis en arrière-plan (Discord, Steam…) en bas de la barre", Switch(c.Bar.ShowTray, "bar.showTray"));
        Row("Icônes dans les bureaux", "Chaque bureau montre les applis qui y sont ouvertes, comme Caelestia", Switch(c.Bar.WorkspaceIcons, "bar.workspaceIcons"));
        Row("Visualiseur audio", "Petites barres qui bougent avec la musique", Switch(c.Bar.ShowVisualizer, "bar.showVisualizer"));
        Row("Horloge sur 24 h", null, Switch(c.Bar.Clock24h, "bar.clock24h"));
        Section("Barre d'informations (haut)");
        Row("Afficher", "Musique, date, météo et performances en haut de l'écran", Switch(c.TopBar.Enabled, "topBar.enabled"));
        Row("Hauteur", null, Number(c.TopBar.Size, 24, 60, 2, "topBar.size"));
        Row("Musique", null, Switch(c.TopBar.ShowMedia, "topBar.showMedia"));
        Row("Météo", null, Switch(c.TopBar.ShowWeather, "topBar.showWeather"));
        Row("Performances", "Processeur, mémoire, réseau", Switch(c.TopBar.ShowStats, "topBar.showStats"));
        Section("Bords de l'écran");
        Row("Panneaux au survol", "Souris contre le bord droit : réglages rapides.  Contre le haut, au centre : tableau de bord.", Switch(c.EdgeHover, "edgeHover"));
        Section("Cadre de l'écran");
        Row("Cadre arrondi", "Le contour signature de Caelestia", Switch(c.Border.Enabled, "border.enabled"));
        Row("Épaisseur du cadre", null, Number(c.Border.Thickness, 0, 30, 1, "border.thickness"));
        Row("Arrondi des coins", null, Number(c.Border.Rounding, 0, 40, 2, "border.rounding"));
    }

    private void Windows()
    {
        var c = App.Config;
        var wm = c.WindowManager;
        Section("Tuiles");
        Row("Fenêtres en tuiles", "Range les fenêtres automatiquement (WenexaShell redémarre)", Switch(wm.Enabled, "windowManager.enabled"));
        Row("Disposition", "Dwindle : chaque fenêtre coupe la place en deux. Master : une grande à gauche.",
            Choice(wm.Layout, "windowManager.layout", ("dwindle", "Dwindle"), ("master", "Master")));
        Row("Espace entre les fenêtres", null, Number(wm.GapsIn, 0, 40, 1, "windowManager.gapsIn"));
        Row("Espace autour", null, Number(wm.GapsOut, 0, 60, 1, "windowManager.gapsOut"));
        Row("Animations", null, Switch(wm.Animations, "windowManager.animations"));
        Row("Le focus suit la souris", "Comme Hyprland : la fenêtre sous la souris devient active", Switch(wm.FocusFollowsMouse, "windowManager.focusFollowsMouse"));
        Row("Alt + Tab du shell", "Montre les fenêtres de tous les bureaux (avec aperçu) et change de bureau en validant. Les jeux en plein écran gardent l'Alt + Tab de Windows.", Switch(wm.AltTab, "windowManager.altTab"));
        Row("Voile derrière les bureaux spéciaux", "Assombrit le bureau quand Spotify, Discord ou le terminal déroulant s'affichent par-dessus", Switch(wm.DimSpecial, "windowManager.dimSpecial"));
        Row("Gestes à la souris", "Win + clic gauche : déplacer  ·  Win + clic droit : redimensionner  ·  Win + molette : bureaux", Switch(wm.MouseBinds, "windowManager.mouseBinds"));
        Section("Apparence des fenêtres");
        Row("Bordure colorée sur la fenêtre active", null, Switch(wm.FocusedBorder, "windowManager.focusedBorder"));
        Row("Coins arrondis", null, Switch(wm.RoundedCorners, "windowManager.roundedCorners"));
        Row("Transparence", "Les fenêtres inactives sont un peu transparentes (jamais les applis du Store)", Switch(wm.Opacity.Enabled, "windowManager.opacity.enabled"));
        Row("Opacité de la fenêtre active", null, Number(wm.Opacity.Focused, 20, 100, 1, "windowManager.opacity.focused", "0' %'", 100));
        Row("Opacité des autres fenêtres", null, Number(wm.Opacity.Unfocused, 20, 100, 1, "windowManager.opacity.unfocused", "0' %'", 100));
        Section("Barre des tâches de Windows");
        Row("Barre des tâches", "Cachée : jamais visible (bouton « Barre Windows » dans les réglages rapides pour l'afficher un instant).  Masquée : revient quand la souris touche le bas.",
            Choice(c.Taskbar, "taskbar", ("hide", "Cachée"), ("autohide", "Masquée"), ("keep", "Garder")));
        Section("Bureaux spéciaux");
        Note("Comme les « special workspaces » de Hyprland : ils s'affichent par-dessus le bureau courant et se rangent d'un raccourci. "
             + "music (Spotify) : Win+M  ·  chat (Discord) : Win+D  ·  term (terminal déroulant) : Win+²  ·  magic (libre) : Win+S, Win+Ctrl+S pour y envoyer une fenêtre.");
    }

    // ------------------------------------------------------------------ raccourcis

    private Action? _recording;   // annule l'enregistrement en cours
    private string _keyFilter = "";

    /// <summary>Touches dessinees comme des capsules de clavier.</summary>
    private static StackPanel Keycaps(string chord, bool highlight = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var tokens = chord.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            if (i > 0)
            {
                var plus = Kit.Text("+", 12, "Outline");
                plus.Margin = new Thickness(4, 0, 4, 0);
                plus.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(plus);
            }
            var t = Kit.Text(Chord.Label(tokens[i]), 12, highlight ? "OnPrimary" : "OnSurface", FontWeights.SemiBold);
            t.TextTrimming = TextTrimming.None;
            t.HorizontalAlignment = HorizontalAlignment.Center;
            var cap = new Border { Child = t, MinWidth = 30, Height = 28, Padding = new Thickness(9, 0, 9, 0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0, 0, 0, 2) };
            t.VerticalAlignment = VerticalAlignment.Center;
            cap.SetResourceReference(Border.BackgroundProperty, highlight ? "Primary" : "SurfaceHighest");
            cap.SetResourceReference(Border.BorderBrushProperty, highlight ? "PrimaryContainer" : "SurfaceHigh");
            row.Children.Add(cap);
        }
        return row;
    }

    private void StopRecording()
    {
        if (_host.Keys is { } k) k.Recorder = null;
        var cancel = _recording;
        _recording = null;
        cancel?.Invoke();
    }

    /// <summary>Ecrit un raccourci : l'ancien est desactive, le nouveau pointe vers l'action.</summary>
    private void SaveBind(string oldChord, string? newChord, string action)
    {
        var binds = new JsonObject();
        foreach (var (k, v) in App.Config.Keybinds) binds[k] = v;
        if (oldChord.Length > 0) binds[oldChord] = "";
        if (!string.IsNullOrEmpty(newChord))
        {
            // la combinaison servait deja ? l'autre action la perd
            binds[newChord] = action;
        }
        Set("keybinds", binds);
        App.Config.Keybinds = binds.ToDictionary(p => p.Key, p => p.Value?.GetValue<string>() ?? "");
    }

    private void Keys()
    {
        var c = App.Config;
        Section("Préréglage");
        var presets = new Segmented([("hyprland", "Hyprland"), ("wenexa", "Wenexa")], c.KeybindPreset);
        presets.Changed += v => { Set("keybindPreset", v); };
        Row("Style des raccourcis", "Hyprland : Win+Q terminal, Win+C fermer, Win+V flottante.  Wenexa : Win+T terminal, Win+Q fermer.", presets);

        // recherche
        var search = Field.Create(_keyFilter, 300);
        var list = new StackPanel();
        search.TextChanged += (_, _) => { _keyFilter = search.Text.Trim(); FillKeys(list); };
        var searchRow = new DockPanel { Margin = new Thickness(0, 18, 0, 4) };
        var ic = Kit.Icon(Icons.Search, 20, "Primary");
        ic.Margin = new Thickness(6, 0, 10, 0);
        ic.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(ic, Dock.Left);
        var reset = Buttons.Filled(Icons.Restart, "Tout remettre par défaut", () => { StopRecording(); Set("keybinds", new JsonObject()); App.Config.Keybinds = new(); }, primary: false);
        DockPanel.SetDock(reset, Dock.Right);
        searchRow.Children.Add(ic); searchRow.Children.Add(reset); searchRow.Children.Add(search);
        search.HorizontalAlignment = HorizontalAlignment.Left;
        _page.Children.Add(searchRow);
        Note("Clique sur un raccourci puis appuie sur la nouvelle combinaison (Échap pour annuler). La touche Windows seule ouvre toujours le lanceur.");
        _page.Children.Add(list);
        FillKeys(list);
    }

    private void FillKeys(StackPanel list)
    {
        StopRecording();
        list.Children.Clear();
        var binds = App.Config.EffectiveKeybinds;
        // les series Win+1..0 sont regroupees en une ligne
        var series = new Dictionary<string, List<string>>();
        var single = new List<(string Chord, string Action)>();
        foreach (var (chord, action) in binds)
        {
            var parts = action.Split(' ', 2);
            if (parts.Length == 2 && int.TryParse(parts[1], out _) && parts[0].ToLowerInvariant() is "workspace.go" or "window.toworkspace" or "window.toworkspacesilent")
            {
                string mods = chord[..chord.LastIndexOf('+')];
                (series.TryGetValue(parts[0].ToLowerInvariant() + "|" + mods, out var l) ? l : series[parts[0].ToLowerInvariant() + "|" + mods] = new()).Add(chord);
            }
            else single.Add((chord, action));
        }
        var rows = single.Select(x => (Desc: Describe(x.Action), x.Chord, x.Action, Series: false)).ToList();
        foreach (var (key, chords) in series)
        {
            var (act, mods) = (key.Split('|')[0], key.Split('|')[1]);
            string text = act switch { "workspace.go" => "Aller au bureau 1 à 10", "window.toworkspace" => "Envoyer la fenêtre au bureau 1 à 10 (et suivre)", _ => "Envoyer la fenêtre au bureau 1 à 10 (sans suivre)" };
            rows.Add((("Bureaux", text), mods + "+1…0", act + " N", true));
        }
        string f = _keyFilter;
        var groups = rows.Where(r => f.Length == 0 || r.Desc.Text.Contains(f, StringComparison.OrdinalIgnoreCase) || r.Chord.Contains(f, StringComparison.OrdinalIgnoreCase) || r.Action.Contains(f, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => GroupOrder(r.Desc.Group)).ThenBy(r => r.Desc.Text, StringComparer.CurrentCulture).GroupBy(r => r.Desc.Group);

        foreach (var g in groups)
        {
            var title = Kit.Text(g.Key, 13, "Primary", FontWeights.SemiBold);
            title.Margin = new Thickness(6, 18, 0, 8);
            list.Children.Add(title);
            var card = new StackPanel();
            bool first = true;
            foreach (var r in g)
            {
                if (!first)
                {
                    var sep = new Border { Height = 1, Margin = new Thickness(16, 0, 16, 0) };
                    sep.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
                    card.Children.Add(sep);
                }
                first = false;
                card.Children.Add(KeyRow(r.Desc.Text, r.Chord, r.Action, r.Series));
            }
            var box = new Border { Child = card, CornerRadius = new CornerRadius(18), Padding = new Thickness(0, 4, 0, 4) };
            box.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
            list.Children.Add(box);
        }
        if (!groups.Any()) Note("Aucun raccourci ne correspond.");
    }

    private static int GroupOrder(string g) => g switch { "Shell" => 0, "Fenêtres" => 1, "Bureaux" => 2, "Applications" => 3, "Son et musique" => 4, _ => 5 };

    private UIElement KeyRow(string text, string chord, string action, bool series)
    {
        var dock = new DockPanel { Margin = new Thickness(18, 8, 10, 8), MinHeight = 34 };
        var desc = Kit.Text(text, 14, "OnSurface", FontWeights.Medium);
        desc.VerticalAlignment = VerticalAlignment.Center;
        desc.ToolTip = action;

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(right, Dock.Right);
        var caps = new Border { Child = Keycaps(chord), Padding = new Thickness(6, 4, 6, 4), CornerRadius = new CornerRadius(12), Background = Brushes.Transparent };
        right.Children.Add(caps);

        if (series)
        {
            caps.ToolTip = "Série de raccourcis : modifiable dans shell.json";
        }
        else
        {
            caps.Cursor = Cursors.Hand;
            caps.ToolTip = "Cliquer pour changer";
            caps.MouseEnter += (_, _) => { if (_recording == null) caps.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh"); };
            caps.MouseLeave += (_, _) => { if (_recording == null) caps.Background = Brushes.Transparent; };
            string current = chord;
            caps.MouseLeftButtonUp += (_, _) =>
            {
                if (_host.Keys == null) return;
                StopRecording();
                var wait = Kit.Text("Appuie sur les touches…", 13, "OnPrimary", FontWeights.Medium);
                var pill = new Pill { Child = wait, Padding = new Thickness(14, 5, 14, 5) };
                pill.SetResourceReference(Border.BackgroundProperty, "Primary");
                pill.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, 0.55, TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
                caps.Child = pill;
                caps.Background = Brushes.Transparent;
                _recording = () => caps.Child = Keycaps(current);
                _host.Keys.Recorder = ch => Dispatcher.BeginInvoke(() =>
                {
                    if (_host.Keys is { } k) k.Recorder = null;
                    _recording = null;
                    if (ch.Vk == 0x1B && !ch.Win && !ch.Ctrl && !ch.Alt && !ch.Shift) { caps.Child = Keycaps(current); return; } // Echap : annule
                    string nw = ch.ToString();
                    if (!ch.Win && !ch.Ctrl && !ch.Alt) { caps.Child = Keycaps(current); _host.Notify("Raccourci refusé", "Ajoute Win, Ctrl ou Alt pour ne pas bloquer la saisie de texte."); return; }
                    SaveBind(current, nw, action);
                    current = nw;
                    caps.Child = Keycaps(nw, highlight: true);
                    var done = caps.Child as StackPanel;
                    var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                    t.Tick += (_, _) => { t.Stop(); if (ReferenceEquals(caps.Child, done)) caps.Child = Keycaps(current); };
                    t.Start();
                });
            };
            var off = Kit.Ghost(Kit.Icon(Icons.Close, 16, "OnSurfaceVariant"), () => { StopRecording(); SaveBind(chord, null, action); dock.Opacity = 0.35; dock.IsEnabled = false; }, "Désactiver ce raccourci", 5);
            off.Margin = new Thickness(4, 0, 0, 0);
            right.Children.Add(off);
        }
        dock.Children.Add(right);
        dock.Children.Add(desc);
        return dock;
    }

    /// <summary>Description en francais d'une commande, et son groupe.</summary>
    private static (string Group, string Text) Describe(string action)
    {
        var p = action.Split(' ', 2);
        string a = p[0].ToLowerInvariant(), arg = p.Length > 1 ? p[1] : "";
        string dir = arg switch { "left" => "à gauche", "right" => "à droite", "up" => "en haut", "down" => "en bas", _ => arg };
        return a switch
        {
            "window.close" => ("Fenêtres", "Fermer la fenêtre"),
            "window.fullscreen" => ("Fenêtres", "Plein écran"),
            "window.float" => ("Fenêtres", "Fenêtre flottante"),
            "window.center" => ("Fenêtres", "Centrer la fenêtre"),
            "window.focus" => ("Fenêtres", "Aller à la fenêtre " + dir),
            "window.move" => ("Fenêtres", "Déplacer la fenêtre " + dir),
            "window.toworkspace" => ("Bureaux", $"Envoyer la fenêtre au bureau {arg}"),
            "window.toworkspacesilent" => ("Bureaux", $"Envoyer au bureau {arg} sans suivre"),
            "window.tospecial" => ("Bureaux", $"Envoyer sur le bureau spécial {arg}"),
            "workspace.go" => ("Bureaux", $"Aller au bureau {arg}"),
            "workspace.next" => ("Bureaux", "Bureau suivant"),
            "workspace.prev" => ("Bureaux", "Bureau précédent"),
            "special.toggle" => ("Bureaux", $"Bureau spécial {arg}"),
            "layout.toggle" => ("Fenêtres", "Changer de disposition"),
            "layout.ratio" => ("Fenêtres", "Taille de la première fenêtre " + arg),
            "app" => ("Applications", arg switch { "terminal" => "Terminal", "browser" => "Navigateur", "explorer" => "Explorateur", "editor" => "Éditeur", _ => arg }),
            "exec" => ("Applications", "Lancer " + arg),
            "launcher.toggle" => ("Shell", "Lanceur"),
            "dashboard.toggle" => ("Shell", "Tableau de bord"),
            "session.toggle" => ("Shell", "Menu d'alimentation"),
            "settings.open" => ("Shell", "Paramètres"),
            "controlcenter.toggle" => ("Shell", "Réglages rapides (panneau de droite)"),
            "notifications.toggle" => ("Shell", "Centre de notifications"),
            "window.maximize" => ("Fenêtres", "Agrandir dans le bureau (la barre reste)"),
            "taskbar.peek" => ("Shell", "Montrer la barre des tâches Windows"),
            "awake.toggle" => ("Shell", "Rester éveillé"),
            "wallpaper.random" => ("Shell", "Fond d'écran aléatoire"),
            "shell.reload" => ("Shell", "Recharger le shell"),
            "shell.quit" => ("Shell", "Quitter le shell"),
            "media" => ("Son et musique", arg switch { "next" => "Morceau suivant", "prev" => "Morceau précédent", _ => "Lecture / pause" }),
            "volume" => ("Son et musique", arg switch { "up" => "Monter le son", "down" => "Baisser le son", _ => "Couper le son" }),
            _ => ("Autres", action),
        };
    }

    private void Favorites()
    {
        var favs = App.Config.Launcher.Favorites;
        Section("Applis épinglées");
        Note("Elles s'affichent dans la barre et en haut du lanceur. Dans le lanceur, Ctrl+P (ou clic droit) épingle l'appli sélectionnée. "
             + "Dans la barre : clic = ouvrir ou retrouver la fenêtre, clic molette = nouvelle fenêtre, clic droit = retirer.");
        if (favs.Count == 0) Note("Aucun favori pour l'instant : ajoute-en ci-dessous.");
        for (int i = 0; i < favs.Count; i++)
        {
            var app = _host.Apps.Find(favs[i]);
            if (app == null) continue;
            int idx = i;
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(Kit.Ghost(Kit.Icon(Icons.Up, 20), () => MoveFav(idx, -1), "Monter", 5));
            actions.Children.Add(Kit.Ghost(Kit.Icon(Icons.Down, 20), () => MoveFav(idx, 1), "Descendre", 5));
            actions.Children.Add(Kit.Ghost(Kit.Icon(Icons.Delete, 20, "Error"), () => _host.Command("favorite.toggle " + app.AppId), "Retirer", 5));
            Row(app.Name, null, actions);
            if (_page.Children[^1] is Border { Child: DockPanel d } && d.Children[^1] is StackPanel texts)
            {
                var img = new Image { Source = IconPacks.Find(app.Name, null, app.AppId, AppIndex.ExePath(app.AppId), 32) ?? ShellIcons.ForApp(app.AppId, 32), Width = 28, Height = 28, Margin = new Thickness(0, 0, 12, 0) };
                d.Children.Remove(texts);
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(img);
                line.Children.Add(texts);
                d.Children.Add(line);
            }
        }

        Section("Ajouter");
        var search = Field.Create("", 320);
        var results = new StackPanel();
        void Update()
        {
            results.Children.Clear();
            string q = search.Text.Trim();
            if (q.Length == 0) return;
            foreach (var app in _host.Apps.Search(q, []).Where(a => !favs.Contains(a.AppId, StringComparer.OrdinalIgnoreCase)).Take(6))
            {
                var row = new DockPanel();
                var img = new Image { Source = IconPacks.Find(app.Name, null, app.AppId, AppIndex.ExePath(app.AppId), 32) ?? ShellIcons.ForApp(app.AppId, 32), Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0) };
                DockPanel.SetDock(img, Dock.Left);
                var add = Kit.Ghost(Kit.Icon(Icons.Add, 20, "Primary"), () => { _host.Command("favorite.toggle " + app.AppId); }, "Épingler", 5);
                DockPanel.SetDock(add, Dock.Right);
                row.Children.Add(img); row.Children.Add(add); row.Children.Add(Kit.Text(app.Name, 13));
                var b = new Border { Child = row, Padding = new Thickness(12, 6, 8, 6), CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 2, 0, 0) };
                b.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
                results.Children.Add(b);
            }
        }
        search.TextChanged += (_, _) => Update();
        Row("Chercher une appli", null, search);
        _page.Children.Add(results);
    }

    private void MoveFav(int i, int d)
    {
        var list = App.Config.Launcher.Favorites.ToList();
        int j = i + d;
        if (j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        Set("launcher.favorites", new JsonArray(list.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()));
    }

    private void Integrations()
    {
        var ig = App.Config.Integrations;
        Section("Windows");
        Row("Couleur d'accent de Windows", "Menu Démarrer, barre des tâches, Paramètres et Explorateur aux couleurs du thème. Désactiver remet tes couleurs d'avant.",
            Switch(ig.WindowsAccent, "integrations.windowsAccent"));
        Row("Barres de titre", "La barre de titre de chaque fenêtre prend la couleur du thème (Windows 11)", Switch(ig.TitleBars, "integrations.titleBars"));
        Row("Explorateur de fichiers", "Mode sombre / clair du thème et fond translucide teinté (Mica) sur les fenêtres de l'Explorateur", Switch(ig.Explorer, "integrations.explorer"));
        {
            var status = Kit.Text("", 12, "OnSurfaceVariant");
            bool inst = ExplorerSkin.Installed;
            var btn = Buttons.Filled(inst ? Icons.Delete : Icons.Download, inst ? "Retirer" : "Installer", async () =>
            {
                string? err;
                if (ExplorerSkin.Installed) err = await ExplorerSkin.UninstallAsync();
                else err = await ExplorerSkin.InstallAsync(Theme.Current, Theme.Dark, new Progress<string>(m => status.Text = m));
                if (err != null) status.Text = err;
                else { _host.Notify("Explorateur", ExplorerSkin.Installed ? "Fond aux couleurs du thème installé : rouvre tes fenêtres de l'Explorateur." : "Extension retirée : rouvre tes fenêtres de l'Explorateur."); Refresh(); }
            }, primary: !inst);
            var box = new StackPanel { Orientation = Orientation.Horizontal };
            box.Children.Add(btn);
            Row("Contenu de l'Explorateur aux couleurs du thème",
                "Windows ne permet pas de recolorer l'intérieur de l'Explorateur : WenexaShell installe ExplorerBlurMica (outil open source, LGPL), "
                + "qui rend son fond translucide et teinté par ton thème. Windows demande les droits administrateur. "
                + "En cas de souci, maintiens Échap en ouvrant l'Explorateur, puis retire-le ici.", box);
            _page.Children.Add(status);
        }
        Row("Fichiers Wenexa", "Gestionnaire de fichiers aux couleurs du shell (Win + E, ou « Fichiers » dans le lanceur) : onglets, aperçus, glisser-déposer, corbeille, menu de Windows via « Plus d'options ».",
            Buttons.Filled(Icons.Folder, "Ouvrir", () => _host.Command("files.open"), primary: false));
        Row("Ouvrir les dossiers avec Fichiers Wenexa", "Double-cliquer un dossier ou un lecteur (bureau, raccourcis, autres applis) ouvre Fichiers au lieu de l'Explorateur. Désactiver remet l'Explorateur.",
            new Toggle(FileManagerDefault.IsSet()).Also(t => t.Changed += v =>
            {
                try { FileManagerDefault.Set(v); }
                catch (Exception ex) { Log.Error("Fichiers par défaut", ex); _host.Notify("Fichiers Wenexa", "Réglage impossible : " + ex.Message); }
            }));
        Section("Applications");
        bool wt = ThemeSync.TerminalSettingsFiles().Any();
        Row("Terminal Windows", wt ? "Palette « Wenexa » mise à jour avec le thème" : "Terminal Windows introuvable", Switch(ig.Terminal, "integrations.terminal"));
        Row("Spotify", AppSkins.SpotifyIsStore ? "La version du Microsoft Store ne peut pas être modifiée : installe Spotify depuis spotify.com"
                       : AppSkins.SpotifyInstalled ? "Couleurs du thème intégrées à Spotify, sans Spicetify (retiré s'il était présent, avec sauvegarde). Pris en compte au démarrage de Spotify. Désactiver remet Spotify d'origine."
                       : "Spotify n'est pas installé",
            Switch(ig.Spotify, "integrations.spotify"));
        if (ig.Spotify && AppSkins.SpotifyInstalled && !AppSkins.SpotifyIsStore)
        {
            var st = Kit.Text(AppSkins.SpotifyNeedsRestart ? "Spotify doit redémarrer pour prendre les couleurs." : "", 12, "OnSurfaceVariant");
            var box = new StackPanel { Orientation = Orientation.Horizontal };
            box.Children.Add(Buttons.Filled(Icons.Refresh, "Appliquer et redémarrer Spotify", async () =>
            {
                st.Text = "Redémarrage de Spotify…";
                bool ok = await AppSkins.RestartSpotifyAsync();
                st.Text = ok ? "Spotify a redémarré aux couleurs du thème." : "Spotify n'a pas pu être habillé (détails dans le journal).";
            }, primary: false));
            Row("Spotify : redémarrage", "Ferme Spotify, applique les couleurs puis le relance.", box);
            _page.Children.Add(st);
        }
        Row("Discord", AppSkins.DiscordInstalled ? "Couleurs du thème dans Discord, sans Vencord. Le nouveau Discord (2.x) ne se modifie plus sur le disque : il prend les couleurs en direct quand il est lancé par « Appliquer et redémarrer Discord ». "
                                                 + "Attention : un port de débogage local (127.0.0.1, port au hasard) reste ouvert tant que ce Discord tourne ; pendant ce temps, un programme de ton ordinateur pourrait piloter ta session Discord. "
                                                 + "Au démarrage de Windows, Discord se lance sans couleurs jusqu'au prochain clic. Modifier Discord est contraire à ses conditions d'utilisation, comme Vencord."
                       : "Discord n'est pas installé",
            Switch(ig.Discord, "integrations.discord"));
        if (ig.Discord && AppSkins.DiscordInstalled)
        {
            var st = Kit.Text(AppSkins.DiscordLive ? "Couleurs actives en direct." : "", 12, "OnSurfaceVariant");
            var box = new StackPanel { Orientation = Orientation.Horizontal };
            box.Children.Add(Buttons.Filled(Icons.Refresh, "Appliquer et redémarrer Discord", async () =>
            {
                st.Text = "Redémarrage de Discord…";
                bool ok = await AppSkins.RestartDiscordAsync();
                st.Text = ok ? "Discord a redémarré aux couleurs du thème (elles suivront le shell en direct)." : "Discord a redémarré, mais les couleurs ne sont pas encore actives (détails dans le journal).";
            }, primary: false));
            Row("Discord : redémarrage", "Ferme Discord, puis le relance avec les couleurs du thème.", box);
            _page.Children.Add(st);
        }
        bool code = ThemeSync.VsCodeUserDirs().Any();
        Row("VS Code", code ? "Thème « Wenexa » installé et choisi automatiquement, mis à jour avec tes couleurs"
                            : "VS Code n'est pas installé : le thème s'installera tout seul dès qu'il le sera",
            Switch(ig.VsCode, "integrations.vsCode"));
        bool jb = ThemeSync.JetBrainsConfigDirs().Any();
        Row("IntelliJ et IDE JetBrains", jb ? "Jeu de couleurs « Wenexa » de l'éditeur (Paramètres → Éditeur → Jeu de couleurs) et thème sombre / clair"
                                           : "Aucun IDE JetBrains trouvé : le jeu de couleurs s'ajoutera dès que tu en installeras un (IntelliJ, PyCharm, Rider…)",
            Switch(ig.JetBrains, "integrations.jetBrains"));
        string we = !WallpaperEngine.Installed ? "Wallpaper Engine n'est pas installé"
            : WallpaperEngine.Running ? "Détecté et lancé : les couleurs suivent ton fond animé" : "Installé mais pas lancé";
        Row("Wallpaper Engine", we, Switch(ig.WallpaperEngine, "integrations.wallpaperEngine", _ => Theme.Apply(App.Config)));
        var buttons = new List<Button>
        {
            Buttons.Filled(Icons.Brush, "Appliquer les couleurs maintenant", () => { ThemeSync.Run(force: true); _host.Notify("Thème", "Couleurs appliquées aux intégrations activées."); }),
        };
        ButtonsRow(buttons.ToArray());

        Section("Terminal Wenexa");
        Note("Installe un terminal plus joli et plus pratique : police JetBrains Mono Nerd Font, invite Starship aux couleurs du thème, "
             + "fastfetch, suggestions et complétion améliorées dans PowerShell, raccourcis ll / lg / y. Tout est réversible avec le bouton « Désinstaller ».");
        ButtonsRow(
            Buttons.Filled(Icons.Terminal, "Installer le terminal Wenexa", () => _host.Command("terminal.setup")),
            Buttons.Filled(Icons.Terminal, "Terminal déroulant (Win+²)", () => _host.Command("special.toggle term"), primary: false),
            Buttons.Filled(Icons.Delete, "Désinstaller", () => _host.Command("terminal.setup uninstall"), primary: false));
        // logo affiche par fastfetch en haut du terminal
        string cur = ig.TerminalLogo;
        bool custom = cur is not ("wenexa" or "windows" or "none" or "");
        var logos = new WrapPanel();
        foreach (var (k, label) in TerminalFetch.Logos)
        {
            bool on = k == "custom" ? custom : k == cur || (k == "wenexa" && cur == "");
            logos.Children.Add(Chip(label, on, () =>
            {
                if (k != "custom") { Set("integrations.terminalLogo", k); ThemeSync.Run(force: true); Refresh(); return; }
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.ico;*.gif", Title = "Logo du terminal" };
                if (dlg.ShowDialog(this) == true) { Set("integrations.terminalLogo", dlg.FileName); ThemeSync.Run(force: true); Refresh(); }
            }));
        }
        Row("Logo du terminal", TerminalFetch.Installed ? "Dessiné aux couleurs du thème à côté des infos de fastfetch (ouvre un nouveau terminal pour le voir)"
                                                        : "Installe d'abord le terminal Wenexa", logos);
    }

    private void SystemPage()
    {
        var c = App.Config;
        Section("Général");
        Row("Lancer au démarrage de Windows", null, StartupToggle());
        Row("Touche Windows seule ouvre le lanceur", "Sinon le menu Démarrer s'ouvre normalement", Switch(c.Launcher.WinKeyOpens, "launcher.winKeyOpens"));
        Row("Indicateur de volume", "WenexaShell redémarre", Switch(c.Osd, "osd"));
        Section("Notifications");
        Row("Ne pas déranger", "Les notifications vont dans le centre (Win+Alt+N) sans apparaître à l'écran", new Toggle(_host.Notifications?.DoNotDisturb == true).Also(t => t.Changed += v => { if (_host.Notifications != null) _host.Notifications.DoNotDisturb = v; }));
        Row("Remplacer les notifications de Windows", "Les bannières de Windows sont cachées pour chaque appli : seules les notifications façon Caelestia s'affichent (elles restent aussi dans le centre de Windows). Désactiver remet les bannières de Windows.",
            Switch(c.ReplaceWindowsNotifications, "replaceWindowsNotifications"));
        Section("Météo");
        var city = Field.Create(c.Dashboard.WeatherLocation, 220);
        city.LostFocus += (_, _) => Set("dashboard.weatherLocation", city.Text.Trim());
        city.KeyDown += (_, e) => { if (e.Key == Key.Enter) Set("dashboard.weatherLocation", city.Text.Trim()); };
        Row("Ville", "« auto » = position approximative d'après ton adresse IP (ipwho.is). Vide = pas de météo.", city);
        Section("Applications des raccourcis");
        void App2(string label, string key, string value)
        {
            var f = Field.Create(value, 260);
            f.LostFocus += (_, _) => Set("apps." + key, f.Text.Trim());
            Row(label, value.Length == 0 ? "Vide = choix automatique" : null, f);
        }
        App2("Terminal", "terminal", c.Apps.Terminal);
        App2("Navigateur", "browser", c.Apps.Browser);
        App2("Explorateur", "explorer", c.Apps.Explorer);
        App2("Éditeur", "editor", c.Apps.Editor);
        Section("Fichiers");
        ButtonsRow(
            Buttons.Filled(Icons.Code, "Ouvrir shell.json", () => _host.Command("config.open"), primary: false),
            Buttons.Filled(Icons.Folder, "Dossier de configuration", () => Launch.Run($"explorer.exe \"{Paths.ConfigDir}\""), primary: false),
            Buttons.Filled(Icons.Info, "Journal", () => Launch.Run($"notepad.exe \"{Paths.LogFile}\""), primary: false));
    }

    private static string StartupLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "WenexaShell.lnk");

    private Toggle StartupToggle()
    {
        var t = new Toggle(File.Exists(StartupLink));
        t.Changed += on =>
        {
            try
            {
                if (!on) { File.Delete(StartupLink); return; }
                var shellType = Type.GetTypeFromProgID("WScript.Shell")!;
                dynamic sh = Activator.CreateInstance(shellType)!;
                dynamic lnk = sh.CreateShortcut(StartupLink);
                lnk.TargetPath = Environment.ProcessPath;
                lnk.WorkingDirectory = AppContext.BaseDirectory;
                lnk.Description = "WenexaShell";
                lnk.Save();
            }
            catch (Exception ex) { Log.Error("Lancement au demarrage", ex); }
        };
        return t;
    }

    private bool _updating;

    /// <summary>Section « Mises a jour » : verifier, lire les nouveautes, installer en un clic.</summary>
    private void UpdateSection()
    {
        Section("Mises à jour");
        var status = Kit.Text("", 14, "OnSurface", FontWeights.Medium);
        status.TextWrapping = TextWrapping.Wrap;
        var detail = Kit.Text("", 12.5, "OnSurfaceVariant");
        detail.TextWrapping = TextWrapping.Wrap;
        detail.Margin = new Thickness(0, 6, 0, 0);
        var bar = new Track(6) { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var card = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
        card.Children.Add(status); card.Children.Add(detail); card.Children.Add(bar); card.Children.Add(buttons);
        var box = Kit.Card(card);
        box.Margin = new Thickness(0, 4, 0, 10);
        _page.Children.Add(box);

        void Render(string? error = null)
        {
            buttons.Children.Clear();
            var rel = Updater.Latest;
            if (error != null)
            {
                status.Text = $"Version installée : {Updater.CurrentText}";
                detail.Text = error;
            }
            else if (rel == null)
            {
                status.Text = $"Version installée : {Updater.CurrentText}";
                detail.Text = "Recherche de la dernière version sur GitHub…";
            }
            else if (Updater.UpdateAvailable)
            {
                status.Text = $"Nouvelle version disponible : {rel.Tag.TrimStart('v')}  (tu as la {Updater.CurrentText})";
                var notes = Updater.ShortNotes(rel);
                detail.Text = $"Publiée le {rel.Published:d MMMM yyyy}" + (notes.Length > 0 ? "\n\n" + notes : "");
                if (Updater.CanSelfUpdate)
                    buttons.Children.Add(Buttons.Filled(Icons.Download, $"Mettre à jour ({Math.Max(1, rel.Size / 1048576)} Mo)", () => Install(rel)));
                else
                    detail.Text += "\n\nCette copie ne tourne pas depuis son dossier d'installation : mets-la à jour avec scripts\\install.ps1.";
            }
            else
            {
                status.Text = $"WenexaShell est à jour ({Updater.CurrentText})";
                detail.Text = $"Dernière vérification : {Updater.LastCheck:HH:mm}.";
            }
            if (!_updating)
            {
                buttons.Children.Add(Buttons.Filled(Icons.Refresh, "Vérifier maintenant", async () =>
                {
                    detail.Text = "Recherche de la dernière version sur GitHub…";
                    Render(await Updater.CheckAsync());
                }, primary: !Updater.UpdateAvailable));
                if (rel != null)
                    buttons.Children.Add(Buttons.Filled(Icons.OpenNew, "Notes de version", () => Launch.Run(rel.PageUrl), primary: false));
            }
            foreach (FrameworkElement b in buttons.Children) b.Margin = new Thickness(0, 0, 8, 0);
        }

        async void Install(Updater.Release rel)
        {
            if (_updating) return;
            _updating = true;
            buttons.Children.Clear();
            bar.Visibility = Visibility.Visible; bar.Value = 0;
            status.Text = $"Téléchargement de la version {rel.Tag.TrimStart('v')}…";
            detail.Text = "Empreinte SHA-256 vérifiée avant l'installation. Tes réglages sont gardés.";
            try
            {
                var staging = await Updater.DownloadAsync(rel, new Progress<double>(p => { bar.Value = p; status.Text = $"Téléchargement de la version {rel.Tag.TrimStart('v')}… {Math.Round(p * 100)} %"; }));
                status.Text = "Installation : WenexaShell redémarre dans un instant…";
                detail.Text = "Tes fenêtres restent ouvertes. Le shell revient tout seul en quelques secondes.";
                await Task.Delay(900);
                Updater.ApplyAndRestart(staging, () => _host.Command("shell.quit"));
            }
            catch (Exception ex)
            {
                Log.Error("Mise a jour", ex);
                _updating = false;
                bar.Visibility = Visibility.Collapsed;
                Render("La mise à jour a échoué : " + ex.Message);
            }
        }

        Render();
        if (!_updating && (Updater.Latest == null || (DateTime.Now - Updater.LastCheck).TotalMinutes > 10))
            _ = Updater.CheckAsync().ContinueWith(t => Dispatcher.BeginInvoke(() => { if (box.IsLoaded) Render(t.Result); }));
        Row("Vérifier automatiquement", "Au démarrage puis toutes les 6 heures ; une notification te prévient, rien n'est installé sans ton clic.", Switch(App.Config.CheckUpdates, "checkUpdates"));
    }

    private void About()
    {
        var v = typeof(App).Assembly.GetName().Version;
        UpdateSection();
        Section("WenexaShell");
        Note($"Version {v?.ToString(3)}  ·  un bureau façon Caelestia / Hyprland pour Windows, écrit en C#.");
        Note("Inspiré de Caelestia Shell (Linux) et de Caelestia Win. Polices Rubik (OFL) et Material Icons (Apache 2.0). Licence MIT.");
        ButtonsRow(
            Buttons.Filled(Icons.OpenNew, "Page GitHub", () => Launch.Run("https://github.com/Dexsirko/WenexaShell")),
            Buttons.Filled(Icons.Refresh, "Recharger le shell", () => _host.Command("shell.reload"), primary: false),
            Buttons.Filled(Icons.Window, "Rendre toutes les fenêtres", () => _host.Command("shell.recover"), primary: false));
    }
}

internal static class Fluent
{
    public static T Also<T>(this T value, Action<T> act) { act(value); return value; }
}
