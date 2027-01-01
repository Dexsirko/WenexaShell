using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui.Files;

public sealed partial class FilesWindow
{
    private readonly StackPanel _side = new() { Margin = new Thickness(10, 2, 8, 12) };
    private readonly List<(string Location, Border Row, TextBlock Icon, TextBlock Label)> _sideRows = new();
    private readonly System.Windows.Threading.DispatcherTimer _driveTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly System.Windows.Threading.DispatcherTimer _trashTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private List<DriveEntry> _drives = new();
    private long _trashCount = -2;
    private TextBlock? _trashBadge;

    private sealed record DriveEntry(string Root, string Label, DriveType Type, long Total, long Free, bool Ready);

    private FrameworkElement BuildSidebarHost()
    {
        var sv = new ScrollViewer { Content = _side, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        return new SlimScroll(sv);
    }

    private void BuildSidebar()
    {
        _side.Children.Clear();
        _sideRows.Clear();
        SideRow(Icons.Home, "Accueil", Places.HomeUri);
        SideRow(Icons.Person, "Dossier personnel", Places.Home);
        foreach (var (g, label, path) in Places.UserFolders())
            if (Directory.Exists(path)) SideRow(g, label, path);

        SideHeader("Lecteurs");
        if (_drives.Count == 0) RefreshDrivesAsync();
        foreach (var d in _drives) DriveRow(d);

        SideHeader("Épinglés");
        if (_cfg.Pinned.Count == 0)
        {
            var hint = Kit.Text("Glissez un dossier ici ou faites un clic droit → Épingler", 12, "OnSurfaceVariant");
            hint.TextWrapping = TextWrapping.Wrap;
            hint.TextTrimming = TextTrimming.None;
            var box = new Border { Child = hint, Padding = new Thickness(14, 6, 10, 8), CornerRadius = new CornerRadius(14), Background = Brushes.Transparent };
            AttachPinDrop(box);
            _side.Children.Add(box);
        }
        foreach (var p in _cfg.Pinned.ToList())
        {
            string label = Path.GetFileName(Path.TrimEndingDirectorySeparator(p)) is { Length: > 0 } n ? n : p;
            var row = SideRow(Directory.Exists(p) ? Places.BadgeFor(p) ?? Icons.Folder : "\ue000", label, p, pinned: true);
            row.ToolTip = p;
        }

        var sep = new Border { Height = 1, Margin = new Thickness(14, 10, 14, 8) };
        sep.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        _side.Children.Add(sep);
        var trash = SideRow(Icons.Delete, "Corbeille", Places.TrashUri);
        _trashBadge = Kit.Text("", 11.5, "OnSurfaceVariant");
        _trashBadge.VerticalAlignment = VerticalAlignment.Center;
        if (trash.Child is DockPanel dp) { DockPanel.SetDock(_trashBadge, Dock.Right); dp.Children.Insert(0, _trashBadge); }
        RefreshTrashCount();
        HighlightSidebar();
    }

    private void SideHeader(string text)
    {
        var t = Kit.Text(text, 12, "Primary", FontWeights.SemiBold);
        t.Margin = new Thickness(16, 14, 0, 6);
        if (text == "Épinglés")
        {
            var b = new Border { Child = t, Background = Brushes.Transparent, CornerRadius = new CornerRadius(10) };
            AttachPinDrop(b);
            _side.Children.Add(b);
            return;
        }
        _side.Children.Add(t);
    }

    private Border SideRow(string glyph, string label, string location, bool pinned = false)
    {
        var dock = new DockPanel { LastChildFill = true };
        var ic = Kit.Icon(glyph, 20, "OnSurfaceVariant");
        ic.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(ic, Dock.Left);
        dock.Children.Add(ic);
        var t = Kit.Text(label, 13.5, "OnSurface");
        t.VerticalAlignment = VerticalAlignment.Center;
        dock.Children.Add(t);
        var row = new Pill { Child = dock, Padding = new Thickness(14, 8, 12, 8), Margin = new Thickness(0, 1, 0, 1), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        WireSideRow(row, location, pinned);
        _sideRows.Add((location, row, ic, t));
        _side.Children.Add(row);
        return row;
    }

    private void DriveRow(DriveEntry d)
    {
        var stack = new StackPanel();
        var top = new DockPanel();
        string glyph = d.Type switch { DriveType.Removable => "\ue1e0", DriveType.Network => "\ueb2f", DriveType.CDRom => "\ue019", _ => Icons.Storage };
        var ic = Kit.Icon(glyph, 20, "OnSurfaceVariant");
        ic.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(ic, Dock.Left);
        top.Children.Add(ic);
        var t = Kit.Text(d.Label, 13.5, "OnSurface");
        t.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(t);
        stack.Children.Add(top);
        TextBlock? free = null;
        if (d.Ready && d.Total > 0)
        {
            double used = 1 - d.Free / (double)d.Total;
            var track = new Grid { Height = 4, Margin = new Thickness(32, 6, 4, 3) };
            var back = new Border { CornerRadius = new CornerRadius(2) };
            back.SetResourceReference(Border.BackgroundProperty, "SurfaceHighest");
            var fill = new Border { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
            fill.SetResourceReference(Border.BackgroundProperty, used > 0.9 ? "Error" : "Primary");
            track.Children.Add(back);
            track.Children.Add(fill);
            track.SizeChanged += (_, _) => fill.Width = Math.Max(4, track.ActualWidth * used);
            stack.Children.Add(track);
            free = Kit.Text($"{FileOps.HumanSize(d.Free)} libres sur {FileOps.HumanSize(d.Total)}", 11, "OnSurfaceVariant");
            free.Margin = new Thickness(32, 0, 0, 0);
            stack.Children.Add(free);
        }
        var row = new Border { Child = stack, Padding = new Thickness(14, 8, 12, 8), Margin = new Thickness(0, 1, 0, 1), Cursor = Cursors.Hand, Background = Brushes.Transparent, CornerRadius = new CornerRadius(18) };
        row.ToolTip = d.Root;
        WireSideRow(row, d.Root, pinned: false, drive: true);
        _sideRows.Add((d.Root, row, ic, t));
        _side.Children.Add(row);
    }

    private void WireSideRow(Border row, string location, bool pinned, bool drive = false)
    {
        row.MouseEnter += (_, _) => { if (!IsActiveRow(location)) row.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh"); };
        row.MouseLeave += (_, _) => { if (!IsActiveRow(location)) row.Background = Brushes.Transparent; };
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; Navigate(location); };
        row.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; NewTab(location, activate: false); } };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var m = new List<MenuEntry>
            {
                new() { Glyph = Icons.FolderOpen, Label = "Ouvrir", Run = () => Navigate(location) },
                new() { Glyph = "\ue8d8", Label = "Ouvrir dans un nouvel onglet", Run = () => NewTab(location, activate: true) },
            };
            if (location == Places.TrashUri)
            {
                m.Add(MenuEntry.Separator);
                m.Add(new() { Glyph = "\ue92b", Label = "Vider la corbeille", Danger = true, Enabled = _trashCount != 0, Run = EmptyTrash });
            }
            else if (!location.StartsWith("wenexa:"))
            {
                m.Add(new() { Glyph = Icons.Terminal, Label = "Ouvrir dans le terminal", Run = () => FileOps.OpenTerminal(location) });
                m.Add(MenuEntry.Separator);
                if (pinned || !drive) m.Add(new() { Glyph = Icons.Pin, Label = IsPinned(location) ? "Retirer de la barre latérale" : "Épingler", Run = () => TogglePin(location) });
                m.Add(new() { Glyph = Icons.Code, Label = "Copier le chemin", Run = () => CopyText(location) });
                m.Add(new() { Glyph = Icons.Info, Label = "Propriétés", Run = () => FileOps.Properties(_hwnd, [location]) });
            }
            FluentMenu.Show(this, e.GetPosition(this), m);
        };
        if (location != Places.HomeUri) AttachDropTarget(row, () => location);
    }

