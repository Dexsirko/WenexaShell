using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui;

/// <summary>
/// Lanceur (touche Windows) : applications, calculatrice, actions avec "&gt;",
/// fonds d'ecran (&gt;wallpaper : carrousel comme Caelestia, images + Wallpaper Engine) et themes (&gt;scheme).
/// </summary>
public sealed class LauncherWindow : PanelWindow
{
    private sealed record Item(string Title, string Subtitle, Func<ImageSource?>? Image, string? Glyph, Action Run, string? Complete = null, string? AppId = null, bool Wide = false, bool Keep = false);

    private readonly ShellHost _host;
    private readonly TextBox _input = new();
    private readonly StackPanel _list = new();
    private readonly TextBlock _hint = Kit.Text("", 12, "OnSurfaceVariant");
    private List<Item> _items = [];
    private int _sel;

    // mode fonds d'ecran (>wallpaper) : carrousel, panneau plus large
    private readonly WallpaperCarousel _carousel = new() { Margin = new Thickness(0, 0, 0, 4) };
    private bool _wallMode;
    private List<WallChoice>? _wallAll;
    private string? _wallCurrent;
    private string? _pendingText;
    private bool _opening;
    private EventHandler? _resizeTick;

    private static Size NormalSize => new(640, 74 + App.Config.Launcher.MaxShown * 58 + 40);

    /// <summary>En mode fonds : presque toute la largeur de l'ecran (max 1240), assez haut pour le carrousel.</summary>
    private Size WallSize
    {
        get
        {
            double w = 1100;
            if (Monitor is { } m && m.Scale > 0)
            {
                var (_, content) = ShellLayout.Compute(App.Config, m.Bounds, m.Scale);
                double r = App.Config.Border.Enabled ? App.Config.Appearance.Rounding : 0;
                w = Math.Clamp(content.Width / m.Scale - 2 * r - 64, 640, 1240);
            }
            return new(w, Math.Max(NormalSize.Height, WallpaperCarousel.PreferredHeight + 130));
        }
    }

    protected override Size PanelSize => _wallMode ? WallSize : NormalSize;

    public LauncherWindow(ShellHost host) : base("bottom")
    {
        _host = host;
        Title = "WenexaShell lanceur";

        _input.BorderThickness = new Thickness(0);
        _input.Background = Brushes.Transparent;
        _input.FontSize = 16;
        _input.VerticalContentAlignment = VerticalAlignment.Center;
        _input.SetResourceReference(ForegroundProperty, "OnSurface");
        _input.SetResourceReference(TextBox.CaretBrushProperty, "Primary");
        _input.SetResourceReference(TextBox.SelectionBrushProperty, "PrimaryContainer");
        _input.TextChanged += (_, _) => Refresh();
        _input.PreviewKeyDown += OnKey;

        var placeholder = Kit.Text("Rechercher une appli, calculer, ou > pour les actions", 15, "Outline");
        placeholder.IsHitTestVisible = false;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Margin = new Thickness(3, 0, 0, 0);
        _input.TextChanged += (_, _) => placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var field = new Grid();
        field.Children.Add(placeholder);
        field.Children.Add(_input);

        var searchRow = new DockPanel { Height = 50 };
        var icon = Kit.Icon(Icons.Search, 22, "Primary");
        icon.Margin = new Thickness(16, 0, 10, 0);
        DockPanel.SetDock(icon, Dock.Left);
        searchRow.Children.Add(icon);
        searchRow.Children.Add(field);
        var search = new Pill { Child = searchRow, Margin = new Thickness(0, 8, 0, 0) };
        search.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");

        _hint.Margin = new Thickness(10, 0, 10, 6);
        var stack = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(search, Dock.Bottom);
        DockPanel.SetDock(_hint, Dock.Bottom);
        DockPanel.SetDock(_list, Dock.Bottom);
        DockPanel.SetDock(_carousel, Dock.Bottom);
        _carousel.Visibility = Visibility.Collapsed;
        _carousel.Activated += ApplyWall;
        _carousel.SelectionChanged += UpdateWallHint;
        stack.Children.Add(search);
        stack.Children.Add(_hint);
        stack.Children.Add(_list);
        stack.Children.Add(_carousel);
        Body.Child = stack;
        Body.Padding = new Thickness(12, 12, 12, 14);
    }

