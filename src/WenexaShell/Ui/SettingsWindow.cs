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
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.FocusedElement is not TextBox) Close(); };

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
        head.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 1) DragMove(); };
        side.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is Border or DockPanel or StackPanel) DragMove(); };

        _scroll = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var right = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        right.Children.Add(head);
        right.Children.Add(_scroll);

        var sideBg = new Border { Child = side, CornerRadius = new CornerRadius(22, 0, 0, 22) };
        sideBg.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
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
            item.MouseLeftButtonUp += (_, _) => Show(k);
            _nav.Children.Add(item);
        }
    }

    public void Show(string page)
    {
        _current = Pages.Any(p => p.Key == page) ? page : "appearance";
        BuildNav();
        _pageTitle.Text = Pages.First(p => p.Key == _current).Label;
        _page.Children.Clear();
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
        _scroll.ScrollToTop();
    }

    /// <summary>Rafraichit la page courante apres le rechargement de la configuration.</summary>
    public void Refresh() => Show(_current);

    // ------------------------------------------------------------------ briques

    private static void Set(string path, JsonNode? value) => ShellHost.SetConfig((path, value));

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

    private Stepper Number(double value, double min, double max, double step, string path, string format = "0", double factor = 1)
    {
        var s = new Stepper(value * factor, min, max, step, format);
        s.Changed += v => Set(path, factor == 1 ? JsonValue.Create(v) : JsonValue.Create(Math.Round(v / factor, 3)));
        return s;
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

        Section("Couleurs");
        Row("Thème", "dynamic = couleurs tirées de ton fond d'écran (ou de Wallpaper Engine)",
            Choice(c.Appearance.Scheme, "appearance.scheme", Theme.Names.Select(n => (n, n == "dynamic" ? "Dynamique" : n)).ToArray()));
        Row("Mode", null, Choice(c.Appearance.Mode, "appearance.mode", ("dark", "Sombre"), ("light", "Clair")));
        Row("Arrondi des panneaux", null, Number(c.Appearance.Rounding, 0, 36, 2, "appearance.rounding"));
        Row("Opacité de la barre et des panneaux", "En pourcentage", Number(c.Appearance.Transparency, 50, 100, 5, "appearance.transparency", "0' %'", 100));
        Row("Animations", null, Choice(c.Appearance.AnimationScale switch { 0 => "0", < 0.8 => "0.6", > 1.3 => "1.6", _ => "1" }, "appearance.animationScale",
            ("0", "Aucune"), ("0.6", "Rapides"), ("1", "Normales"), ("1.6", "Lentes")).Also(s => s.Changed += v => Set("appearance.animationScale", double.Parse(v, System.Globalization.CultureInfo.InvariantCulture))));

        Section("Fond d'écran");
        ButtonsRow(
            Buttons.Filled(Icons.Wallpaper, "Choisir un fond", () => { Close(); _host.Command("launcher.open >wallpaper "); }),
            Buttons.Filled(Icons.Casino, "Fond aléatoire", () => _host.Command("wallpaper.random"), primary: false),
            Buttons.Filled(Icons.Folder, "Ouvrir le dossier", () => { Directory.CreateDirectory(c.WallpapersDir); Launch.Run($"explorer.exe \"{c.WallpapersDir}\""); }, primary: false));
        Note($"Mets tes images dans {c.WallpapersDir}. Les fonds de Wallpaper Engine apparaissent aussi dans la liste.");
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
        Row("Visualiseur audio", "Petites barres qui bougent avec la musique", Switch(c.Bar.ShowVisualizer, "bar.showVisualizer"));
        Row("Horloge sur 24 h", null, Switch(c.Bar.Clock24h, "bar.clock24h"));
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
        Row("Gestes à la souris", "Win + clic gauche : déplacer  ·  Win + clic droit : redimensionner  ·  Win + molette : bureaux", Switch(wm.MouseBinds, "windowManager.mouseBinds"));
        Section("Apparence des fenêtres");
        Row("Bordure colorée sur la fenêtre active", null, Switch(wm.FocusedBorder, "windowManager.focusedBorder"));
        Row("Coins arrondis", null, Switch(wm.RoundedCorners, "windowManager.roundedCorners"));
        Row("Transparence", "Les fenêtres inactives sont un peu transparentes (jamais les applis du Store)", Switch(wm.Opacity.Enabled, "windowManager.opacity.enabled"));
        Row("Opacité de la fenêtre active", null, Number(wm.Opacity.Focused, 20, 100, 1, "windowManager.opacity.focused", "0' %'", 100));
        Row("Opacité des autres fenêtres", null, Number(wm.Opacity.Unfocused, 20, 100, 1, "windowManager.opacity.unfocused", "0' %'", 100));
        Section("Barre des tâches de Windows");
        Row("Barre des tâches", "Masquée : elle revient quand la souris touche le bas de l'écran",
            Choice(c.Taskbar, "taskbar", ("keep", "Garder"), ("autohide", "Masquée"), ("hide", "Cachée")));
        Section("Bureaux spéciaux");
        Note("Comme les « special workspaces » de Hyprland : ils s'affichent par-dessus le bureau courant et se rangent d'un raccourci. "
             + "music (Spotify) : Win+M  ·  chat (Discord) : Win+D  ·  term (terminal déroulant) : Win+²  ·  magic (libre) : Win+S, Win+Ctrl+S pour y envoyer une fenêtre.");
    }

    private void Keys()
    {
        var c = App.Config;
        Section("Préréglage");
        Row("Style des raccourcis", "Hyprland : Win+Q terminal, Win+C fermer, Win+V flottante, Win+R lanceur.  Wenexa : Win+T terminal, Win+Q fermer (comme Caelestia).",
            Choice(c.KeybindPreset, "keybindPreset", ("hyprland", "Hyprland"), ("wenexa", "Wenexa")));
        Note("Win seule ouvre le lanceur. Clique sur un raccourci pour le changer (ex. Win+Shift+K), puis Entrée. Vide = désactivé.");
        Section("Raccourcis");
        foreach (var group in c.EffectiveKeybinds.OrderBy(k => Describe(k.Value).Group).ThenBy(k => Describe(k.Value).Text).GroupBy(k => Describe(k.Value).Group))
        {
            var gt = Kit.Text(group.Key, 12, "OnSurfaceVariant", FontWeights.Medium);
            gt.Margin = new Thickness(8, 10, 0, 4);
            _page.Children.Add(gt);
            foreach (var (chord, action) in group)
            {
                var box = Field.Create(chord, 200);
                string oldChord = chord, act = action;
                void Commit()
                {
                    string nw = box.Text.Trim();
                    if (nw.Equals(oldChord, StringComparison.OrdinalIgnoreCase)) return;
                    if (nw.Length > 0 && !Chord.TryParse(nw, out _)) { box.Text = oldChord; _host.Notify("Raccourci non reconnu", nw); return; }
                    var binds = new JsonObject();
                    foreach (var (k, v) in App.Config.Keybinds) binds[k] = v;
                    binds[oldChord] = "";
                    if (nw.Length > 0) binds[nw] = act;
                    Set("keybinds", binds);
                }
                box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
                box.LostFocus += (_, _) => Commit();
                Row(Describe(action).Text, action, box);
            }
        }
        ButtonsRow(Buttons.Filled(Icons.Restart, "Remettre les raccourcis par défaut", () => Set("keybinds", new JsonObject()), primary: false));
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
                var img = new Image { Source = ShellIcons.ForApp(app.AppId, 32), Width = 28, Height = 28, Margin = new Thickness(0, 0, 12, 0) };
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
                var img = new Image { Source = ShellIcons.ForApp(app.AppId, 32), Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0) };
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
        Section("Applications");
        bool wt = ThemeSync.TerminalSettingsFiles().Any();
        Row("Terminal Windows", wt ? "Palette « Wenexa » mise à jour avec le thème" : "Terminal Windows introuvable", Switch(ig.Terminal, "integrations.terminal"));
        bool spice = ThemeSync.SpicetifyExe() != null;
        Row("Spotify", spice ? "Thème Spicetify « Wenexa » (Spotify redémarre la première fois)" : "Spicetify n'est pas installé : winget install Spicetify.Spicetify",
            Switch(ig.Spotify, "integrations.spotify"));
        bool vencord = ThemeSync.DiscordThemeDirs().Any();
        Row("Discord", vencord ? "Thème « Wenexa » ajouté à Vencord / BetterDiscord : active-le dans les réglages de Discord (Thèmes)"
                               : "Discord ne peut pas changer de thème sans Vencord ou BetterDiscord (installe Vencord, puis active ceci)",
            Switch(ig.Discord, "integrations.discord"));
        string we = !WallpaperEngine.Installed ? "Wallpaper Engine n'est pas installé"
            : WallpaperEngine.Running ? "Détecté et lancé : les couleurs suivent ton fond animé" : "Installé mais pas lancé";
        Row("Wallpaper Engine", we, Switch(ig.WallpaperEngine, "integrations.wallpaperEngine", _ => Theme.Apply(App.Config)));
        var buttons = new List<Button>
        {
            Buttons.Filled(Icons.Brush, "Appliquer les couleurs maintenant", () => { ThemeSync.Run(force: true); _host.Notify("Thème", "Couleurs appliquées aux intégrations activées."); }),
        };
        if (!vencord) buttons.Add(Buttons.Filled(Icons.OpenNew, "Site de Vencord", () => Launch.Run("https://vencord.dev/download/"), primary: false));
        ButtonsRow(buttons.ToArray());

        Section("Terminal Wenexa");
        Note("Installe un terminal plus joli et plus pratique : police JetBrains Mono Nerd Font, invite Starship aux couleurs du thème, "
             + "fastfetch, suggestions et complétion améliorées dans PowerShell, raccourcis ll / lg / y. Tout est réversible avec le bouton « Désinstaller ».");
        ButtonsRow(
            Buttons.Filled(Icons.Terminal, "Installer le terminal Wenexa", () => _host.Command("terminal.setup")),
            Buttons.Filled(Icons.Terminal, "Terminal déroulant (Win+²)", () => _host.Command("special.toggle term"), primary: false),
            Buttons.Filled(Icons.Delete, "Désinstaller", () => _host.Command("terminal.setup uninstall"), primary: false));
    }

    private void SystemPage()
    {
        var c = App.Config;
        Section("Général");
        Row("Lancer au démarrage de Windows", null, StartupToggle());
        Row("Touche Windows seule ouvre le lanceur", "Sinon le menu Démarrer s'ouvre normalement", Switch(c.Launcher.WinKeyOpens, "launcher.winKeyOpens"));
        Row("Indicateur de volume", "WenexaShell redémarre", Switch(c.Osd, "osd"));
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

    private void About()
    {
        var v = typeof(App).Assembly.GetName().Version;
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