    private void AttachPinDrop(Border b)
    {
        b.AllowDrop = true;
        b.DragOver += (_, e) =>
        {
            e.Handled = true;
            var p = DroppedPaths(e.Data);
            e.Effects = p != null && p.Any(Directory.Exists) ? DragDropEffects.Link : DragDropEffects.None;
        };
        b.Drop += (_, e) =>
        {
            e.Handled = true;
            var p = DroppedPaths(e.Data);
            if (p == null) return;
            foreach (var d in p.Where(Directory.Exists)) if (!IsPinned(d)) _cfg.Pinned.Add(d);
            _cfg.Save();
            foreach (var w in Instances) w.BuildSidebar();
        };
    }

    private bool IsActiveRow(string location) => Current != null && string.Equals(Current.Location, location, StringComparison.OrdinalIgnoreCase);

    private void HighlightSidebar()
    {
        foreach (var (loc, row, ic, t) in _sideRows)
        {
            bool on = IsActiveRow(loc);
            if (on) row.SetResourceReference(Border.BackgroundProperty, "PrimaryContainer");
            else row.Background = Brushes.Transparent;
            ic.SetResourceReference(TextBlock.ForegroundProperty, on ? "OnPrimaryContainer" : "OnSurfaceVariant");
            t.SetResourceReference(TextBlock.ForegroundProperty, on ? "OnPrimaryContainer" : "OnSurface");
            t.FontWeight = on ? FontWeights.Medium : FontWeights.Normal;
        }
    }