    protected override void OnOpening()
    {
        // le texte (ex. ">fond ") est pose avant que le panneau lise sa taille : il s'ouvre directement a la bonne largeur
        _opening = true;
        StopResize();
        _input.Text = _pendingText ?? "";
        _pendingText = null;
        Refresh();
        // la liste Wallpaper Engine se prepare en arriere-plan (lecture des project.json)
        if (WallpaperEngine.Installed) _ = Task.Run(() => { try { WallpaperEngine.Projects(); } catch { } });
    }

    protected override void OnOpened()
    {
        _opening = false;
        _input.CaretIndex = _input.Text.Length;
        _input.Focus();
        Keyboard.Focus(_input);
    }

    protected override void OnClosing() => StopResize();

    public void OpenWith(Wm.MonitorState mon, string text)
    {
        if (!IsOpen) { _pendingText = text; Open(mon); }
        else _input.Text = text;
        _input.CaretIndex = text.Length;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_wallMode)
        {
            // carrousel : fleches et Entree ; le reste (lettres) sert a chercher par nom
            switch (e.Key)
            {
                case Key.Left: case Key.Up: _carousel.Step(-1); e.Handled = true; return;
                case Key.Right: case Key.Down: _carousel.Step(1); e.Handled = true; return;
                case Key.PageUp: _carousel.Step(-5); e.Handled = true; return;
                case Key.PageDown: _carousel.Step(5); e.Handled = true; return;
                case Key.Tab: e.Handled = true; return;
                case Key.Enter:
                    // applique et garde le lanceur ouvert (jamais de fermeture ici)
                    if (_carousel.Selected is { } w) ApplyWall(w);
                    e.Handled = true; return;
            }
            return;
        }
        switch (e.Key)
        {
            case Key.Down: Select(_sel - 1); e.Handled = true; break;
            case Key.Up: Select(_sel + 1); e.Handled = true; break;
            case Key.Tab:
                if (_items.Count > 0 && _items[_sel].Complete is { } c) { _input.Text = c; _input.CaretIndex = c.Length; }
                e.Handled = true; break;
            case Key.Enter:
                if (_items.Count > 0) RunItem(_items[_sel]);
                e.Handled = true; break;
            case Key.P when (Keyboard.Modifiers & ModifierKeys.Control) != 0:
                TogglePin();
                e.Handled = true; break;
        }
    }

    /// <summary>Epingle ou retire l'appli selectionnee des favoris.</summary>
    private void TogglePin()
    {
        if (_items.Count == 0 || _items[_sel].AppId is not { } id) return;
        int sel = _sel;
        _host.Command("favorite.toggle " + id);
        Refresh();
        Select(sel);
    }

    /// <summary>Lance l'element. Les sous-menus (fonds, themes) et les apercus gardent le lanceur ouvert.</summary>
    private void RunItem(Item it)
    {
        if (!it.Keep) Close(animated: true);
        try { it.Run(); } catch (Exception ex) { Log.Error("Lanceur", ex); }
        if (it.Keep) { _input.Focus(); Keyboard.Focus(_input); }
    }

    private void Goto(string text) { _input.Text = text; _input.CaretIndex = text.Length; }

    private static Item ActionItem(string key, string title, string sub, string glyph, Action run, bool keep = false) => new(title, sub, null, glyph, run, ">" + key + " ", Keep: keep);

    /// <summary>Sous-liste demandee : ">wallpaper", ">fond", ">scheme", ">theme"... renvoie le filtre tape apres.</summary>
    private static bool Sub(string q, string[] names, out string filter)
    {
        foreach (var n in names)
            if (q.StartsWith(">" + n, StringComparison.OrdinalIgnoreCase)) { filter = q[(n.Length + 1)..].Trim(); return true; }
        filter = "";
        return false;
    }

    private static readonly string[] WallpaperWords = ["wallpaper", "fonds", "fond", "wall"];
    private static readonly string[] SchemeWords = ["scheme", "theme", "thème", "couleurs"];

    private List<Item> Actions() =>
    [
        ActionItem("fichiers", "Fichiers", "Gestionnaire de fichiers Wenexa (Win + E)", Icons.Folder, () => _host.Command("files.open")),
        ActionItem("fond", "Fonds d'écran", "Images et Wallpaper Engine, en carrousel (et leurs couleurs)  ·  >fond", Icons.Wallpaper, () => Goto(">fond "), keep: true),
        ActionItem("random", "Fond aléatoire", "Un fond au hasard (dossier d'images et Wallpaper Engine)", Icons.Casino, RandomWall, keep: true),
        ActionItem("theme", "Thème de couleurs", "dynamic, mocha, nord, gruvbox, rosepine, tokyonight  ·  >theme", Icons.Palette, () => Goto(">theme "), keep: true),
        ActionItem("dark", "Mode sombre", "Couleurs sombres", Icons.Dark, () => _host.Command("scheme.mode dark"), keep: true),
        ActionItem("light", "Mode clair", "Couleurs claires", Icons.Light, () => _host.Command("scheme.mode light"), keep: true),
        ActionItem("lock", "Verrouiller", "Verrouille la session", Icons.Lock, () => Launch.Power("lock")),
        ActionItem("sleep", "Mettre en veille", "", Icons.Sleep, () => Launch.Power("sleep")),
        ActionItem("logout", "Se déconnecter", "", Icons.Logout, () => _host.Command("power logout")),
        ActionItem("reboot", "Redémarrer", "", Icons.Restart, () => _host.Command("power reboot")),
        ActionItem("shutdown", "Éteindre", "", Icons.Power, () => _host.Command("power shutdown")),
        ActionItem("settings", "Paramètres de WenexaShell", "Apparence, barre, fenêtres, raccourcis, intégrations", Icons.Tune, () => _host.Command("settings.open")),
        ActionItem("music", "Musique", "Bureau spécial musique (Spotify)", Icons.Music, () => _host.Command("special.toggle music")),
        ActionItem("chat", "Discussion", "Bureau spécial discussion (Discord)", Icons.Forum, () => _host.Command("special.toggle chat")),
        ActionItem("term", "Terminal déroulant", "Terminal qui s'affiche par-dessus (Win+²)", Icons.Terminal, () => _host.Command("special.toggle term")),
        ActionItem("awake", KeepAwake.On ? "Ne plus rester éveillé" : "Rester éveillé", "Empêche la veille et l'extinction de l'écran", Icons.Coffee, () => _host.Command("awake.toggle")),
        ActionItem("config", "Fichier de configuration", Paths.ConfigFile, Icons.Code, () => _host.Command("config.open")),
        ActionItem("reload", "Recharger le shell", "Relit la configuration et redémarre", Icons.Refresh, () => _host.Command("shell.reload")),
        ActionItem("recover", "Rendre toutes les fenêtres", "Si une fenêtre a disparu", Icons.Window, () => _host.Command("shell.recover")),
        ActionItem("quit", "Quitter WenexaShell", "Remet Windows comme avant", Icons.Close, () => _host.Command("shell.quit")),
    ];

    private void Refresh()
    {
        string q = _input.Text;
        var items = new List<Item>();
        int max = App.Config.Launcher.MaxShown;

        if (Sub(q, WallpaperWords, out string f))
        {
            ShowWalls(f);
            return;
        }
        SetWallMode(false);

        if (Sub(q, SchemeWords, out f))
        {
            foreach (var n in Theme.Names.Where(n => f.Length == 0 || n.Contains(f, StringComparison.OrdinalIgnoreCase) || Theme.Label(n).Contains(f, StringComparison.OrdinalIgnoreCase)))
                items.Add(new Item(Theme.Label(n), n == "dynamic" ? "Couleurs tirées du fond d'écran" : "Thème fixe", null, Icons.Palette, () => _host.Command($"scheme.set {n}"), Keep: true));
            _hint.Text = "Thème actuel : " + Theme.Label(App.Config.Appearance.Scheme) + "  ·  Entrée : essayer  ·  Échap : fermer";
        }
        else if (q.StartsWith('>'))
        {
            f = q[1..].Trim();
            foreach (var a in Actions())
            {
                string key = a.Complete![1..].Trim();
                if (f.Length == 0 || Fuzzy.Score(f, key) > 0 || Fuzzy.Score(f, a.Title) > 0) items.Add(a);
            }
            _hint.Text = "Entrée : lancer  ·  Tab : compléter";
        }
        else
        {
            if (Calculator.LooksLikeMath(q) && Calculator.TryEval(q, out double v))
            {
                string res = Calculator.Format(v);
                items.Add(new Item(res, $"{q.TrimStart('=')} =   (Entrée : copier)", null, Icons.Calculate, () => Clipboard.SetText(res)));
            }
            var favs = new HashSet<string>(App.Config.Launcher.Favorites, StringComparer.OrdinalIgnoreCase);
            var apps = _host.Apps.Search(q, App.Config.Launcher.Hidden);
            // sans recherche : les favoris d'abord, dans l'ordre choisi
            if (q.Length == 0)
                apps = App.Config.Launcher.Favorites.Select(_host.Apps.Find).OfType<AppEntry>().Concat(apps.Where(a => !favs.Contains(a.AppId)));
            foreach (var app in apps.Take(max))
            {
                bool fav = favs.Contains(app.AppId);
                items.Add(new Item(app.Name, fav ? "★ Favori" : "Application", () => IconPacks.Find(app.Name, null, app.AppId, AppIndex.ExePath(app.AppId)) ?? ShellIcons.ForApp(app.AppId, 48), null,
                    () => { _host.Apps.Used(app); Launch.AppId(app.AppId); }, AppId: app.AppId));
            }
            _hint.Text = q.Length == 0 ? "Ctrl+P : épingler / désépingler  ·  > actions  ·  >wallpaper fonds d'écran" : "Ctrl+P : épingler aux favoris";
        }

        _items = items.Take(max).ToList();
        _sel = 0;
        Render();
    }

    // ------------------------------------------------------------------ fonds d'ecran (carrousel)

    private void ShowWalls(string filter)
    {
        bool entering = !_wallMode;
        SetWallMode(true);
        _items = [];
        if (entering || _wallAll == null)
        {
            try { _wallAll = WallChoice.All(App.Config.WallpapersDir); }
            catch (Exception ex) { Log.Error("Lanceur : fonds", ex); _wallAll = []; }
            _wallCurrent = WallChoice.CurrentKey();
        }
        var all = _wallAll;
        List<WallChoice> shown;
        int select = 0;
        if (filter.Length == 0)
        {
            shown = all;
            if (_wallCurrent != null)
                select = Math.Max(0, shown.FindIndex(w => string.Equals(w.Key, _wallCurrent, StringComparison.OrdinalIgnoreCase)));
        }
        else
            shown = all.Select(w => (w, s: Fuzzy.Score(filter, w.Title))).Where(x => x.s > 0)
                .OrderByDescending(x => x.s).Select(x => x.w).ToList();

        string title, detail;
        if (all.Count == 0)
        {
            title = "Aucun fond d'écran trouvé";
            detail = $"Ajoute des images dans {App.Config.WallpapersDir}"
                + (WallpaperEngine.Installed ? ". Aucun fond Wallpaper Engine installé non plus (abonne-toi à des fonds sur le Workshop)."
                                             : ", ou installe Wallpaper Engine (Steam) pour tes fonds animés.");
        }
        else
        {
            title = $"Aucun fond ne correspond à « {filter} »";
            detail = "Efface la recherche pour revoir les " + all.Count + " fonds.";
        }
        _carousel.SetItems(shown, select, _wallCurrent, title, detail, animate: entering);
        UpdateWallHint();
    }

    private void UpdateWallHint()
    {
        if (!_wallMode) return;
        if (_carousel.Selected is { } s)
            _hint.Text = $"{_carousel.SelectedIndex + 1} / {_carousel.Count}  ·  {(s.Engine ? "Wallpaper Engine · " + s.KindLabel : "Image")}"
                + "  ·  ← → ou molette : parcourir  ·  tape pour chercher  ·  Entrée : appliquer (le lanceur reste ouvert)  ·  Échap : fermer";
        else
            _hint.Text = "Tape un nom pour chercher  ·  Échap : fermer";
    }

    /// <summary>Applique le fond (image : commande wallpaper.set ; Wallpaper Engine : wallpaper.engine). Le lanceur reste ouvert.</summary>
    private void ApplyWall(WallChoice w)
    {
        try
        {
            _host.Command(w.Command);
            _wallCurrent = w.Key;
            _carousel.MarkCurrent(w.Key);
        }
        catch (Exception ex) { Log.Error("Lanceur : fond", ex); }
        _input.Focus();
        Keyboard.Focus(_input);
    }

    private void RandomWall()
    {
        var all = _wallAll ?? WallChoice.All(App.Config.WallpapersDir);
        var cur = WallChoice.CurrentKey();
        var pool = all.Where(w => !string.Equals(w.Key, cur, StringComparison.OrdinalIgnoreCase)).ToList();
        if (pool.Count == 0) pool = all;
        if (pool.Count == 0) { _host.Command("wallpaper.random"); return; } // le shell affiche « Aucun fond d'écran »
        _host.Command(pool[Random.Shared.Next(pool.Count)].Command);
    }

    private void SetWallMode(bool on)
    {
        if (_wallMode == on) return;
        _wallMode = on;
        _list.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _carousel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) { _wallAll = null; _carousel.Clear(); }
        if (IsOpen && !_opening) AnimateResize();
    }

    /// <summary>Position du panneau (pixels physiques) pour la taille actuelle : meme calcul que PanelWindow.Open (ancre en bas).</summary>
    private Native.RECT TargetRect(Wm.MonitorState mon)
    {
        var (_, content) = ShellLayout.Compute(App.Config, mon.Bounds, mon.Scale);
        double s = mon.Scale, r = App.Config.Border.Enabled ? App.Config.Appearance.Rounding : 0;
        var size = PanelSize;
        int w = (int)Math.Round((size.Width + 2 * r) * s), h = (int)Math.Round(size.Height * s);
        int x = (content.Left + content.Right) / 2 - w / 2, y = content.Bottom - h;
        return new Native.RECT(x, y, x + w, y + h);
    }

    /// <summary>Le panneau s'elargit (ou se resserre) en douceur quand on entre ou sort du mode fonds.</summary>
    private void AnimateResize()
    {
        if (Monitor is not { } mon) return;
        StopResize();
        var to = TargetRect(mon);
        double dur = Motion.Ms(380).TotalMilliseconds;
        if (dur <= 1 || !Native.GetWindowRect(Handle, out var from)) { PlacePx(to); return; }
        var clock = Stopwatch.StartNew();
        _resizeTick = (_, _) =>
        {
            double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / dur), k = Motion.EmphasizedDecel.Ease(t);
            int L(int a, int b) => (int)Math.Round(a + (b - a) * k);
            PlacePx(new Native.RECT(L(from.Left, to.Left), L(from.Top, to.Top), L(from.Right, to.Right), L(from.Bottom, to.Bottom)));
            if (t >= 1) StopResize();
        };
        CompositionTarget.Rendering += _resizeTick;
    }

    private void StopResize()
    {
        if (_resizeTick == null) return;
        CompositionTarget.Rendering -= _resizeTick;
        _resizeTick = null;
    }

    private void Select(int i)
    {
        if (_items.Count == 0) return;
        _sel = (i % _items.Count + _items.Count) % _items.Count;
        Render();
    }

    private void Render()
    {
        _list.Children.Clear();
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            int index = i;
            FrameworkElement visual;
            var img = it.Image?.Invoke();
            if (img != null)
                visual = new Image { Source = img, Width = it.Wide ? 64 : 34, Height = 34, Stretch = Stretch.UniformToFill };
            else
                visual = Kit.Icon(it.Glyph ?? Icons.Apps, 24, i == _sel ? "OnPrimaryContainer" : "Primary");
            visual.Margin = new Thickness(6, 0, 14, 0);
            visual.VerticalAlignment = VerticalAlignment.Center;

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(Kit.Text(it.Title, 15, i == _sel ? "OnPrimaryContainer" : "OnSurface", FontWeights.Medium));
            if (it.Subtitle.Length > 0) texts.Children.Add(Kit.Text(it.Subtitle, 12, i == _sel ? "OnPrimaryContainer" : "OnSurfaceVariant"));

            var row = new DockPanel();
            DockPanel.SetDock(visual, Dock.Left);
            row.Children.Add(visual);
            row.Children.Add(texts);
            var b = new Border { Child = row, CornerRadius = new CornerRadius(16), Padding = new Thickness(6, 8, 6, 8), Margin = new Thickness(0, 1, 0, 1), Cursor = Cursors.Hand };
            b.SetResourceReference(Border.BackgroundProperty, i == _sel ? "PrimaryContainer" : "Surface");
            if (i != _sel) b.Background = Brushes.Transparent;
            b.MouseEnter += (_, _) => { if (_sel != index) { _sel = index; Render(); } };
            b.MouseLeftButtonUp += (_, _) => RunItem(it);
            b.MouseRightButtonUp += (_, _) => { _sel = index; TogglePin(); };
            // les resultats s'affichent de bas en haut, le meilleur pres de la barre de recherche
            _list.Children.Insert(0, b);
        }
    }
}
