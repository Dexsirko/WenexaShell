using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui.Files;

public sealed partial class FilesWindow
{
    // ------------------------------------------------------------------ onglets

    private sealed class TabState
    {
        public string Location = Places.HomeUri;
        public readonly List<string> Back = new(), Forward = new();
        public readonly Dictionary<string, double> Scrolls = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Selected = new(StringComparer.OrdinalIgnoreCase);
        public string? CursorPath;
        public Border Header = null!;
        public TextBlock Title = null!, Glyph = null!;
        public Button CloseButton = null!;
    }

    private readonly List<TabState> _tabs = new();
    private TabState? Current { get; set; }

    private void NewTab(string location, bool activate)
    {
        var tab = new TabState { Location = location };
        BuildTabHeader(tab);
        int at = Current != null ? _tabs.IndexOf(Current) + 1 : _tabs.Count;
        _tabs.Insert(at, tab);
        _tabStrip.Children.Insert(at, tab.Header);
        tab.Header.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Kit.Ms(180)));
        if (activate) SwitchTab(tab, fresh: true);
        else UpdateTabHeader(tab);
        UpdateTabs();
    }

    private void BuildTabHeader(TabState tab)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tab.Glyph = Kit.Icon(Icons.Folder, 16, "Primary");
        tab.Glyph.Margin = new Thickness(0, 0, 8, 0);
        g.Children.Add(tab.Glyph);
        tab.Title = Kit.Text("", 13, "OnSurface", FontWeights.Medium);
        tab.Title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(tab.Title, 1);
        g.Children.Add(tab.Title);
        tab.CloseButton = Kit.Ghost(Kit.Icon(Icons.Close, 14, "OnSurfaceVariant"), () => CloseTab(tab), "Fermer l'onglet (Ctrl+W)", 3);
        tab.CloseButton.Margin = new Thickness(6, 0, -4, 0);
        Grid.SetColumn(tab.CloseButton, 2);
        g.Children.Add(tab.CloseButton);
        var h = new Border
        {
            Child = g, Padding = new Thickness(12, 7, 10, 9), CornerRadius = new CornerRadius(14, 14, 0, 0),
            MinWidth = 120, MaxWidth = 230, Margin = new Thickness(0, 0, 2, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent,
            AllowDrop = true,
        };
        WindowChrome.SetIsHitTestVisibleInChrome(h, true);
        h.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 1 && Current != tab) SwitchTab(tab, fresh: false); };
        h.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseTab(tab); };
        h.MouseEnter += (_, _) => { if (Current != tab) h.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh"); };
        h.MouseLeave += (_, _) => { if (Current != tab) h.Background = Brushes.Transparent; };
        h.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            FluentMenu.Show(this, e.GetPosition(this),
            [
                new MenuEntry { Glyph = Icons.Add, Label = "Nouvel onglet", Hint = "Ctrl+T", Run = () => NewTab(tab.Location, true) },
                new MenuEntry { Glyph = Icons.Close, Label = "Fermer l'onglet", Hint = "Ctrl+W", Run = () => CloseTab(tab) },
                new MenuEntry { Label = "Fermer les autres onglets", Enabled = _tabs.Count > 1, Run = () => { foreach (var t in _tabs.Where(t => t != tab).ToList()) CloseTab(t); } },
            ]);
        };
        // survoler un onglet pendant un glisser-deposer l'active
        h.DragEnter += (_, _) => { if (Current != tab) SwitchTab(tab, fresh: false); };
        tab.Header = h;
    }

    private void UpdateTabHeader(TabState tab)
    {
        tab.Title.Text = Places.Title(tab.Location);
        tab.Glyph.Text = tab.Location == Places.HomeUri ? Icons.Home : tab.Location == Places.TrashUri ? Icons.Delete : Places.BadgeFor(tab.Location) ?? Icons.Folder;
        tab.Header.ToolTip = tab.Location.StartsWith("wenexa:") ? null : tab.Location;
    }

    private void UpdateTabs()
    {
        foreach (var t in _tabs)
        {
            bool on = t == Current;
            if (on) t.Header.Background = _cardBg; else t.Header.Background = Brushes.Transparent;
            t.Title.SetResourceReference(TextBlock.ForegroundProperty, on ? "OnSurface" : "OnSurfaceVariant");
            t.CloseButton.Visibility = _tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SaveTabState()
    {
        if (Current == null) return;
        Current.Selected = new HashSet<string>(_canvas.Selection.Select(s => s.Path), StringComparer.OrdinalIgnoreCase);
        Current.CursorPath = _canvas.Cursor2?.Path;
        Current.Scrolls[Current.Location] = _canvas.Scroller.VerticalOffset;
    }

    private void SwitchTab(TabState tab, bool fresh)
    {
        SaveTabState();
        Current = tab;
        UpdateTabs();
        ClearSearchBox();
        LoadLocation(0, keepSelection: fresh ? null : tab.Selected, cursor: fresh ? null : tab.CursorPath, restoreScroll: !fresh);
    }

    private void CloseTab(TabState tab)
    {
        if (_tabs.Count <= 1) { Close(); return; }
        int i = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        _tabStrip.Children.Remove(tab.Header);
        if (Current == tab) { Current = null; SwitchTab(_tabs[Math.Min(i, _tabs.Count - 1)], fresh: false); }
        UpdateTabs();
    }

    private void CycleTab(int dir)
    {
        if (_tabs.Count < 2 || Current == null) return;
        int i = (_tabs.IndexOf(Current) + dir + _tabs.Count) % _tabs.Count;
        SwitchTab(_tabs[i], fresh: false);
    }

    /// <summary>Appele par Open() sur une fenetre existante : nouvel onglet, sauf si l'onglet courant y est deja.</summary>
    private void OpenLocation(string path)
    {
        var loc = Resolve(path, out string? select);
        if (loc == null) return;
        if (Current != null && string.Equals(Current.Location, loc, StringComparison.OrdinalIgnoreCase)) { if (select != null) _canvas.SelectPaths([select]); return; }
        var existing = _tabs.FirstOrDefault(t => string.Equals(t.Location, loc, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { SwitchTab(existing, fresh: false); if (select != null) _pendingSelect = [select]; return; }
        NewTab(loc, activate: true);
        if (select != null) _pendingSelect = [select];
    }

    // ------------------------------------------------------------------ navigation

    private bool IsFolderView => Current != null && !Current.Location.StartsWith("wenexa:", StringComparison.Ordinal);
    private string? CurrentFolder => IsFolderView ? Current!.Location : null;

    /// <summary>Transforme une saisie (chemin, variable, shell:, ~, relatif) en emplacement ; null si introuvable.</summary>
    private string? Resolve(string input, out string? selectFile)
    {
        selectFile = null;
        string p = FileManagerDefault.NormalizeArg(Environment.ExpandEnvironmentVariables(input));
        if (p.Length == 0) return null;
        if (p.Equals("wenexa:home", StringComparison.OrdinalIgnoreCase) || p.Equals("accueil", StringComparison.OrdinalIgnoreCase)) return Places.HomeUri;
        if (p.Equals("wenexa:trash", StringComparison.OrdinalIgnoreCase) || p.Equals("shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase) || p.Equals("corbeille", StringComparison.OrdinalIgnoreCase)) return Places.TrashUri;
        if (p == "~" || p.StartsWith("~\\") || p.StartsWith("~/")) p = Path.Combine(Places.Home, p.Length > 2 ? p[2..] : "");
        if (p.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || p.StartsWith("::", StringComparison.Ordinal))
        {
            var real = ShellApi.PathOf(ShellApi.Item(p));
            if (real == null) { FileOps.OpenInExplorer(p); return null; } // dossier virtuel : l'Explorateur s'en charge
            p = real;
        }
        if (p.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) p = Uri.UnescapeDataString(p[8..]).Replace('/', '\\');
        if (!Path.IsPathRooted(p) && CurrentFolder != null) p = Path.Combine(CurrentFolder, p);
        try { p = Path.GetFullPath(p); } catch { return null; }
        if (Directory.Exists(p)) return p.Length > 3 ? Path.TrimEndingDirectorySeparator(p) : p;
        if (File.Exists(p)) { selectFile = p; return Path.GetDirectoryName(p); }
        Toast($"Introuvable : {input}");
        return null;
    }

    private void Navigate(string input, string? select = null)
    {
        if (Current == null) return;
        var loc = Resolve(input, out string? file);
        if (loc == null) return;
        select ??= file;
        SaveTabState();
        if (!string.Equals(loc, Current.Location, StringComparison.OrdinalIgnoreCase))
        {
            Current.Back.Add(Current.Location);
            if (Current.Back.Count > 100) Current.Back.RemoveAt(0);
            Current.Forward.Clear();
            Current.Location = loc;
        }
        ClearSearchBox();
        LoadLocation(+1, keepSelection: select != null ? new HashSet<string>([select], StringComparer.OrdinalIgnoreCase) : null, cursor: select, restoreScroll: false);
    }

    private void GoBack()
    {
        if (Current == null || Current.Back.Count == 0) return;
        SaveTabState();
        string from = Current.Location;
        Current.Forward.Add(from);
        Current.Location = Current.Back[^1];
        Current.Back.RemoveAt(Current.Back.Count - 1);
        ClearSearchBox();
        // on revient sur le dossier d'ou l'on venait, selectionne
        LoadLocation(-1, keepSelection: new HashSet<string>([from], StringComparer.OrdinalIgnoreCase), cursor: from, restoreScroll: true);
    }

    private void GoForward()
    {
        if (Current == null || Current.Forward.Count == 0) return;
        SaveTabState();
        Current.Back.Add(Current.Location);
        Current.Location = Current.Forward[^1];
        Current.Forward.RemoveAt(Current.Forward.Count - 1);
        ClearSearchBox();
        LoadLocation(+1, null, null, restoreScroll: true);
    }

    private void GoUp()
    {
        var f = CurrentFolder;
        if (f == null) { if (Current?.Location == Places.TrashUri) Navigate(Places.HomeUri); return; }
        var parent = Directory.GetParent(Path.TrimEndingDirectorySeparator(f))?.FullName;
        if (parent == null) { Navigate(Places.HomeUri); return; }
        Navigate(parent, select: f);
    }

    // ------------------------------------------------------------------ chargement

    private List<FileItem> _all = new();
    private CancellationTokenSource? _loadCts;
    private FileSystemWatcher? _watcher;
    private readonly System.Windows.Threading.DispatcherTimer _reloadDebounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private List<string>? _pendingSelect;
    private string? _pendingRename;
    private bool _reloadHooked;

    private void LoadLocation(int direction, ICollection<string>? keepSelection, string? cursor, bool restoreScroll)
    {
        if (Current == null) return;
        var tab = Current;
        string loc = tab.Location;
        _loadCts?.Cancel();
        _searchCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        FileIcons.NewGeneration();
        UpdateTabHeader(tab);
        Title = TitlePrefix + Places.Title(loc);
        UpdateNavButtons();
        BuildCrumbs();
        HighlightSidebar();
        StopWatcher();
        double scroll = restoreScroll && tab.Scrolls.TryGetValue(loc, out var s) ? s : 0;

        if (loc == Places.HomeUri)
        {
            ShowHome(direction);
            return;
        }
        ShowCanvas();
        bool trash = loc == Places.TrashUri;
        _trashBanner.Visibility = trash ? Visibility.Visible : Visibility.Collapsed;
        _canvas.Columns = trash ? ColumnSet.Trash : ColumnSet.Folder;
        UpdateHeaderTitles();
        SetStatus("Chargement…", null);
        bool showHidden = _cfg.ShowHidden;
        Task.Run(() => trash ? LoadTrash(cts.Token) : LoadFolder(loc, showHidden, cts.Token), cts.Token).ContinueWith(t =>
        {
            if (cts.IsCancellationRequested || Current != tab || tab.Location != loc) return;
            if (t.IsFaulted)
            {
                var ex = t.Exception?.GetBaseException();
                _all = new();
                _canvas.SetEmptyText(ex is UnauthorizedAccessException ? "Accès refusé à ce dossier" : "Impossible d'ouvrir ce dossier : " + ex?.Message);
                _canvas.SetItems(_all, animate: false);
                UpdateStatus();
                return;
            }
            _all = t.Result;
            ApplyView(animate: true, direction, keepSelection, cursor, previous: null);
            _canvas.Scroller.ScrollToVerticalOffset(scroll);
            if (!trash) StartWatcher(loc);
            if (_pendingSelect != null) { var p = _pendingSelect; _pendingSelect = null; _canvas.SelectPaths(p); }
            if (Keyboard.FocusedElement is not TextBox && IsActive) _canvas.Focus();
            UpdateFreeSpaceAsync(loc);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static List<FileItem> LoadFolder(string path, bool showHidden, CancellationToken ct)
    {
        var list = new List<FileItem>();
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, ReturnSpecialDirectories = false, RecurseSubdirectories = false };
        var dir = new DirectoryInfo(path);
        foreach (var fi in dir.EnumerateFileSystemInfos("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            var a = fi.Attributes;
            if ((a & FileAttributes.Hidden) != 0 && ((a & FileAttributes.System) != 0 || !showHidden)) continue;
            FileItem item;
            try { item = FileItem.From(fi); } catch { continue; }
            item.TypeName = FileOps.TypeName(item.Ext, item.IsDir);
            // dossiers localises (desktop.ini) : meme nom que dans l'Explorateur
            if (item.IsDir && (a & (FileAttributes.ReadOnly | FileAttributes.System)) != 0 && File.Exists(Path.Combine(fi.FullName, "desktop.ini")))
                item.Display = FileOps.DisplayName(fi.FullName) ?? item.Display;
            list.Add(item);
        }
        return list;
    }

    private static List<FileItem> LoadTrash(CancellationToken ct)
    {
        var fr = CultureInfo.GetCultureInfo("fr-FR");
        return RecycleBin.List(ct).Select(e =>
        {
            string ext = e.IsFolder ? "" : Path.GetExtension(e.Name).ToLowerInvariant();
            return new FileItem
            {
                Path = e.PhysicalPath.Length > 0 ? e.PhysicalPath : e.Name, Name = e.Name, Display = e.Name, IsDir = e.IsFolder,
                Size = e.IsFolder ? -1 : e.Size, Modified = e.Deleted, Ext = ext,
                Kind = e.IsFolder ? FileKind.Folder : FileKinds.Of(ext), Location = e.OriginalFolder, Pidl = e.Pidl,
                TypeName = FileOps.TypeName(ext, e.IsFolder),
            };
        }).ToList();
    }

    /// <summary>Filtre (recherche instantanee) + tri, puis affichage.</summary>
    private void ApplyView(bool animate, int direction, ICollection<string>? keepSelection, string? cursor, HashSet<string>? previous)
    {
        IEnumerable<FileItem> src = _recursive && _searchResults != null ? _searchResults : _all;
        string q = _searchBox.Text.Trim();
        if (q.Length > 0 && !(_recursive && _searchResults != null))
        {
            var cmp = CultureInfo.CurrentCulture.CompareInfo;
            src = src.Where(i => cmp.IndexOf(i.Display, q, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
        }
        List<FileItem> view = _recursive && _searchResults != null ? src.ToList() : src.OrderBy(i => i, new FileSorter(_cfg.SortKey, _cfg.SortDesc, _cfg.FoldersFirst)).ToList();
        if (Current?.Location == Places.TrashUri && _cfg.SortKey == SortKey.Name && !_cfg.SortDesc && q.Length == 0)
            view = view.OrderByDescending(i => i.Modified).ToList(); // corbeille : plus recents d'abord
        _canvas.Thumbs = _cfg.Thumbnails;
        _canvas.SystemIcons = _cfg.FileIcons == "system";
        _canvas.SetMode(_cfg.View == "list" ? ViewMode.List : ViewMode.Grid, Math.Clamp(_cfg.IconSize, 32, 192));
        _canvas.SetEmptyText(q.Length > 0 ? $"Aucun élément ne correspond à « {q} »"
            : Current?.Location == Places.TrashUri ? "La corbeille est vide" : "Ce dossier est vide");
        keepSelection ??= animate ? null : _canvas.Selection.Select(s => s.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        cursor ??= animate ? null : _canvas.Cursor2?.Path;
        _canvas.SetItems(view, animate && previous == null, keepSelection, cursor, previous);
        if (_pendingRename != null)
        {
            var it = view.FirstOrDefault(i => string.Equals(i.Path, _pendingRename, StringComparison.OrdinalIgnoreCase));
            if (it != null) { _pendingRename = null; Dispatcher.BeginInvoke(() => _canvas.BeginRename(it), System.Windows.Threading.DispatcherPriority.Loaded); }
        }
        if (animate && direction != 0) SlideIn(direction);
        else if (animate) FadeIn();
        if (cursor != null && _canvas.Cursor2 != null)
            Dispatcher.BeginInvoke(() => { if (_canvas.Cursor2 != null) _canvas.ScrollIntoView(_canvas.IndexOf(_canvas.Cursor2)); }, System.Windows.Threading.DispatcherPriority.Loaded);
        UpdateHeaderSort();
        UpdateStatus();
    }

    private void SlideIn(int direction)
    {
        if (Motion.Scale <= 0) return;
        _viewHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, Kit.Ms(200)));
        _viewMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(direction * 36, 0, Kit.Ms(340)) { EasingFunction = Motion.EmphasizedDecel });
    }

    private void FadeIn()
    {
        if (Motion.Scale <= 0) return;
        _viewHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, Kit.Ms(180)));
    }

    /// <summary>Relit le dossier sans animation (surveillance, operations) en gardant selection et defilement.</summary>
    private void Reload()
    {
        if (Current == null) return;
        var tab = Current;
        string loc = tab.Location;
        if (loc == Places.HomeUri) { BuildHome(); return; }
        if (_recursive && _searchResults != null) return; // les resultats de recherche ne bougent pas tout seuls
        var prev = _all.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool trash = loc == Places.TrashUri, hidden = _cfg.ShowHidden;
        var cts = _loadCts ?? new CancellationTokenSource();
        Task.Run(() => trash ? LoadTrash(cts.Token) : LoadFolder(loc, hidden, cts.Token)).ContinueWith(t =>
        {
            if (t.IsFaulted || cts.IsCancellationRequested || Current != tab || tab.Location != loc) return;
            _all = t.Result;
            ApplyView(animate: false, 0, null, null, prev);
            if (_pendingSelect != null) { var p = _pendingSelect; _pendingSelect = null; _canvas.SelectPaths(p); }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void StartWatcher(string path)
    {
        try
        {
            var w = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = false, InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes,
            };
            FileSystemEventHandler h = (_, _) => Dispatcher.BeginInvoke(() => { _reloadDebounce.Stop(); _reloadDebounce.Start(); });
            w.Created += h; w.Deleted += h; w.Changed += h;
            w.Renamed += (_, _) => Dispatcher.BeginInvoke(() => { _reloadDebounce.Stop(); _reloadDebounce.Start(); });
            w.Error += (_, _) => Dispatcher.BeginInvoke(() => { _reloadDebounce.Stop(); _reloadDebounce.Start(); });
            w.EnableRaisingEvents = true;
            _watcher = w;
            if (!_reloadHooked) { _reloadHooked = true; _reloadDebounce.Tick += (_, _) => { _reloadDebounce.Stop(); Reload(); }; }
        }
        catch (Exception ex) { Log.Info("Surveillance impossible : " + path + " (" + ex.Message + ")"); }
    }

    private void StopWatcher()
    {
        _reloadDebounce.Stop();
        _watcher?.Dispose();
        _watcher = null;
    }

    private void OnActivatedRefresh()
    {
        // le presse-papiers a pu changer ailleurs : on met a jour l'aspect « coupe »
        if (_canvas.CutPaths.Count > 0)
        {
            var (paths, cut) = FileClipboard.Get();
            if (!cut || !paths.Any(_canvas.CutPaths.Contains)) { _canvas.CutPaths.Clear(); _canvas.RefreshTiles(); }
        }
        RefreshDrivesAsync();
    }

    // ------------------------------------------------------------------ recherche

    private readonly TextBox _searchBox = Field.Create("", 200);
    private bool _recursive;
    private List<FileItem>? _searchResults;
    private CancellationTokenSource? _searchCts;
    private readonly System.Windows.Threading.DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(380) };
    private Border _recursiveChip = null!;
    private TextBlock _searchHint = null!;

    private void ClearSearchBox()
    {
        _searchCts?.Cancel();
        _searching = false;
        if (_recursive) { _recursive = false; PaintChip(); }
        _searchResults = null;
        if (_searchBox.Text.Length > 0) { _suppressSearch = true; _searchBox.Text = ""; _suppressSearch = false; }
        _canvas.Columns = Current?.Location == Places.TrashUri ? ColumnSet.Trash : ColumnSet.Folder;
        UpdateHeaderTitles();
    }

    private bool _suppressSearch;

    private void OnSearchChanged()
    {
        if (_suppressSearch) return;
        _searchHint.Visibility = _searchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Current?.Location == Places.HomeUri && _searchBox.Text.Trim().Length > 0)
        {
            // depuis l'Accueil on cherche dans le dossier personnel
            string q = _searchBox.Text;
            _suppressSearch = true;
            Navigate(Places.Home);
            _recursive = true;
            PaintChip();
            _searchBox.Text = q;
            _searchBox.CaretIndex = q.Length;
            _suppressSearch = false;
            _searchHint.Visibility = Visibility.Collapsed;
            _searchDebounce.Stop();
            _searchDebounce.Start();
            return;
        }
        if (_recursive && IsFolderView)
        {
            _searchDebounce.Stop();
            if (_searchBox.Text.Trim().Length == 0) { StopSearch(); ApplyView(false, 0, null, null, null); return; }
            _searchDebounce.Start();
            ApplyViewFilterOnly();
            return;
        }
        ApplyViewFilterOnly();
    }

    private void ApplyViewFilterOnly()
    {
        if (_searchResults != null && !_recursive) _searchResults = null;
        ApplyView(animate: false, 0, null, null, null);
    }

    private void StartSearch()
    {
        _searchDebounce.Stop();
        var baseDir = CurrentFolder;
        string q = _searchBox.Text.Trim();
        _searchCts?.Cancel();
        if (baseDir == null || q.Length == 0) return;
        if (!_recursive) { _recursive = true; PaintChip(); }
        var cts = _searchCts = new CancellationTokenSource();
        var results = new List<FileItem>();
        _searchResults = results;
        _canvas.Columns = ColumnSet.Search;
        UpdateHeaderTitles();
        ApplyView(animate: true, 0, null, null, null);
        _searching = true;
        _searchQuery = q;
        UpdateStatus();
        bool hidden = _cfg.ShowHidden;
        var batch = new List<FileItem>();
        var flush = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        flush.Tick += (_, _) =>
        {
            List<FileItem> add;
            lock (batch) { add = batch.ToList(); batch.Clear(); }
            if (cts.IsCancellationRequested) { flush.Stop(); return; }
            if (add.Count == 0) return;
            results.AddRange(add);
            ApplyView(animate: false, 0, null, null, previous: results.Take(results.Count - add.Count).Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase));
            UpdateStatus();
        };
        flush.Start();
        Task.Run(() =>
        {
            var cmp = CultureInfo.CurrentCulture.CompareInfo;
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, ReturnSpecialDirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | (hidden ? 0 : FileAttributes.Hidden),
            };
            int n = 0;
            foreach (var fi in new DirectoryInfo(baseDir).EnumerateFileSystemInfos("*", opts))
            {
                if (cts.IsCancellationRequested) return;
                if (cmp.IndexOf(fi.Name, q, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) < 0) continue;
                FileItem it;
                try
                {
                    string parent = Path.GetDirectoryName(fi.FullName) ?? "";
                    string rel = Path.GetRelativePath(baseDir, parent);
                    it = FileItem.From(fi, rel == "." ? "(ce dossier)" : rel);
                    it.TypeName = FileOps.TypeName(it.Ext, it.IsDir);
                }
                catch { continue; }
                lock (batch) batch.Add(it);
                if (++n >= 5000) break;
            }
        }, cts.Token).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            flush.Stop();
            if (_searchCts == cts) _searching = false;
            if (cts.IsCancellationRequested && _searchCts != cts) return;
            List<FileItem> add;
            lock (batch) { add = batch.ToList(); batch.Clear(); }
            if (!cts.IsCancellationRequested) results.AddRange(add);
            if (_searchResults == results) ApplyView(animate: false, 0, null, null, results.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase));
            UpdateStatus();
        }));
    }

    private void StopSearch()
    {
        _searchCts?.Cancel();
        _searching = false;
        UpdateStatus();
    }

    private void PaintChip()
    {
        _recursiveChip.SetResourceReference(Border.BackgroundProperty, _recursive ? "PrimaryContainer" : "SurfaceHighest");
        if (_recursiveChip.Child is TextBlock t) t.SetResourceReference(TextBlock.ForegroundProperty, _recursive ? "OnPrimaryContainer" : "OnSurfaceVariant");
    }

    // ------------------------------------------------------------------ barre d'outils

    private Button _back = null!, _fwd = null!, _up = null!, _viewBtn = null!;
    private readonly Border _pathPill = new() { CornerRadius = new CornerRadius(18), Height = 38, Padding = new Thickness(6, 0, 6, 0), Cursor = Cursors.IBeam };
    private readonly StackPanel _crumbs = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _pathBox = Field.Create("", double.NaN);

    private FrameworkElement BuildToolbar()
    {
        var bar = new DockPanel { Margin = new Thickness(10, 10, 10, 6), LastChildFill = true };
        var nav = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _back = ToolButton("\ue5c4", "Précédent (Alt+←)", GoBack);
        _fwd = ToolButton("\ue5c8", "Suivant (Alt+→)", GoForward);
        _up = ToolButton("\ue5d8", "Dossier parent (Alt+↑)", GoUp);
        nav.Children.Add(_back); nav.Children.Add(_fwd); nav.Children.Add(_up);
        nav.Children.Add(ToolButton(Icons.Refresh, "Actualiser (F5)", () => LoadLocation(0, _canvas.Selection.Select(s => s.Path).ToList(), _canvas.Cursor2?.Path, restoreScroll: false)));
        DockPanel.SetDock(nav, Dock.Left);
        bar.Children.Add(nav);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        // recherche
        var searchIcon = Kit.Icon(Icons.Search, 18, "OnSurfaceVariant");
        searchIcon.Margin = new Thickness(12, 0, 4, 0);
        _searchBox.Background = Brushes.Transparent;
        _searchBox.Padding = new Thickness(4, 6, 4, 6);
        _searchBox.Width = 170;
        _searchHint = Kit.Text("Rechercher", 13, "OnSurfaceVariant");
        _searchHint.IsHitTestVisible = false;
        _searchHint.VerticalAlignment = VerticalAlignment.Center;
        _searchHint.Margin = new Thickness(10, 0, 0, 0);
        var sbox = new Grid { Children = { _searchBox, _searchHint } };
        _recursiveChip = new Pill { Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(2, 0, 6, 0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Chercher aussi dans les sous-dossiers (Entrée)" };
        _recursiveChip.Child = Kit.Text("Sous-dossiers", 11.5, "OnSurfaceVariant", FontWeights.Medium);
        _recursiveChip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _recursive = !_recursive;
            PaintChip();
            if (_recursive && _searchBox.Text.Trim().Length > 0) StartSearch();
            else { _searchCts?.Cancel(); _searchResults = null; _canvas.Columns = Current?.Location == Places.TrashUri ? ColumnSet.Trash : ColumnSet.Folder; UpdateHeaderTitles(); ApplyView(false, 0, null, null, null); }
        };
        PaintChip();
        var searchRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { searchIcon, sbox, _recursiveChip } };
        var searchPill = new Border { Child = searchRow, CornerRadius = new CornerRadius(19), Height = 38, Margin = new Thickness(0, 0, 6, 0) };
        searchPill.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        searchPill.MouseLeftButtonDown += (_, _) => _searchBox.Focus();
        _searchBox.TextChanged += (_, _) => OnSearchChanged();
        _searchBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; ClearSearchBox(); ApplyView(false, 0, null, null, null); _canvas.Focus(); }
            else if (e.Key == Key.Enter) { e.Handled = true; if (!_recursive) { _recursive = true; PaintChip(); } StartSearch(); }
            else if (e.Key == Key.Down) { e.Handled = true; _canvas.Focus(); _canvas.HandleKey(Key.Home, ModifierKeys.None); }
        };
        _searchDebounce.Tick += (_, _) => StartSearch();
        right.Children.Add(searchPill);
        _viewBtn = ToolButton(Icons.Grid, "Grille / liste", ToggleView);
        right.Children.Add(_viewBtn);
        Button? sortBtn = null;
        sortBtn = ToolButton("\ue164", "Trier", () => FluentMenu.ShowBelow(sortBtn!, SortMenu(), alignRight: true));
        right.Children.Add(sortBtn);
        Button? more = null;
        more = ToolButton("\ue5d4", "Plus", () => FluentMenu.ShowBelow(more!, MoreMenu(), alignRight: true));
        right.Children.Add(more);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);

        // chemin : fil d'Ariane cliquable, ou saisie (Ctrl+L)
        _pathPill.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        _pathPill.Margin = new Thickness(6, 0, 0, 0);
        _pathBox.Background = Brushes.Transparent;
        _pathBox.Visibility = Visibility.Collapsed;
        _pathBox.VerticalAlignment = VerticalAlignment.Center;
        _pathBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; var t = _pathBox.Text; EndPathEdit(); Navigate(t); }
            else if (e.Key == Key.Escape) { e.Handled = true; EndPathEdit(); }
        };
        _pathBox.LostKeyboardFocus += (_, _) => EndPathEdit();
        var crumbClip = new Border { Child = _crumbs, ClipToBounds = true, Background = Brushes.Transparent };
        var pathGrid = new Grid { Children = { crumbClip, _pathBox } };
        _pathPill.Child = pathGrid;
        _pathPill.MouseLeftButtonUp += (_, e) => { if (!e.Handled && _pathBox.Visibility != Visibility.Visible) BeginPathEdit(); };
        _pathPill.SizeChanged += (_, _) => FitCrumbs();
        bar.Children.Add(_pathPill);
        // fenetre etroite : la recherche se fait plus petite, puis certains boutons disparaissent
        var refresh = (UIElement)nav.Children[3];
        bar.SizeChanged += (_, _) =>
        {
            double w = bar.ActualWidth;
            _searchBox.Width = Math.Clamp(w - 640, 70, 170);
            _recursiveChip.Visibility = w < 620 ? Visibility.Collapsed : Visibility.Visible;
            refresh.Visibility = w < 520 ? Visibility.Collapsed : Visibility.Visible;
            sortBtn!.Visibility = w < 470 ? Visibility.Collapsed : Visibility.Visible;
        };
        return bar;
    }

    private Button ToolButton(string glyph, string tip, Action click)
    {
        var b = Kit.Ghost(Kit.Icon(glyph, 20, "OnSurface"), click, tip, 8);
        b.Margin = new Thickness(1, 0, 1, 0);
        return b;
    }

    private void UpdateNavButtons()
    {
        if (Current == null) return;
        void En(Button b, bool on) { b.IsEnabled = on; b.Opacity = on ? 1 : 0.35; }
        En(_back, Current.Back.Count > 0);
        En(_fwd, Current.Forward.Count > 0);
        En(_up, Current.Location != Places.HomeUri);
        ((TextBlock)_viewBtn.Content).Text = _cfg.View == "list" ? Icons.Grid : "\ue8ef";
    }

    private void BeginPathEdit()
    {
        if (Current == null) return;
        _pathBox.Text = IsFolderView ? Current.Location : "";
        _pathBox.Visibility = Visibility.Visible;
        _crumbs.Visibility = Visibility.Hidden;
        _pathBox.Focus();
        _pathBox.SelectAll();
    }

    private void EndPathEdit()
    {
        if (_pathBox.Visibility != Visibility.Visible) return;
        _pathBox.Visibility = Visibility.Collapsed;
        _crumbs.Visibility = Visibility.Visible;
        if (_pathBox.IsKeyboardFocusWithin) _canvas.Focus();
    }

    private readonly List<(string Label, string Path)> _hiddenCrumbs = new();

    private void BuildCrumbs()
    {
        _crumbs.Children.Clear();
        _hiddenCrumbs.Clear();
        if (Current == null) return;
        string loc = Current.Location;
        if (loc == Places.HomeUri || loc == Places.TrashUri)
        {
            _crumbs.Children.Add(Crumb(loc == Places.HomeUri ? Icons.Home : Icons.Delete, Places.Title(loc), loc, last: true));
            return;
        }
        var parts = new List<(string? Glyph, string Label, string Path)>();
        string home = Path.TrimEndingDirectorySeparator(Places.Home);
        string rest;
        if (loc.StartsWith(home, StringComparison.OrdinalIgnoreCase) && (loc.Length == home.Length || loc[home.Length] == '\\'))
        {
            parts.Add((Icons.Person, Path.GetFileName(home), home));
            rest = loc[home.Length..].Trim('\\');
            string acc = home;
            foreach (var seg in rest.Split('\\', StringSplitOptions.RemoveEmptyEntries)) { acc = Path.Combine(acc, seg); parts.Add((null, Places.Title(acc) is var t && t != seg && parts.Count == 1 ? t : seg, acc)); }
        }
        else
        {
            var root = Path.GetPathRoot(loc) ?? loc;
            parts.Add((Icons.Storage, root.StartsWith(@"\\") ? root.TrimEnd('\\') : Places.DriveLabel(root), root));
            string acc = root;
            foreach (var seg in loc[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries)) { acc = Path.Combine(acc, seg); parts.Add((null, seg, acc)); }
        }
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                var chev = Kit.Icon("\ue5cc", 16, "OnSurfaceVariant");
                chev.Margin = new Thickness(0, 0, 0, 0);
                _crumbs.Children.Add(chev);
            }
            _crumbs.Children.Add(Crumb(parts[i].Glyph, parts[i].Label, parts[i].Path, i == parts.Count - 1));
        }
        Dispatcher.BeginInvoke(FitCrumbs, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private Border Crumb(string? glyph, string label, string path, bool last)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != null) { var g = Kit.Icon(glyph, 16, last ? "Primary" : "OnSurfaceVariant"); g.Margin = new Thickness(0, 0, 6, 0); row.Children.Add(g); }
        var t = Kit.Text(label, 13.5, last ? "OnSurface" : "OnSurfaceVariant", last ? FontWeights.Medium : FontWeights.Normal);
        t.MaxWidth = 220;
        row.Children.Add(t);
        var b = new Pill { Child = row, Padding = new Thickness(10, 5, 10, 5), Cursor = Cursors.Hand, Background = Brushes.Transparent, Tag = path, AllowDrop = !path.StartsWith("wenexa:") };
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "SurfaceHighest");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (!last) Navigate(path); };
        b.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; NewTab(path, activate: false); } };
        b.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (path.StartsWith("wenexa:")) return;
            FluentMenu.Show(this, e.GetPosition(this),
            [
                new MenuEntry { Glyph = Icons.OpenNew, Label = "Ouvrir dans un nouvel onglet", Run = () => NewTab(path, activate: true) },
                new MenuEntry { Glyph = "\ue14d", Label = "Copier le chemin", Run = () => CopyText(path) },
                new MenuEntry { Glyph = Icons.Terminal, Label = "Ouvrir dans le terminal", Run = () => FileOps.OpenTerminal(path) },
                new MenuEntry { Glyph = Icons.Info, Label = "Propriétés", Run = () => FileOps.Properties(_hwnd, [path]) },
            ]);
        };
        if (b.AllowDrop) AttachDropTarget(b, () => path);
        return b;
    }

    /// <summary>Si le fil d'Ariane deborde, les premiers dossiers passent dans un bouton « … ».</summary>
    private void FitCrumbs()
    {
        double avail = _pathPill.ActualWidth - 20;
        if (avail <= 0 || _crumbs.Children.Count < 3) return;
        _crumbs.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (_crumbs.DesiredSize.Width <= avail) return;
        // on retire crumb + chevron depuis le debut, en gardant toujours le dernier
        var more = new Pill { Padding = new Thickness(10, 5, 10, 5), Cursor = Cursors.Hand, Background = Brushes.Transparent, Child = Kit.Text("…", 14, "OnSurfaceVariant", FontWeights.Bold) };
        while (_crumbs.Children.Count > 2)
        {
            _crumbs.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (_crumbs.DesiredSize.Width + 40 <= avail) break;
            var first = _crumbs.Children[0];
            if (first is Border { Tag: string p } c && c.Child is StackPanel sp && sp.Children.OfType<TextBlock>().LastOrDefault() is { } lt)
                _hiddenCrumbs.Add((lt.Text, p));
            _crumbs.Children.RemoveAt(0);
            if (_crumbs.Children.Count > 1 && _crumbs.Children[0] is TextBlock) _crumbs.Children.RemoveAt(0); // chevron
        }
        if (_hiddenCrumbs.Count == 0) return;
        more.MouseEnter += (_, _) => more.SetResourceReference(Border.BackgroundProperty, "SurfaceHighest");
        more.MouseLeave += (_, _) => more.Background = Brushes.Transparent;
        more.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            FluentMenu.ShowBelow(more, _hiddenCrumbs.AsEnumerable().Reverse().Select(h => new MenuEntry { Glyph = Icons.Folder, Label = h.Label, Run = () => Navigate(h.Path) }).ToList());
        };
        var chev = Kit.Icon("\ue5cc", 16, "OnSurfaceVariant");
        _crumbs.Children.Insert(0, chev);
        _crumbs.Children.Insert(0, more);
    }

    // ------------------------------------------------------------------ en-tete de la liste

    private readonly Grid _header = new() { Height = 30, Margin = new Thickness(12 + FileCanvas.RowPadL, 0, 18, 0) };
    private readonly TextBlock[] _headerText = new TextBlock[4];
    private readonly TextBlock[] _headerArrow = new TextBlock[4];

    private FrameworkElement BuildListHeader()
    {
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(FileCanvas.IconCol) });
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(FileCanvas.C2W) });
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(FileCanvas.C3W) });
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(FileCanvas.C4W) });
        SortKey[] keys = [SortKey.Name, SortKey.Modified, SortKey.Type, SortKey.Size];
        for (int i = 0; i < 4; i++)
        {
            var key = keys[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = i == 3 ? HorizontalAlignment.Right : HorizontalAlignment.Left };
            _headerText[i] = Kit.Text("", 12, "OnSurfaceVariant", FontWeights.Medium);
            _headerArrow[i] = Kit.Icon(Icons.South, 14, "Primary");
            _headerArrow[i].Margin = new Thickness(4, 0, 0, 0);
            row.Children.Add(_headerText[i]);
            row.Children.Add(_headerArrow[i]);
            var cell = new Border { Child = row, Background = Brushes.Transparent, Cursor = Cursors.Hand, Padding = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            cell.MouseLeftButtonUp += (_, _) => SetSort(key, toggle: true);
            Grid.SetColumn(cell, i + 1);
            if (i == 0) { Grid.SetColumn(cell, 0); Grid.SetColumnSpan(cell, 2); cell.Padding = new Thickness(FileCanvas.IconCol, 0, 12, 0); }
            _header.Children.Add(cell);
        }
        _canvas.LayoutColumnsChanged += UpdateHeaderColumns;
        UpdateHeaderTitles();
        return _header;
    }

    private void UpdateHeaderTitles()
    {
        var cols = _canvas.Columns;
        _headerText[0].Text = "Nom";
        _headerText[1].Text = cols == ColumnSet.Trash ? "Supprimé le" : "Modifié";
        _headerText[2].Text = cols == ColumnSet.Folder ? "Type" : cols == ColumnSet.Trash ? "Emplacement d'origine" : "Emplacement";
        _headerText[3].Text = "Taille";
        UpdateHeaderColumns();
    }

    private void UpdateHeaderColumns()
    {
        bool list = _cfg.View == "list" && Current?.Location != Places.HomeUri;
        _header.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        _header.ColumnDefinitions[2].Width = new GridLength(_canvas.ShowC2 ? FileCanvas.C2W : 0);
        _header.ColumnDefinitions[3].Width = new GridLength(_canvas.ShowC3 ? FileCanvas.C3W : 0);
        _header.ColumnDefinitions[4].Width = new GridLength(_canvas.ShowC4 ? FileCanvas.C4W : 0);
    }

    private void UpdateHeaderSort()
    {
        SortKey[] keys = [SortKey.Name, SortKey.Modified, SortKey.Type, SortKey.Size];
        for (int i = 0; i < 4; i++)
        {
            bool on = keys[i] == _cfg.SortKey;
            _headerArrow[i].Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            _headerArrow[i].Text = _cfg.SortDesc ? Icons.South : Icons.North;
            _headerText[i].SetResourceReference(TextBlock.ForegroundProperty, on ? "Primary" : "OnSurfaceVariant");
        }
        UpdateHeaderColumns();
    }

    // ------------------------------------------------------------------ barre d'etat

    private readonly TextBlock _statusLeft = Kit.Text("", 12.5, "OnSurfaceVariant");
    private readonly TextBlock _statusRight = Kit.Text("", 12.5, "OnSurfaceVariant");
    private Button _statusAction = null!;
    private bool _searching;
    private string _searchQuery = "";
    private string _freeText = "";

    private FrameworkElement BuildStatusBar()
    {
        var dock = new DockPanel { Margin = new Thickness(20, 4, 16, 10), Height = 24 };
        var action = Kit.Ghost(Kit.Text("", 12.5, "Primary", FontWeights.Medium), () => _statusCallback?.Invoke(), null, 0);
        action.Padding = new Thickness(10, 2, 10, 2);
        action.Visibility = Visibility.Collapsed;
        _statusAction = action;
        DockPanel.SetDock(_statusRight, Dock.Right);
        DockPanel.SetDock(action, Dock.Right);
        _statusRight.VerticalAlignment = _statusLeft.VerticalAlignment = VerticalAlignment.Center;
        dock.Children.Add(_statusRight);
        dock.Children.Add(action);
        dock.Children.Add(_statusLeft);
        _canvas.SelectionChanged += UpdateStatus;
        return dock;
    }

    private Action? _statusCallback;

    private void SetStatus(string text, (string Label, Action Run)? action)
    {
        _statusLeft.Text = text;
        _statusCallback = action?.Run;
        _statusAction.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
        if (action != null) ((TextBlock)_statusAction.Content).Text = action.Value.Label;
    }

    private void UpdateStatus()
    {
        if (Current?.Location == Places.HomeUri) { SetStatus("", null); _statusRight.Text = ""; return; }
        int n = _canvas.Items.Count;
        if (_searching)
        {
            SetStatus($"Recherche de « {_searchQuery} »… {n} résultat{(n > 1 ? "s" : "")}", ("Arrêter", StopSearch));
            return;
        }
        var sel = _canvas.Selection;
        string s = n == 0 ? "Aucun élément" : $"{n} élément{(n > 1 ? "s" : "")}";
        if (_searchResults != null) s = $"{n} résultat{(n > 1 ? "s" : "")}";
        if (sel.Count > 0)
        {
            long size = sel.Where(i => !i.IsDir && i.Size > 0).Sum(i => i.Size);
            int dirs = sel.Count(i => i.IsDir);
            s += $"  ·  {sel.Count} sélectionné{(sel.Count > 1 ? "s" : "")}";
            if (size > 0) s += $" ({FileOps.HumanSize(size)}{(dirs > 0 ? " + " + dirs + " dossier" + (dirs > 1 ? "s" : "") : "")})";
        }
        SetStatus(s, null);
        _statusRight.Text = Current?.Location == Places.TrashUri ? "" : _freeText;
    }

    private void UpdateFreeSpaceAsync(string loc)
    {
        Task.Run(() =>
        {
            try
            {
                var root = Path.GetPathRoot(loc);
                if (root == null) return "";
                var d = new DriveInfo(root);
                return d.IsReady ? $"{FileOps.HumanSize(d.AvailableFreeSpace)} libres sur {FileOps.HumanSize(d.TotalSize)}" : "";
            }
            catch { return ""; }
        }).ContinueWith(t => { _freeText = t.Result; if (Current?.Location == loc) UpdateStatus(); }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ------------------------------------------------------------------ affichage et tri

    private void ToggleView() => SetView(_cfg.View == "list" ? "grid" : "list");

    private void SetView(string view)
    {
        _cfg.View = view;
        _cfg.Save();
        UpdateNavButtons();
        UpdateHeaderColumns();
        if (Current?.Location == Places.HomeUri) return;
        ApplyView(animate: false, 0, null, null, null);
        FadeIn();
    }

    private void SetSort(SortKey key, bool toggle)
    {
        string k = key switch { SortKey.Modified => "modified", SortKey.Size => "size", SortKey.Type => "type", _ => "name" };
        if (toggle && _cfg.Sort == k) _cfg.SortDesc = !_cfg.SortDesc;
        else if (_cfg.Sort != k) { _cfg.Sort = k; _cfg.SortDesc = key is SortKey.Modified or SortKey.Size; }
        _cfg.Save();
        ApplyView(animate: false, 0, null, null, null);
    }

    private void Zoom(int dir)
    {
        int[] sizes = [32, 48, 64, 96, 128, 160];
        if (_cfg.View == "list") { if (dir > 0) SetView("grid"); return; }
        int i = Array.IndexOf(sizes, sizes.OrderBy(s => Math.Abs(s - _cfg.IconSize)).First());
        int j = Math.Clamp(i + dir, -1, sizes.Length - 1);
        if (j < 0) { SetView("list"); return; }
        if (sizes[j] == _cfg.IconSize) return;
        _cfg.IconSize = sizes[j];
        _cfg.Save();
        ApplyView(animate: false, 0, null, null, null);
    }

    private void OnWheelZoom(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || !_canvasScroll.IsMouseOver || Current?.Location == Places.HomeUri) return;
        e.Handled = true;
        Zoom(e.Delta > 0 ? 1 : -1);
    }
}