    private bool _drivesLoading;

    private void RefreshDrivesAsync()
    {
        if (_drivesLoading) return;
        _drivesLoading = true;
        Task.Run(() =>
        {
            var list = new List<DriveEntry>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    // les lecteurs reseau deconnectes peuvent bloquer : on les interroge a part, avec un delai
                    var probe = Task.Run(() => d.IsReady ? (d.TotalSize, d.AvailableFreeSpace, true) : (0L, 0L, false));
                    var (total, free, ready) = probe.Wait(d.DriveType == DriveType.Network ? 800 : 2500) ? probe.Result : (0L, 0L, false);
                    if (!ready && d.DriveType is DriveType.CDRom or DriveType.Removable) continue; // lecteur vide
                    list.Add(new DriveEntry(d.Name, Places.DriveLabel(d.Name), d.DriveType, total, free, ready));
                }
                catch { }
            }
            return list;
        }).ContinueWith(t =>
        {
            _drivesLoading = false;
            if (t.IsFaulted) return;
            var fresh = t.Result;
            bool changed = fresh.Count != _drives.Count || fresh.Zip(_drives).Any(p => p.First.Root != p.Second.Root || Math.Abs(p.First.Free - p.Second.Free) > 64L * 1024 * 1024 || p.First.Label != p.Second.Label);
            _drives = fresh;
            if (changed) { BuildSidebar(); if (Current?.Location == Places.HomeUri) BuildHome(); }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void PollTrash()
    {
        if (!IsVisible || !IsActive && !InTrash) return;
        RefreshTrashCount();
    }

    private void RefreshTrashCount()
    {
        Task.Run(RecycleBin.Query).ContinueWith(t =>
        {
            if (t.IsFaulted) return;
            long c = t.Result.Count;
            bool changed = c != _trashCount;
            bool first = _trashCount == -2;
            _trashCount = c;
            if (_trashBadge != null) _trashBadge.Text = c > 0 ? c.ToString(CultureInfo.CurrentCulture) : "";
            if (changed && !first && InTrash) Reload();
            _trashEmpty.IsEnabled = c != 0;
            _trashEmpty.Opacity = c != 0 ? 1 : 0.4;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ------------------------------------------------------------------ bandeau de la corbeille

    private Border? _trashBannerCache;
    private Button _trashEmpty = null!;
    private Border _trashBanner => _trashBannerCache ??= BuildTrashBanner();

    private Border BuildTrashBanner()
    {
        var dock = new DockPanel();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var restore = Buttons.Filled("\ue938", "Tout restaurer", RestoreAll, primary: false);
        _trashEmpty = Buttons.Filled("\ue92b", "Vider la corbeille", EmptyTrash);
        _trashEmpty.SetResourceReference(BackgroundProperty, "Error");
        _trashEmpty.Margin = new Thickness(0);
        row.Children.Add(restore);
        row.Children.Add(_trashEmpty);
        DockPanel.SetDock(row, Dock.Right);
        dock.Children.Add(row);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Kit.Text("Corbeille", 15, "OnSurface", FontWeights.Medium));
        text.Children.Add(Kit.Text("Les éléments peuvent être restaurés à leur emplacement d'origine.", 12, "OnSurfaceVariant"));
        dock.Children.Add(text);
        var b = new Border { Child = dock, Padding = new Thickness(18, 12, 14, 12), Margin = new Thickness(12, 0, 12, 6), CornerRadius = new CornerRadius(18) };
        b.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        return b;
    }

    // ------------------------------------------------------------------ accueil

    private readonly StackPanel _home = new() { Margin = new Thickness(22, 6, 22, 24) };
    private SlimScroll? _homeScrollCache;
    private SlimScroll _homeScroll => _homeScrollCache ??= new SlimScroll(new ScrollViewer { Content = _home, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false }) { Visibility = Visibility.Collapsed };

    private void ShowHome(int direction)
    {
        _canvasScroll.Visibility = Visibility.Collapsed;
        _trashBanner.Visibility = Visibility.Collapsed;
        _homeScroll.Visibility = Visibility.Visible;
        _header.Visibility = Visibility.Collapsed;
        _all = new();
        _canvas.SetItems(_all, animate: false);
        BuildHome();
        if (direction != 0) SlideIn(direction); else FadeIn();
        UpdateStatus();
    }

    private void ShowCanvas()
    {
        _homeScroll.Visibility = Visibility.Collapsed;
        _canvasScroll.Visibility = Visibility.Visible;
        UpdateHeaderColumns();
    }

    private int _homeGen;

    private void BuildHome()
    {
        _home.Children.Clear();
        int gen = ++_homeGen;
        var hour = DateTime.Now.Hour;
        var hello = Kit.Text(hour < 5 || hour >= 18 ? "Bonsoir" : "Bonjour", 28, "OnSurface", FontWeights.Medium);
        hello.Margin = new Thickness(4, 6, 0, 2);
        _home.Children.Add(hello);
        var sub = Kit.Text(Environment.UserName, 14, "OnSurfaceVariant");
        sub.Margin = new Thickness(4, 0, 0, 8);
        _home.Children.Add(sub);

        HomeSection("Dossiers");
        var folders = new WrapPanel();
        foreach (var (g, label, path) in Places.UserFolders().Prepend((Icons.Person, "Dossier personnel", Places.Home)))
            if (Directory.Exists(path)) folders.Children.Add(FolderCard(g, label, path));
        _home.Children.Add(folders);

        HomeSection("Lecteurs");
        var drives = new WrapPanel();
        foreach (var d in _drives) drives.Children.Add(DriveCard(d));
        _home.Children.Add(drives);

        if (_cfg.Pinned.Count > 0)
        {
            HomeSection("Épinglés");
            var pins = new WrapPanel();
            foreach (var p in _cfg.Pinned)
                pins.Children.Add(FolderCard(Places.BadgeFor(p), Path.GetFileName(Path.TrimEndingDirectorySeparator(p)) is { Length: > 0 } n ? n : p, p));
            _home.Children.Add(pins);
        }

        HomeSection("Récents");
        var recent = new StackPanel();
        var loading = Kit.Text("Chargement…", 13, "OnSurfaceVariant");
        loading.Margin = new Thickness(6, 4, 0, 0);
        recent.Children.Add(loading);
        _home.Children.Add(recent);
        Task.Run(LoadRecent).ContinueWith(t =>
        {
            if (gen != _homeGen) return;
            recent.Children.Clear();
            var list = t.IsFaulted ? new List<FileItem>() : t.Result;
            if (list.Count == 0)
            {
                var none = Kit.Text("Aucun fichier récent", 13, "OnSurfaceVariant");
                none.Margin = new Thickness(6, 4, 0, 0);
                recent.Children.Add(none);
            }
            int i = 0;
            foreach (var it in list)
            {
                var row = RecentRow(it);
                recent.Children.Add(row);
                if (Motion.Scale > 0)
                {
                    row.Opacity = 0;
                    row.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Kit.Ms(200)) { BeginTime = TimeSpan.FromMilliseconds(i++ * 18 * Motion.Scale) });
                }
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void HomeSection(string text)
    {
        var t = Kit.Text(text, 13, "Primary", FontWeights.SemiBold);
        t.Margin = new Thickness(6, 20, 0, 8);
        _home.Children.Add(t);
    }

    private Border HomeCard(UIElement content, double width, Action open, Action<Point> menu)
    {
        var card = new Border { Child = content, Width = width, Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(20), Cursor = Cursors.Hand };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        card.MouseEnter += (_, _) => card.SetResourceReference(Border.BackgroundProperty, "SurfaceHighest");
        card.MouseLeave += (_, _) => card.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        card.MouseLeftButtonUp += (_, e) => { e.Handled = true; open(); };
        card.MouseRightButtonUp += (_, e) => { e.Handled = true; menu(e.GetPosition(this)); };
        return card;
    }

    private Border FolderCard(string? badge, string label, string path)
    {
        var st = new StackPanel();
        var icon = new Grid { Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        icon.Children.Add(Kit.Icon(Icons.Folder, 46, "Primary"));
        if (badge != null) { var b = Kit.Icon(badge, 16, "OnPrimary"); b.Margin = new Thickness(0, 5, 0, 0); icon.Children.Add(b); }
        st.Children.Add(icon);
        st.Children.Add(Kit.Text(label, 14, "OnSurface", FontWeights.Medium));
        var card = HomeCard(st, 158, () => Navigate(path), p => FluentMenu.Show(this, p,
        [
            new MenuEntry { Glyph = Icons.FolderOpen, Label = "Ouvrir", Run = () => Navigate(path) },
            new MenuEntry { Glyph = "\ue8d8", Label = "Ouvrir dans un nouvel onglet", Run = () => NewTab(path, true) },
            new MenuEntry { Glyph = Icons.Pin, Label = IsPinned(path) ? "Retirer de la barre latérale" : "Épingler", Run = () => TogglePin(path) },
            new MenuEntry { Glyph = Icons.Info, Label = "Propriétés", Run = () => FileOps.Properties(_hwnd, [path]) },
        ]));
        card.ToolTip = path;
        AttachDropTarget(card, () => path);
        return card;
    }

    private Border DriveCard(DriveEntry d)
    {
        var st = new StackPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var ic = Kit.Icon(d.Type == DriveType.Removable ? "\ue1e0" : d.Type == DriveType.Network ? "\ueb2f" : Icons.Storage, 30, "Primary");
        ic.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(ic, Dock.Left);
        top.Children.Add(ic);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(Kit.Text(d.Label, 14, "OnSurface", FontWeights.Medium));
        if (d.Ready && d.Total > 0) names.Children.Add(Kit.Text($"{FileOps.HumanSize(d.Free)} libres sur {FileOps.HumanSize(d.Total)}", 12, "OnSurfaceVariant"));
        top.Children.Add(names);
        st.Children.Add(top);
        if (d.Ready && d.Total > 0)
        {
            double used = 1 - d.Free / (double)d.Total;
            var track = new Grid { Height = 8 };
            var back = new Border { CornerRadius = new CornerRadius(4) };
            back.SetResourceReference(Border.BackgroundProperty, "SurfaceHighest");
            var fill = new Border { CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            fill.SetResourceReference(Border.BackgroundProperty, used > 0.9 ? "Error" : "Primary");
            track.Children.Add(back);
            track.Children.Add(fill);
            track.SizeChanged += (_, _) =>
            {
                double target = Math.Max(8, track.ActualWidth * used);
                if (Motion.Scale > 0) fill.BeginAnimation(WidthProperty, new DoubleAnimation(0, target, Kit.Ms(600)) { EasingFunction = Motion.EmphasizedDecel });
                else fill.Width = target;
            };
            st.Children.Add(track);
        }
        var card = HomeCard(st, 276, () => Navigate(d.Root), p => FluentMenu.Show(this, p,
        [
            new MenuEntry { Glyph = Icons.FolderOpen, Label = "Ouvrir", Run = () => Navigate(d.Root) },
            new MenuEntry { Glyph = "\ue8d8", Label = "Ouvrir dans un nouvel onglet", Run = () => NewTab(d.Root, true) },
            new MenuEntry { Glyph = Icons.Info, Label = "Propriétés", Run = () => FileOps.Properties(_hwnd, [d.Root]) },
        ]));
        AttachDropTarget(card, () => d.Root);
        return card;
    }

    private static List<FileItem> LoadRecent()
    {
        var list = new List<FileItem>();
        var dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        if (!Directory.Exists(dir)) return list;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lnk in new DirectoryInfo(dir).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc).Take(80))
        {
            var target = FileOps.ShortcutTarget(lnk.FullName);
            if (target == null || !seen.Add(target)) continue;
            try
            {
                var fi = new FileInfo(target);
                if (!fi.Exists) continue; // on ne garde que les fichiers existants (pas les dossiers)
                var it = FileItem.From(fi, Path.GetDirectoryName(target));
                it.TypeName = FileOps.TypeName(it.Ext, false);
                list.Add(it);
            }
            catch { }
            if (list.Count >= 14) break;
        }
        return list;
    }

    private Border RecentRow(FileItem it)
    {
        var dock = new DockPanel();
        var iconBox = new Grid { Width = 28, Height = 28, Margin = new Thickness(0, 0, 14, 0) };
        var (g, brush) = FileKinds.Style(it.Kind);
        var glyph = Kit.Icon(g, 24, brush);
        iconBox.Children.Add(glyph);
        var img = new Image { Width = 28, Height = 28, Visibility = Visibility.Collapsed };
        iconBox.Children.Add(img);
        if (FileIcons.WantsImage(it, true, _cfg.FileIcons == "system"))
        {
            it.Requested = 1;
            FileIcons.Request(it, Math.Max(32, (int)(28 * VisualTreeHelper.GetDpi(this).DpiScaleX)), true, _cfg.FileIcons == "system", x =>
            {
                if (x.Image == null) return;
                img.Source = x.Image; img.Visibility = Visibility.Visible; glyph.Visibility = Visibility.Collapsed;
            });
        }
        DockPanel.SetDock(iconBox, Dock.Left);
        dock.Children.Add(iconBox);
        var when = Kit.Text(it.Modified.ToString("d MMM HH:mm", CultureInfo.GetCultureInfo("fr-FR")), 12, "OnSurfaceVariant");
        when.VerticalAlignment = VerticalAlignment.Center;
        when.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(when, Dock.Right);
        dock.Children.Add(when);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(Kit.Text(it.Display, 13.5, "OnSurface"));
        names.Children.Add(Kit.Text(it.Location ?? "", 11.5, "OnSurfaceVariant"));
        dock.Children.Add(names);
        var row = new Border { Child = dock, Padding = new Thickness(12, 7, 14, 7), CornerRadius = new CornerRadius(14), Cursor = Cursors.Hand, Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 2), ToolTip = it.Path };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            try { FileOps.Open(it.Path, _hwnd); } catch (Exception ex) { Toast("Impossible d'ouvrir : " + ex.Message); }
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            FluentMenu.Show(this, e.GetPosition(this),
            [
                new MenuEntry { Glyph = Icons.OpenNew, Label = "Ouvrir", Run = () => { try { FileOps.Open(it.Path, _hwnd); } catch { } } },
                new MenuEntry { Glyph = Icons.FolderOpen, Label = "Ouvrir l'emplacement", Run = () => Navigate(it.Path) },
                new MenuEntry { Glyph = "\ue895", Label = "Ouvrir avec", Sub = () => OpenWithMenu([it]) },
                new MenuEntry { Glyph = Icons.Code, Label = "Copier le chemin", Run = () => CopyText(it.Path) },
                new MenuEntry { Glyph = Icons.Info, Label = "Propriétés", Run = () => FileOps.Properties(_hwnd, [it.Path]) },
            ]);
        };
        // on peut faire glisser un fichier recent vers une autre appli
        Point down = default;
        row.PreviewMouseLeftButtonDown += (_, e) => down = e.GetPosition(row);
        row.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - down.X) + Math.Abs(p.Y - down.Y) < 8) return;
            try { DragDrop.DoDragDrop(row, new DataObject(DataFormats.FileDrop, new[] { it.Path }), DragDropEffects.Copy | DragDropEffects.Link); } catch { }
        };
        return row;
    }
}
