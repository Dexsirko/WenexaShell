using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui.Files;

/// <summary>
/// « Fichiers Wenexa » : gestionnaire de fichiers integre au shell, aux couleurs du theme (facon Nautilus + matugen dans Caelestia).
/// Fenetre normale, redimensionnable, geree par le gestionnaire de fenetres (titre « Fichiers – dossier »).
/// </summary>
public sealed partial class FilesWindow : Window
{
    // ------------------------------------------------------------------ API

    private static readonly List<FilesWindow> Instances = new();

    /// <summary>Prefixe du titre (pour les regles du gestionnaire de fenetres).</summary>
    public const string TitlePrefix = "Fichiers – ";

    /// <summary>
    /// Ouvre Fichiers Wenexa : reutilise la derniere fenetre (nouvel onglet si le dossier differe) ou en cree une.
    /// <paramref name="path"/> : dossier, fichier (ouvre son dossier et le selectionne), « wenexa:home », « wenexa:trash », ou null (Accueil).
    /// </summary>
    public static FilesWindow Open(string? path = null, bool newWindow = false)
    {
        if (path != null) path = FileManagerDefault.NormalizeArg(path);
        if (string.IsNullOrWhiteSpace(path)) path = null;
        var w = newWindow ? null : Instances.LastOrDefault(x => x.IsLoaded);
        if (w == null)
        {
            w = new FilesWindow(path ?? Places.HomeUri);
            w.Show();
        }
        else if (path != null) w.OpenLocation(path);
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
        try { Native.ForceForeground(new WindowInteropHelper(w).Handle); } catch { }
        return w;
    }

    /// <summary>
    /// Mode autonome (le shell ne tourne pas) : « WenexaShell.exe msg files.open X » ouvre quand meme Fichiers Wenexa.
    /// A appeler depuis App.OnStartup quand SendToRunning echoue ; renvoie false si la commande n'est pas pour nous.
    /// </summary>
    public static bool TryStandalone(string command)
    {
        var parts = command.Trim().Split(' ', 2);
        if (!parts[0].Equals("files.open", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            App.Config = ShellConfig.Load();
            Theme.Apply(App.Config);
            IconPacks.Current = App.Config.Appearance.IconPack is { Length: > 0 } pack ? pack : null;
        }
        catch (Exception ex) { Log.Error("Fichiers Wenexa autonome : configuration", ex); }
        var w = Open(parts.Length > 1 ? parts[1] : null);
        w.Closed += (_, _) => { if (Instances.Count == 0) Application.Current.Shutdown(); };
        return true;
    }

    // ------------------------------------------------------------------ etat

    private readonly FilesSettings _cfg = FilesSettings.Current;
    private readonly FileCanvas _canvas = new();
    private readonly SlimScroll _canvasScroll;
    private readonly Grid _root = new();
    private readonly Grid _overlay = new();
    private readonly Border _card = new() { CornerRadius = new CornerRadius(22), Margin = new Thickness(0, 0, 10, 10), ClipToBounds = false };
    private readonly Grid _viewHost = new() { ClipToBounds = true };
    private readonly TranslateTransform _viewMove = new();
    private readonly SolidColorBrush _bg = new(), _cardBg = new();
    private IntPtr _hwnd;
    private bool _translucent;

    private FilesWindow(string location)
    {
        Instances.Add(this);
        Title = TitlePrefix + "Accueil";
        Width = Math.Clamp(_cfg.Width, 640, 3000);
        Height = Math.Clamp(_cfg.Height, 420, 2000);
        MinWidth = 560; MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = ShowInTaskbarDefault;
        ResizeMode = ResizeMode.CanResize;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 14;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        SetResourceReference(ForegroundProperty, "OnSurface");
        try
        {
            using var s = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/wenexa.ico")).Stream;
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(s, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        }
        catch { }

        _translucent = _cfg.Translucent && Environment.OSVersion.Version.Build >= 22621;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 48,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = _translucent ? new Thickness(-1) : new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });
        Background = _translucent ? Brushes.Transparent : _bg;
        ApplyPalette(Theme.Current, animate: false);

        _canvasScroll = new SlimScroll(_canvas.Scroller);
        BuildLayout();
        WireCanvas();
        Content = _root;

        Theme.Changed += OnTheme;
        IconPacks.Changed += OnIconPack;
        Closed += OnClosed;
        SourceInitialized += OnSourceInitialized;
        StateChanged += (_, _) => FixMaximized();
        SizeChanged += (_, _) => { FixMaximized(); AdaptSidebar(); };
        Activated += (_, _) => OnActivatedRefresh();
        PreviewKeyDown += OnKeyDown;
        PreviewTextInput += OnTextInput;
        PreviewMouseWheel += OnWheelZoom;
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.XButton1) { e.Handled = true; GoBack(); }
            else if (e.ChangedButton == MouseButton.XButton2) { e.Handled = true; GoForward(); }
        };

        NewTab(location, activate: true);
        BuildSidebar();
        _driveTimer.Tick += (_, _) => RefreshDrivesAsync();
        _driveTimer.Start();
        _trashTimer.Tick += (_, _) => PollTrash();
        _trashTimer.Start();
    }

    /// <summary>Afficher un bouton dans la barre des taches de Windows (faux par defaut, comme les autres fenetres du shell).</summary>
    public static bool ShowInTaskbarDefault { get; set; }

    // ------------------------------------------------------------------ fenetre

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var src = HwndSource.FromHwnd(_hwnd);
        src?.AddHook(WndProc);
        // cadre etendu (acrylique) : Windows dessinerait ses propres boutons fantomes sous les notres -> on retire WS_SYSMENU
        // (l'ancrage aux bords, Win+fleches et le redimensionnement restent natifs)
        const long WS_SYSMENU = 0x00080000;
        Native.SetWindowLongPtr(_hwnd, Native.GWL_STYLE, (IntPtr)(Native.Style(_hwnd) & ~WS_SYSMENU));
        int round = 2; // DWMWCP_ROUND
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        if (_translucent && src?.CompositionTarget != null)
        {
            src.CompositionTarget.BackgroundColor = Colors.Transparent;
            int backdrop = 3; // DWMSBT_TRANSIENTWINDOW (acrylique)
            if (Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, 4) != 0)
            {
                _translucent = false;
                Background = _bg;
            }
        }
        ApplyDwmColors(Theme.Current);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        var r = ShellMenu.HandleMessage(msg, w, l, ref handled);
        return handled ? r : IntPtr.Zero;
    }

    private void ApplyDwmColors(Palette p)
    {
        if (_hwnd == IntPtr.Zero) return;
        int dark = Theme.Dark ? 1 : 0;
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
        var c = p.SurfaceHigh;
        uint border = (uint)(c.R | (c.G << 8) | (c.B << 16));
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_BORDER_COLOR, ref border, 4);
    }

    /// <summary>Avec WindowChrome, une fenetre agrandie deborde de l'ecran : on rentre le contenu.</summary>
    private void FixMaximized()
    {
        if (WindowState != WindowState.Maximized || _hwnd == IntPtr.Zero) { _root.Margin = new Thickness(0); UpdateMaxGlyph(); return; }
        Native.GetWindowRect(_hwnd, out var wr);
        var mon = Native.Monitors().FirstOrDefault(m => m.Handle == Native.MonitorFromWindow(_hwnd, Native.MONITOR_DEFAULTTONEAREST));
        double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (mon.Work.Width > 0)
            _root.Margin = new Thickness(Math.Max(0, mon.Work.Left - wr.Left) / s, Math.Max(0, mon.Work.Top - wr.Top) / s,
                                         Math.Max(0, wr.Right - mon.Work.Right) / s, Math.Max(0, wr.Bottom - mon.Work.Bottom) / s);
        UpdateMaxGlyph();
    }

    private void OnTheme(Palette p)
    {
        ApplyPalette(p, animate: true);
        ApplyDwmColors(p);
    }

    private void OnIconPack() => Dispatcher.BeginInvoke(() => _canvas.RefreshIcons());

    private void ApplyPalette(Palette p, bool animate)
    {
        double a = _translucent ? Math.Clamp(_cfg.Opacity, 0.4, 1) : 1;
        var bg = Color.FromArgb((byte)(255 * a), p.Surface.R, p.Surface.G, p.Surface.B);
        var card = Color.FromArgb((byte)(255 * Math.Min(1, a + 0.08)), p.SurfaceContainer.R, p.SurfaceContainer.G, p.SurfaceContainer.B);
        if (animate && Motion.Scale > 0)
        {
            _bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(bg, Motion.Ms(520)) { EasingFunction = Motion.Standard });
            _cardBg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(card, Motion.Ms(520)) { EasingFunction = Motion.Standard });
        }
        else
        {
            _bg.BeginAnimation(SolidColorBrush.ColorProperty, null);
            _cardBg.BeginAnimation(SolidColorBrush.ColorProperty, null);
            _bg.Color = bg;
            _cardBg.Color = card;
        }
    }

    private void SetTranslucent(bool on)
    {
        _cfg.Translucent = on;
        _cfg.Save();
        Toast(on ? "Fond translucide : rouvrez la fenêtre pour l'appliquer." : "Fond opaque : rouvrez la fenêtre pour l'appliquer.");
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Instances.Remove(this);
        Theme.Changed -= OnTheme;
        IconPacks.Changed -= OnIconPack;
        _driveTimer.Stop();
        _trashTimer.Stop();
        _loadCts?.Cancel();
        _searchCts?.Cancel();
        _watcher?.Dispose();
        FluentMenu.CloseAll();
        if (WindowState == WindowState.Normal) { _cfg.Width = ActualWidth; _cfg.Height = ActualHeight; }
        _cfg.Save();
    }

    // ------------------------------------------------------------------ mise en page

    private readonly StackPanel _tabStrip = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private TextBlock _maxGlyph = null!;
    private readonly ColumnDefinition _sideCol = new() { Width = new GridLength(244) };
    private FrameworkElement _sideHost = null!;

    private void BuildLayout()
    {
        _root.Background = _translucent ? _bg : Brushes.Transparent;
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ---- barre de titre : logo, onglets, boutons de fenetre
        var title = new Grid();
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var sideToggle = ChromeButton(Icons.Sidebar, "Afficher / masquer la barre latérale", ToggleSidebar);
        brand.Children.Add(sideToggle);
        var logo = Kit.Icon(Icons.FolderOpen, 22, "Primary");
        logo.Margin = new Thickness(8, 0, 8, 0);
        brand.Children.Add(logo);
        brand.Children.Add(new TextBlock { Text = "Fichiers", FontSize = 15, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) });
        title.Children.Add(brand);

        var tabsRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 0) };
        tabsRow.Children.Add(_tabStrip);
        var plus = ChromeButton(Icons.Add, "Nouvel onglet (Ctrl+T)", () => NewTab(Current?.Location ?? Places.HomeUri, activate: true));
        plus.VerticalAlignment = VerticalAlignment.Center;
        plus.Margin = new Thickness(4, 0, 0, 4);
        tabsRow.Children.Add(plus);
        var tabsClip = new Border { Child = tabsRow, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Stretch };
        Grid.SetColumn(tabsClip, 1);
        title.Children.Add(tabsClip);

        var wb = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        wb.Children.Add(ChromeButton("\ue931", "Réduire", () => WindowState = WindowState.Minimized));
        var max = ChromeButton("\ue3c6", "Agrandir", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        _maxGlyph = (TextBlock)max.Content;
        wb.Children.Add(max);
        var close = ChromeButton(Icons.Close, "Fermer", Close);
        close.MouseEnter += (_, _) => close.SetResourceReference(BackgroundProperty, "Error");
        close.MouseLeave += (_, _) => close.Background = Brushes.Transparent;
        wb.Children.Add(close);
        Grid.SetColumn(wb, 2);
        title.Children.Add(wb);
        _root.Children.Add(title);

        // ---- corps : barre laterale + carte de contenu
        var body = new Grid();
        body.ColumnDefinitions.Add(_sideCol);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        _sideHost = BuildSidebarHost();
        body.Children.Add(_sideHost);

        _card.Background = _cardBg;
        Grid.SetColumn(_card, 1);
        var dock = new DockPanel();
        var toolbar = BuildToolbar();
        DockPanel.SetDock(toolbar, Dock.Top);
        dock.Children.Add(toolbar);
        var header = BuildListHeader();
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        var status = BuildStatusBar();
        DockPanel.SetDock(status, Dock.Bottom);
        dock.Children.Add(status);

        _viewHost.RenderTransform = _viewMove;
        _viewHost.Children.Add(_canvasScroll);
        _viewHost.Children.Add(_homeScroll);
        _trashBanner.Visibility = Visibility.Collapsed;
        var viewDock = new DockPanel();
        DockPanel.SetDock(_trashBanner, Dock.Top);
        viewDock.Children.Add(_trashBanner);
        viewDock.Children.Add(_viewHost);
        var viewGrid = new Grid { Children = { viewDock, _toastHost } };
        dock.Children.Add(viewGrid);
        _card.Child = dock;
        body.Children.Add(_card);
        _root.Children.Add(body);

        Grid.SetRowSpan(_overlay, 2);
        _root.Children.Add(_overlay);
        if (_cfg.SidebarCollapsed) { _sideCol.Width = new GridLength(0); _sideHost.Visibility = Visibility.Collapsed; _card.Margin = new Thickness(10, 0, 10, 10); }
    }

    private Button ChromeButton(string glyph, string tip, Action click)
    {
        var b = Kit.Ghost(Kit.Icon(glyph, 18, "OnSurfaceVariant"), click, tip, 7);
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        b.Margin = new Thickness(2, 0, 2, 0);
        return b;
    }

    private void UpdateMaxGlyph()
    {
        if (_maxGlyph != null) _maxGlyph.Text = WindowState == WindowState.Maximized ? "\ue3e0" : "\ue3c6";
    }

    private bool _sideAutoHidden;

    private void ToggleSidebar()
    {
        bool hide = _sideHost.Visibility == Visibility.Visible;
        _sideAutoHidden = false;
        _cfg.SidebarCollapsed = hide;
        _cfg.Save();
        SetSidebar(!hide);
    }

    private void SetSidebar(bool show)
    {
        _sideHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _sideCol.Width = new GridLength(show ? 244 : 0);
        _card.Margin = new Thickness(show ? 0 : 10, 0, 10, 10);
    }

    /// <summary>Fenetre etroite (tuilage) : la barre laterale se replie d'elle-meme, et revient quand il y a la place.</summary>
    private void AdaptSidebar()
    {
        if (_sideHost == null || _cfg.SidebarCollapsed) return;
        double w = ActualWidth;
        if (w < 760 && _sideHost.Visibility == Visibility.Visible) { _sideAutoHidden = true; SetSidebar(false); }
        else if (w >= 820 && _sideAutoHidden) { _sideAutoHidden = false; SetSidebar(true); }
    }

    // ------------------------------------------------------------------ dialogues et messages

    private TaskCompletionSource<bool>? _dialog;
    private Action? _dialogOk;

    /// <summary>Petite boite de confirmation aux couleurs du theme (Entree = valider, Echap = annuler).</summary>
    private Task<bool> Confirm(string title, string text, string ok, bool danger = true)
    {
        _dialog?.TrySetResult(false);
        _overlay.Children.Clear();
        var tcs = new TaskCompletionSource<bool>();
        _dialog = tcs;
        var dim = new Border { Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)) };
        var stack = new StackPanel();
        var t = Kit.Text(title, 19, "OnSurface", FontWeights.Medium);
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(0, 0, 0, 10);
        stack.Children.Add(t);
        var d = Kit.Text(text, 13.5, "OnSurfaceVariant");
        d.TextWrapping = TextWrapping.Wrap;
        d.TextTrimming = TextTrimming.None;
        stack.Children.Add(d);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        void Done(bool v) { if (_dialog == tcs) { _dialog = null; _dialogOk = null; _overlay.Children.Clear(); } tcs.TrySetResult(v); }
        var cancel = Buttons.Filled("", "Annuler", () => Done(false), primary: false);
        var okB = Buttons.Filled(danger ? Icons.Delete : Icons.Check, ok, () => Done(true));
        okB.Margin = new Thickness(0);
        if (danger)
        {
            okB.SetResourceReference(BackgroundProperty, "Error");
        }
        buttons.Children.Add(cancel);
        buttons.Children.Add(okB);
        stack.Children.Add(buttons);
        var card = new Border { Child = stack, Padding = new Thickness(24), CornerRadius = new CornerRadius(26), Width = 440, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceContainer");
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Direction = 270, Opacity = 0.35 };
        var scale = new ScaleTransform(0.94, 0.94);
        card.RenderTransformOrigin = new Point(0.5, 0.5);
        card.RenderTransform = scale;
        dim.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == dim) Done(false); };
        _overlay.Children.Add(dim);
        _overlay.Children.Add(card);
        _dialogOk = () => Done(true);
        dim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Kit.Ms(140)));
        card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Kit.Ms(140)));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1, Kit.Ms(260)) { EasingFunction = Motion.EmphasizedDecel });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, Kit.Ms(260)) { EasingFunction = Motion.EmphasizedDecel });
        return tcs.Task;
    }

    private readonly Grid _toastHost = new() { IsHitTestVisible = true, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) };
    private readonly System.Windows.Threading.DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    /// <summary>Message discret en bas de la vue, avec une action facultative (« Annuler »).</summary>
    private void Toast(string text, string? action = null, Action? onAction = null)
    {
        _toastHost.Children.Clear();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var t = Kit.Text(text, 13, "OnSurface");
        t.VerticalAlignment = VerticalAlignment.Center;
        t.MaxWidth = 520;
        row.Children.Add(t);
        if (action != null && onAction != null)
        {
            var b = Kit.Ghost(Kit.Text(action, 13, "Primary", FontWeights.Medium), () => { _toastHost.Children.Clear(); onAction(); }, null, 0);
            b.Padding = new Thickness(12, 4, 12, 4);
            b.Margin = new Thickness(12, 0, -6, 0);
            row.Children.Add(b);
        }
        var pill = new Border { Child = row, CornerRadius = new CornerRadius(18), Padding = new Thickness(18, 9, 18, 9) };
        pill.SetResourceReference(Border.BackgroundProperty, "SurfaceHighest");
        pill.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Direction = 270, Opacity = 0.3 };
        var move = new TranslateTransform(0, 16);
        pill.RenderTransform = move;
        _toastHost.Children.Add(pill);
        pill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Kit.Ms(160)));
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, Kit.Ms(280)) { EasingFunction = Motion.EmphasizedDecel });
        _toastTimer.Stop();
        _toastTimer.Tick -= HideToast;
        _toastTimer.Tick += HideToast;
        _toastTimer.Start();
    }

    private void HideToast(object? s, EventArgs e)
    {
        _toastTimer.Stop();
        if (_toastHost.Children.Count == 0 || _toastHost.IsMouseOver) { if (_toastHost.IsMouseOver) _toastTimer.Start(); return; }
        var el = (FrameworkElement)_toastHost.Children[0];
        var a = new DoubleAnimation(0, Kit.Ms(200));
        a.Completed += (_, _) => { if (_toastHost.Children.Contains(el)) _toastHost.Children.Remove(el); };
        el.BeginAnimation(OpacityProperty, a);
    }
}
