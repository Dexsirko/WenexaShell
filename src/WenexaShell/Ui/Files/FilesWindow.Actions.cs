using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui.Files;

public sealed partial class FilesWindow
{
    // ------------------------------------------------------------------ vue

    private void WireCanvas()
    {
        _canvas.ItemActivated += it => OpenItems([it]);
        _canvas.ItemMiddleClicked += it => { if (it.IsDir && it.Pidl == null) NewTab(it.Path, activate: false); };
        _canvas.ContextRequested += (it, p) => ShowContextMenu(it, p);
        _canvas.RenameCommitted += DoRename;
        _canvas.DragRequested += StartDrag;
        _canvas.AllowDrop = true;
        _canvas.DragEnter += OnCanvasDragOver;
        _canvas.DragOver += OnCanvasDragOver;
        _canvas.DragLeave += (_, _) => _canvas.DropTarget = null;
        _canvas.Drop += OnCanvasDrop;
    }

    private List<FileItem> Sel() => _canvas.SelectedInOrder();
    private List<string> SelPaths() => Sel().Select(i => i.Path).ToList();
    private bool InTrash => Current?.Location == Places.TrashUri;

    // ------------------------------------------------------------------ ouvrir

    private void OpenItems(IReadOnlyList<FileItem> items, bool newTab = false)
    {
        if (items.Count == 0) return;
        if (InTrash) { TrashProperties(items); return; }
        var dirs = items.Where(i => i.IsDir).ToList();
        var files = items.Where(i => !i.IsDir).ToList();
        if (files.Count == 0 && dirs.Count == 1 && !newTab) { Navigate(dirs[0].Path); return; }
        foreach (var d in dirs) NewTab(d.Path, activate: dirs.Count == 1 && files.Count == 0);
        foreach (var f in files.Take(20))
        {
            if (f.Ext == ".lnk" && FileOps.ShortcutTarget(f.Path) is { } target && Directory.Exists(target)) { if (files.Count == 1 && dirs.Count == 0) Navigate(target); else NewTab(target, false); continue; }
            try { FileOps.Open(f.Path, _hwnd); }
            catch (Exception ex) { Toast($"Impossible d'ouvrir « {f.Display} » : {ex.Message}"); }
        }
    }

    private void OpenLocationOf(FileItem it)
    {
        var dir = Path.GetDirectoryName(it.Path);
        if (dir != null) { ClearSearchBox(); Navigate(dir, select: it.Path); }
    }

    // ------------------------------------------------------------------ presse-papiers

    private void CopyOrCut(bool cut)
    {
        var paths = SelPaths();
        if (paths.Count == 0 || InTrash) return;
        FileClipboard.Set(paths, cut);
        _canvas.CutPaths.Clear();
        if (cut) foreach (var p in paths) _canvas.CutPaths.Add(p);
        _canvas.RefreshTiles();
        Toast($"{Count(paths.Count)} {(cut ? "coupé" : "copié")}{(paths.Count > 1 ? "s" : "")}");
    }

    private static string Count(int n) => n == 1 ? "1 élément" : $"{n} éléments";

    private bool CanPaste() => FileClipboard.HasFiles() || SafeContainsImage();

    private static bool SafeContainsImage() { try { return Clipboard.ContainsImage(); } catch { return false; } }

    private async void Paste(string? into = null)
    {
        string? dest = into ?? CurrentFolder;
        if (dest == null) return;
        var (paths, cut) = FileClipboard.Get();
        if (paths.Count == 0)
        {
            if (SafeContainsImage()) PasteImage(dest);
            return;
        }
        var result = cut ? await FileOps.MoveAsync(_hwnd, paths, dest) : await FileOps.CopyAsync(_hwnd, paths, dest);
        if (cut && result.Moved.Count > 0) { FileClipboard.Clear(); _canvas.CutPaths.Clear(); }
        AfterOp(result, cut ? "déplacé" : "collé");
        if (cut && result.Moved.Count > 0) PushUndo(new Undo("Déplacement", () => _ = FileOps.MoveAsAsync(_hwnd, result.Moved.Select(m => (m.To, m.From)).ToList())));
        else if (!cut && result.Copied.Count > 0) PushUndo(new Undo("Copie", () => _ = FileOps.RecycleAsync(_hwnd, result.Copied.Select(c => c.To).ToList())));
    }

    private void PasteImage(string dest)
    {
        try
        {
            var img = Clipboard.GetImage();
            if (img == null) return;
            var path = FileOps.UniqueName(dest, "Image collée", ".png");
            using (var fs = File.Create(path))
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(img));
                enc.Save(fs);
            }
            _pendingSelect = [path];
            PushUndo(new Undo("Image collée", () => _ = FileOps.RecycleAsync(_hwnd, [path])));
            Reload();
        }
        catch (Exception ex) { Toast("Impossible de coller l'image : " + ex.Message); }
    }

    private void AfterOp(FileOpResult r, string verb)
    {
        if (r.Error != null) { Toast("Opération impossible : " + r.Error); return; }
        var created = r.Copied.Select(c => c.To).Concat(r.Moved.Select(m => m.To)).ToList();
        int n = created.Count;
        if (n > 0)
        {
            _pendingSelect = created.Where(c => string.Equals(Path.GetDirectoryName(c), CurrentFolder, StringComparison.OrdinalIgnoreCase)).ToList();
            if (_pendingSelect.Count == 0) _pendingSelect = null;
            Toast($"{Count(n)} {verb}{(n > 1 ? "s" : "")}" + (r.Aborted ? " (interrompu)" : ""), "Annuler", DoUndo);
        }
        else if (r.Aborted) Toast("Opération annulée");
        Reload();
    }

    private static void CopyText(string text)
    {
        for (int i = 0; i < 4; i++)
        {
            try { Clipboard.SetText(text); return; } catch { Thread.Sleep(30); }
        }
    }

    private void CopyPaths()
    {
        var p = SelPaths();
        if (p.Count == 0 && CurrentFolder != null) p = [CurrentFolder];
        if (p.Count == 0) return;
        CopyText(string.Join("\r\n", p));
        Toast(p.Count == 1 ? "Chemin copié" : $"{p.Count} chemins copiés");
    }

    // ------------------------------------------------------------------ supprimer

    private async void DeleteSelection(bool permanent)
    {
        var items = Sel();
        if (items.Count == 0) return;
        if (InTrash)
        {
            if (!await Confirm(items.Count == 1 ? $"Supprimer « {items[0].Display} » définitivement ?" : $"Supprimer {items.Count} éléments définitivement ?",
                "Ils seront effacés de la corbeille. Cette action est irréversible.", "Supprimer")) return;
            RecycleBin.DeleteForever(_hwnd, items.Where(i => i.Pidl != null).Select(i => i.Pidl!).ToList());
            Reload();
            return;
        }
        var paths = items.Select(i => i.Path).ToList();
        if (permanent)
        {
            if (!await Confirm(items.Count == 1 ? $"Supprimer « {items[0].Display} » définitivement ?" : $"Supprimer {items.Count} éléments définitivement ?",
                "Ils ne passeront pas par la corbeille. Cette action est irréversible.", "Supprimer")) return;
            var r = await FileOps.DeleteAsync(_hwnd, paths);
            if (r.Error != null) Toast("Suppression impossible : " + r.Error);
            Reload();
            return;
        }
        // on selectionne l'element suivant, comme Nautilus
        int idx = _canvas.IndexOf(items[^1]) + 1;
        var next = idx < _canvas.Items.Count ? _canvas.Items[idx] : idx - items.Count - 1 >= 0 ? _canvas.Items[idx - items.Count - 1] : null;
        var res = await FileOps.RecycleAsync(_hwnd, paths);
        if (res.Error != null) { Toast("Suppression impossible : " + res.Error); return; }
        if (next != null && !paths.Contains(next.Path)) _pendingSelect = [next.Path];
        int n = res.Recycled.Count + res.Deleted.Count;
        if (n > 0)
        {
            var pidls = res.Recycled.Where(x => x.Recycled != null).Select(x => x.Recycled!).ToList();
            var undo = new Undo("Suppression", () =>
            {
                if (RecycleBin.RestorePhysical(_hwnd, pidls) == 0) Toast("Les éléments ne sont plus dans la corbeille");
                _pendingSelect = res.Recycled.Select(x => x.Original).ToList();
                Reload();
                RefreshTrashCount();
            });
            if (pidls.Count > 0) PushUndo(undo);
            Toast($"{Count(n)} mis{(n > 1 ? "" : "")} à la corbeille", pidls.Count > 0 ? "Annuler" : null, pidls.Count > 0 ? DoUndo : null);
        }
        Reload();
        RefreshTrashCount();
    }

    // ------------------------------------------------------------------ renommer, creer

    private void RenameSelection()
    {
        if (InTrash || Current?.Location == Places.HomeUri) return;
        var it = _canvas.Cursor2 != null && _canvas.Selection.Contains(_canvas.Cursor2) ? _canvas.Cursor2 : Sel().FirstOrDefault();
        if (it != null) _canvas.BeginRename(it);
    }

    private void DoRename(FileItem it, string newName)
    {
        try
        {
            string old = it.Path;
            string np = FileOps.Rename(old, newName);
            if (np == old) return;
            _pendingSelect = [np];
            PushUndo(new Undo("Renommage", () =>
            {
                try { FileOps.Rename(np, Path.GetFileName(old)); _pendingSelect = [old]; Reload(); }
                catch (Exception ex) { Toast("Annulation impossible : " + ex.Message); }
            }));
            UpdatePinnedPath(old, np);
            Reload();
        }
        catch (Exception ex) { Toast(ex is UnauthorizedAccessException ? "Accès refusé" : ex.Message); }
    }

    private void NewFolder()
    {
        var dir = CurrentFolder;
        if (dir == null) return;
        try
        {
            var p = FileOps.NewFolder(dir);
            _pendingRename = p;
            PushUndo(new Undo("Nouveau dossier", () => _ = FileOps.RecycleAsync(_hwnd, [p])));
            Reload();
        }
        catch (Exception ex) { Toast("Impossible de créer le dossier : " + ex.Message); }
    }

    private void NewTextFile()
    {
        var dir = CurrentFolder;
        if (dir == null) return;
        try
        {
            var p = FileOps.NewTextFile(dir);
            _pendingRename = p;
            PushUndo(new Undo("Nouveau fichier", () => _ = FileOps.RecycleAsync(_hwnd, [p])));
            Reload();
        }
        catch (Exception ex) { Toast("Impossible de créer le fichier : " + ex.Message); }
    }

    // ------------------------------------------------------------------ compresser / extraire

    private void Compress()
    {
        var paths = SelPaths();
        var dir = CurrentFolder ?? (paths.Count > 0 ? Path.GetDirectoryName(paths[0]) : null);
        if (paths.Count == 0 || dir == null) return;
        string baseName = paths.Count == 1 ? Path.GetFileNameWithoutExtension(Path.TrimEndingDirectorySeparator(paths[0])) : "Archive";
        string zip = FileOps.UniqueName(dir, baseName, ".zip");
        Toast("Compression en cours…");
        Task.Run(() =>
        {
            using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
            foreach (var p in paths)
            {
                if (Directory.Exists(p))
                {
                    string root = Path.GetFileName(Path.TrimEndingDirectorySeparator(p));
                    foreach (var f in Directory.EnumerateFiles(p, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                        z.CreateEntryFromFile(f, Path.Combine(root, Path.GetRelativePath(p, f)).Replace('\\', '/'), CompressionLevel.Optimal);
                }
                else z.CreateEntryFromFile(p, Path.GetFileName(p), CompressionLevel.Optimal);
            }
        }).ContinueWith(t =>
        {
            if (t.IsFaulted) { Toast("Compression impossible : " + t.Exception?.GetBaseException().Message); try { File.Delete(zip); } catch { } return; }
            _pendingSelect = [zip];
            PushUndo(new Undo("Compression", () => _ = FileOps.RecycleAsync(_hwnd, [zip])));
            Toast($"« {Path.GetFileName(zip)} » créé");
            Reload();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ExtractHere(FileItem zip)
    {
        var dir = Path.GetDirectoryName(zip.Path);
        if (dir == null) return;
        string target = FileOps.UniqueName(dir, Path.GetFileNameWithoutExtension(zip.Path));
        Toast("Extraction en cours…");
        Task.Run(() => ZipFile.ExtractToDirectory(zip.Path, target)).ContinueWith(t =>
        {
            if (t.IsFaulted) { Toast("Extraction impossible : " + t.Exception?.GetBaseException().Message); return; }
            _pendingSelect = [target];
            PushUndo(new Undo("Extraction", () => _ = FileOps.RecycleAsync(_hwnd, [target])));
            Reload();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ------------------------------------------------------------------ annuler (Ctrl+Z)

    private sealed record Undo(string Label, Action Run);
    private readonly Stack<Undo> _undo = new();

    private void PushUndo(Undo u)
    {
        _undo.Push(u);
        if (_undo.Count > 50) { var keep = _undo.Take(50).Reverse().ToList(); _undo.Clear(); foreach (var k in keep) _undo.Push(k); }
    }

    private void DoUndo()
    {
        if (_undo.Count == 0) { Toast("Rien à annuler"); return; }
        var u = _undo.Pop();
        try { u.Run(); Toast("Annulé : " + u.Label.ToLowerInvariant()); }
        catch (Exception ex) { Toast("Annulation impossible : " + ex.Message); }
        Dispatcher.BeginInvoke(Reload, System.Windows.Threading.DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ epingles

    private bool IsPinned(string path) => _cfg.Pinned.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

    private void TogglePin(string path)
    {
        if (IsPinned(path)) _cfg.Pinned.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        else _cfg.Pinned.Add(path);
        _cfg.Save();
        foreach (var w in Instances) w.BuildSidebar();
        if (Current?.Location == Places.HomeUri) BuildHome();
    }

    private void UpdatePinnedPath(string old, string now)
    {
        int i = _cfg.Pinned.FindIndex(p => string.Equals(p, old, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return;
        _cfg.Pinned[i] = now;
        _cfg.Save();
        foreach (var w in Instances) w.BuildSidebar();
    }

    // ------------------------------------------------------------------ menus

    private void ShowContextMenu(FileItem? it, Point canvasPoint)
    {
        var at = _canvas.TranslatePoint(canvasPoint, this);
        var screen = _canvas.PointToScreen(canvasPoint);
        if (InTrash) { FluentMenu.Show(this, at, TrashMenu(it)); return; }
        if (CurrentFolder == null && _searchResults == null) return;
        FluentMenu.Show(this, at, it == null ? BackgroundMenu(screen) : ItemMenu(screen));
    }

    private List<MenuEntry> ItemMenu(Point screen)
    {
        var items = Sel();
        var paths = items.Select(i => i.Path).ToList();
        bool one = items.Count == 1, allDirs = items.All(i => i.IsDir), anyDir = items.Any(i => i.IsDir);
        var first = items[0];
        var m = new List<MenuEntry>
        {
            new() { Glyph = allDirs ? Icons.FolderOpen : Icons.OpenNew, Label = "Ouvrir", Hint = "Entrée", Run = () => OpenItems(items) },
        };
        if (allDirs) m.Add(new() { Glyph = "\ue8d8", Label = "Ouvrir dans un nouvel onglet", Hint = "Ctrl+Entrée", Run = () => OpenItems(items, newTab: true) });
        if (allDirs) m.Add(new() { Glyph = Icons.Window, Label = "Ouvrir dans une nouvelle fenêtre", Run = () => { foreach (var d in paths) Open(d, newWindow: true); } });
        if (!anyDir && items.Select(i => i.Ext).Distinct().Count() == 1)
            m.Add(new() { Glyph = "\ue895", Label = "Ouvrir avec", Sub = () => OpenWithMenu(items) });
        if (one && first.IsDir) m.Add(new() { Glyph = Icons.Terminal, Label = "Ouvrir dans le terminal", Run = () => FileOps.OpenTerminal(first.Path) });
        if (_searchResults != null && one) m.Add(new() { Glyph = Icons.Folder, Label = "Ouvrir l'emplacement", Run = () => OpenLocationOf(first) });
        m.Add(MenuEntry.Separator);
        m.Add(new() { Glyph = "\ue14e", Label = "Couper", Hint = "Ctrl+X", Run = () => CopyOrCut(true) });
        m.Add(new() { Glyph = "\ue14d", Label = "Copier", Hint = "Ctrl+C", Run = () => CopyOrCut(false) });
        if (one && first.IsDir && CanPaste()) m.Add(new() { Glyph = "\ue14f", Label = "Coller dans ce dossier", Run = () => Paste(first.Path) });
        m.Add(MenuEntry.Separator);
        m.Add(new() { Glyph = "\ue9a2", Label = "Renommer", Hint = "F2", Enabled = one, Run = RenameSelection });
        if (one && first.Ext == ".zip") m.Add(new() { Glyph = "\ueb2c", Label = "Extraire ici", Run = () => ExtractHere(first) });
        else m.Add(new() { Glyph = "\ueb2c", Label = "Compresser en .zip", Run = Compress });
        if (one && first.IsDir) m.Add(new() { Glyph = Icons.Pin, Label = IsPinned(first.Path) ? "Retirer de la barre latérale" : "Épingler dans la barre latérale", Run = () => TogglePin(first.Path) });
        m.Add(new() { Glyph = Icons.Code, Label = "Copier le chemin", Hint = "Ctrl+Maj+C", Run = CopyPaths });
        m.Add(MenuEntry.Separator);
        m.Add(new() { Glyph = Icons.Delete, Label = "Mettre à la corbeille", Hint = "Suppr", Run = () => DeleteSelection(false) });
        m.Add(new() { Glyph = "\ue92b", Label = "Supprimer définitivement", Hint = "Maj+Suppr", Danger = true, Run = () => DeleteSelection(true) });
        m.Add(MenuEntry.Separator);
        m.Add(new() { Glyph = Icons.Info, Label = "Propriétés", Hint = "Alt+Entrée", Run = () => Properties(paths) });
        m.Add(new() { Glyph = "\ue5d4", Label = "Plus d'options", Hint = "Maj+F10", Run = () => NativeMenu(paths, screen) });
        return m;
    }

    private List<MenuEntry> OpenWithMenu(IReadOnlyList<FileItem> items)
    {
        var list = new List<MenuEntry>();
        var paths = items.Select(i => i.Path).ToList();
        foreach (var app in OpenWith.For(items[0].Ext))
        {
            System.Windows.Media.ImageSource? icon = null;
            try { if (app.IconPath != null && File.Exists(app.IconPath.Trim('"'))) icon = ShellIcons.ForFile(app.IconPath.Trim('"'), 32); } catch { }
            var a = app;
            list.Add(new MenuEntry { Image = icon, Glyph = icon == null ? Icons.Apps : null, Label = app.Name, Run = () => OpenWith.Invoke(a, paths) });
        }
        if (list.Count > 0) list.Add(MenuEntry.Separator);
        list.Add(new MenuEntry { Glyph = Icons.Search, Label = "Choisir une autre application…", Run = () => FileOps.OpenWithDialog(paths[0], _hwnd) });
        return list;
    }

    private List<MenuEntry> BackgroundMenu(Point screen)
    {
        var dir = CurrentFolder;
        var m = new List<MenuEntry>();
        if (dir != null)
        {
            m.Add(new() { Glyph = Icons.Add, Label = "Nouveau", Sub = () =>
            [
                new MenuEntry { Glyph = "\ue2cc", Label = "Dossier", Hint = "Ctrl+Maj+N", Run = NewFolder },
                new MenuEntry { Glyph = "\ue89c", Label = "Document texte", Run = NewTextFile },
            ] });
            m.Add(new() { Glyph = "\ue14f", Label = "Coller", Hint = "Ctrl+V", Enabled = CanPaste(), Run = () => Paste() });
            if (_undo.Count > 0) m.Add(new() { Glyph = "\ue166", Label = "Annuler : " + _undo.Peek().Label.ToLowerInvariant(), Hint = "Ctrl+Z", Run = DoUndo });
            m.Add(MenuEntry.Separator);
        }
        m.Add(new() { Glyph = _cfg.View == "list" ? "\ue8ef" : Icons.Grid, Label = "Affichage", Sub = ViewMenu });
        m.Add(new() { Glyph = "\ue164", Label = "Trier par", Sub = SortMenu });
        m.Add(new() { Glyph = "\ue162", Label = "Tout sélectionner", Hint = "Ctrl+A", Run = _canvas.SelectAll });
        m.Add(new() { Glyph = Icons.Refresh, Label = "Actualiser", Hint = "F5", Run = Reload });
        if (dir != null)
        {
            m.Add(MenuEntry.Separator);
            m.Add(new() { Glyph = Icons.Terminal, Label = "Ouvrir dans le terminal", Run = () => FileOps.OpenTerminal(dir) });
            m.Add(new() { Glyph = Icons.Window, Label = "Ouvrir dans l'Explorateur", Run = () => FileOps.OpenInExplorer(dir) });
            m.Add(new() { Glyph = Icons.Pin, Label = IsPinned(dir) ? "Retirer de la barre latérale" : "Épingler ce dossier", Run = () => TogglePin(dir) });
            m.Add(new() { Glyph = Icons.Code, Label = "Copier le chemin", Run = () => CopyText(dir) });
            m.Add(MenuEntry.Separator);
            m.Add(new() { Glyph = Icons.Info, Label = "Propriétés", Run = () => FileOps.Properties(_hwnd, [dir]) });
            m.Add(new() { Glyph = "\ue5d4", Label = "Plus d'options", Run = () => ShellMenu.ShowBackground(_hwnd, dir, screen) });
        }
        return m;
    }

    private List<MenuEntry> TrashMenu(FileItem? it)
    {
        var items = Sel();
        if (it == null || items.Count == 0)
            return
            [
                new MenuEntry { Glyph = "\ue938", Label = "Tout restaurer", Enabled = _canvas.Items.Count > 0, Run = RestoreAll },
                new MenuEntry { Glyph = "\ue92b", Label = "Vider la corbeille", Danger = true, Enabled = _canvas.Items.Count > 0, Run = EmptyTrash },
                MenuEntry.Separator,
                new MenuEntry { Glyph = _cfg.View == "list" ? "\ue8ef" : Icons.Grid, Label = "Affichage", Sub = ViewMenu },
                new MenuEntry { Glyph = Icons.Refresh, Label = "Actualiser", Hint = "F5", Run = Reload },
            ];
        return
        [
            new MenuEntry { Glyph = "\ue938", Label = "Restaurer", Run = RestoreSelection },
            new MenuEntry { Glyph = "\ue92b", Label = "Supprimer définitivement", Hint = "Suppr", Danger = true, Run = () => DeleteSelection(true) },
            MenuEntry.Separator,
            new MenuEntry { Glyph = Icons.Info, Label = "Propriétés", Run = () => TrashProperties(items) },
        ];
    }

    private List<MenuEntry> ViewMenu() =>
    [
        new MenuEntry { Glyph = Icons.Grid, Label = "Grille", Checked = _cfg.View != "list", Run = () => SetView("grid") },
        new MenuEntry { Glyph = "\ue8ef", Label = "Liste", Checked = _cfg.View == "list", Run = () => SetView("list") },
        MenuEntry.Separator,
        new MenuEntry { Glyph = "\ue8ff", Label = "Icônes plus grandes", Hint = "Ctrl+molette", Run = () => Zoom(1) },
        new MenuEntry { Glyph = "\ue900", Label = "Icônes plus petites", Run = () => Zoom(-1) },
        MenuEntry.Separator,
        new MenuEntry { Glyph = _cfg.ShowHidden ? "\ue8f4" : "\ue8f5", Label = "Fichiers cachés", Hint = "Ctrl+H", Checked = _cfg.ShowHidden, Run = ToggleHidden },
    ];

    private List<MenuEntry> SortMenu() =>
    [
        new MenuEntry { Label = "Nom", Checked = _cfg.SortKey == SortKey.Name, Run = () => SetSort(SortKey.Name, false) },
        new MenuEntry { Label = "Date de modification", Checked = _cfg.SortKey == SortKey.Modified, Run = () => SetSort(SortKey.Modified, false) },
        new MenuEntry { Label = "Taille", Checked = _cfg.SortKey == SortKey.Size, Run = () => SetSort(SortKey.Size, false) },
        new MenuEntry { Label = "Type", Checked = _cfg.SortKey == SortKey.Type, Run = () => SetSort(SortKey.Type, false) },
        MenuEntry.Separator,
        new MenuEntry { Label = "Croissant", Checked = !_cfg.SortDesc, Run = () => { _cfg.SortDesc = false; _cfg.Save(); ApplyView(false, 0, null, null, null); } },
        new MenuEntry { Label = "Décroissant", Checked = _cfg.SortDesc, Run = () => { _cfg.SortDesc = true; _cfg.Save(); ApplyView(false, 0, null, null, null); } },
        MenuEntry.Separator,
        new MenuEntry { Label = "Dossiers en premier", Checked = _cfg.FoldersFirst, Run = () => { _cfg.FoldersFirst = !_cfg.FoldersFirst; _cfg.Save(); ApplyView(false, 0, null, null, null); } },
    ];

    private List<MenuEntry> MoreMenu()
    {
        var dir = CurrentFolder;
        return
        [
            new MenuEntry { Glyph = "\ue2cc", Label = "Nouveau dossier", Hint = "Ctrl+Maj+N", Enabled = dir != null, Run = NewFolder },
            new MenuEntry { Glyph = "\ue89c", Label = "Nouveau document texte", Enabled = dir != null, Run = NewTextFile },
            new MenuEntry { Glyph = Icons.Window, Label = "Nouvelle fenêtre", Hint = "Ctrl+N", Run = () => Open(Current?.Location, newWindow: true) },
            MenuEntry.Separator,
            new MenuEntry { Glyph = _cfg.ShowHidden ? "\ue8f4" : "\ue8f5", Label = "Fichiers cachés", Hint = "Ctrl+H", Checked = _cfg.ShowHidden, Run = ToggleHidden },
            new MenuEntry { Glyph = Icons.Image, Label = "Miniatures des images et vidéos", Checked = _cfg.Thumbnails, Run = () => { _cfg.Thumbnails = !_cfg.Thumbnails; _cfg.Save(); _canvas.RefreshIcons(); ApplyView(false, 0, null, null, null); } },
            new MenuEntry { Glyph = Icons.Palette, Label = "Icônes de fichiers du thème", Checked = _cfg.FileIcons != "system", Run = () => { _cfg.FileIcons = _cfg.FileIcons == "system" ? "theme" : "system"; _cfg.Save(); _canvas.RefreshIcons(); ApplyView(false, 0, null, null, null); } },
            new MenuEntry { Glyph = Icons.Opacity, Label = "Fond translucide", Checked = _cfg.Translucent, Run = () => SetTranslucent(!_cfg.Translucent) },
            MenuEntry.Separator,
            new MenuEntry { Glyph = Icons.Terminal, Label = "Ouvrir dans le terminal", Enabled = dir != null, Run = () => FileOps.OpenTerminal(dir!) },
            new MenuEntry { Glyph = Icons.Window, Label = "Ouvrir dans l'Explorateur", Enabled = dir != null, Run = () => FileOps.OpenInExplorer(dir!) },
            new MenuEntry { Glyph = Icons.Info, Label = "Propriétés du dossier", Enabled = dir != null, Run = () => FileOps.Properties(_hwnd, [dir!]) },
        ];
    }

    private void ToggleHidden()
    {
        _cfg.ShowHidden = !_cfg.ShowHidden;
        _cfg.Save();
        Toast(_cfg.ShowHidden ? "Fichiers cachés affichés" : "Fichiers cachés masqués");
        Reload();
    }

    private void Properties(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        // la feuille de Windows veut des elements d'un meme dossier
        var parent = Path.GetDirectoryName(paths[0]);
        FileOps.Properties(_hwnd, paths.Where(p => string.Equals(Path.GetDirectoryName(p), parent, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    private void NativeMenu(IReadOnlyList<string> paths, Point screen)
    {
        var parent = Path.GetDirectoryName(paths[0]);
        var same = paths.Where(p => string.Equals(Path.GetDirectoryName(p), parent, StringComparison.OrdinalIgnoreCase)).ToList();
        var verb = ShellMenu.Show(_hwnd, same, screen, extended: (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        if (verb == "rename") RenameSelection();
        else if (verb != null) Dispatcher.BeginInvoke(Reload, System.Windows.Threading.DispatcherPriority.Background);
    }

    private Point CursorScreenPoint()
    {
        if (_canvas.Cursor2 is { } c && _canvas.IndexOf(c) is var i && i >= 0)
        {
            var r = _canvas.ItemRect(i);
            var p = new Point(r.Left + 24, r.Top + r.Height / 2);
            return p;
        }
        return new Point(60, 60);
    }

    // ------------------------------------------------------------------ corbeille

    private void RestoreSelection()
    {
        var pidls = Sel().Where(i => i.Pidl != null).Select(i => i.Pidl!).ToList();
        if (pidls.Count == 0) return;
        if (!RecycleBin.Restore(_hwnd, pidls)) Toast("Restauration impossible");
        else Toast($"{Count(pidls.Count)} restauré{(pidls.Count > 1 ? "s" : "")}");
        Reload();
        RefreshTrashCount();
    }

    private void RestoreAll()
    {
        var pidls = _canvas.Items.Where(i => i.Pidl != null).Select(i => i.Pidl!).ToList();
        if (pidls.Count == 0) return;
        RecycleBin.Restore(_hwnd, pidls);
        Reload();
        RefreshTrashCount();
    }

    private async void EmptyTrash()
    {
        var (count, size) = RecycleBin.Query();
        string detail = count > 0 ? $"{Count((int)count)} ({FileOps.HumanSize(size)}) seront effacés définitivement." : "Tous les éléments seront effacés définitivement.";
        if (!await Confirm("Vider la corbeille ?", detail + " Cette action est irréversible.", "Vider")) return;
        RecycleBin.Empty(_hwnd);
        Reload();
        RefreshTrashCount();
    }

    private void TrashProperties(IReadOnlyList<FileItem> items)
    {
        var pidls = items.Where(i => i.Pidl != null).Select(i => i.Pidl!).ToList();
        if (pidls.Count > 0) ShellMenu.InvokeVerbPidls(_hwnd, pidls, "properties");
    }

    // ------------------------------------------------------------------ clavier

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (FluentMenu.HandleKey(e)) { e.Handled = true; return; }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) != 0, shift = (mods & ModifierKeys.Shift) != 0, alt = (mods & ModifierKeys.Alt) != 0;
        if (_dialog != null)
        {
            if (key == Key.Escape) { _dialog.TrySetResult(false); _dialog = null; _overlay.Children.Clear(); e.Handled = true; }
            else if (key == Key.Enter) { _dialogOk?.Invoke(); e.Handled = true; }
            return;
        }
        bool inText = Keyboard.FocusedElement is TextBox;
        bool h = true;
        // raccourcis valables partout
        if (ctrl && key == Key.L || alt && key == Key.D || key == Key.F4 && !alt) BeginPathEdit();
        else if (ctrl && key == Key.F || key == Key.F3) { _searchBox.Focus(); _searchBox.SelectAll(); }
        else if (ctrl && key == Key.T) NewTab(Current?.Location ?? Places.HomeUri, activate: true);
        else if (ctrl && key == Key.W) { if (Current != null) CloseTab(Current); }
        else if (ctrl && key == Key.Tab) CycleTab(shift ? -1 : 1);
        else if (ctrl && key == Key.PageDown) CycleTab(1);
        else if (ctrl && key == Key.PageUp) CycleTab(-1);
        else if (ctrl && !shift && key is >= Key.D1 and <= Key.D9) { int i = key - Key.D1; if (i < _tabs.Count) SwitchTab(_tabs[i], fresh: false); }
        else if (ctrl && key == Key.N && !shift) Open(Current?.Location, newWindow: true);
        else if (alt && key == Key.Left) GoBack();
        else if (alt && key == Key.Right) GoForward();
        else if (alt && key == Key.Up) GoUp();
        else if (alt && key == Key.Home) Navigate(Places.Home);
        else if (key == Key.F5 || ctrl && key == Key.R) LoadLocation(0, SelPaths(), _canvas.Cursor2?.Path, restoreScroll: false);
        else if (inText) h = false;
        // raccourcis de la vue (pas pendant une saisie)
        else if (key == Key.Back) GoBack();
        else if (key == Key.Enter && alt) { if (InTrash) TrashProperties(Sel()); else Properties(SelPaths().Count > 0 ? SelPaths() : CurrentFolder != null ? [CurrentFolder] : []); }
        else if (key == Key.Enter) OpenItems(Sel(), newTab: ctrl);
        else if (key == Key.Delete) DeleteSelection(permanent: shift);
        else if (key == Key.F2) RenameSelection();
        else if (ctrl && key == Key.A) _canvas.SelectAll();
        else if (ctrl && shift && key == Key.C) CopyPaths();
        else if (ctrl && key == Key.C) CopyOrCut(false);
        else if (ctrl && key == Key.X) CopyOrCut(true);
        else if (ctrl && key == Key.V) Paste();
        else if (ctrl && key == Key.Z) DoUndo();
        else if (ctrl && shift && key == Key.N) NewFolder();
        else if (ctrl && key == Key.H) ToggleHidden();
        else if (ctrl && key is Key.OemPlus or Key.Add) Zoom(1);
        else if (ctrl && key is Key.OemMinus or Key.Subtract) Zoom(-1);
        else if (ctrl && key is Key.D0 or Key.NumPad0) { _cfg.IconSize = 64; _cfg.Save(); ApplyView(false, 0, null, null, null); }
        else if (key == Key.Apps || shift && key == Key.F10)
        {
            var p = CursorScreenPoint();
            if (shift && key == Key.F10 && Sel().Count > 0 && !InTrash) NativeMenu(SelPaths(), _canvas.PointToScreen(p));
            else ShowContextMenu(Sel().Count > 0 ? Sel()[0] : null, p);
        }
        else if (key == Key.Escape) { if (_searchBox.Text.Length > 0) { ClearSearchBox(); ApplyView(false, 0, null, null, null); } else _canvas.ClearSelection(); }
        else if (Current?.Location != Places.HomeUri && _canvas.HandleKey(key, mods)) { if (!_canvas.IsKeyboardFocusWithin) _canvas.Focus(); }
        else h = false;
        if (h) e.Handled = true;
    }

    private void OnTextInput(object sender, TextCompositionEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox || FluentMenu.IsOpen || _dialog != null || Current?.Location == Places.HomeUri) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
        if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]) || e.Text == " ") return;
        if (_canvas.HandleText(e.Text)) e.Handled = true;
    }

    // ------------------------------------------------------------------ glisser-deposer

    private HashSet<string>? _dragging;

    private void StartDrag(IReadOnlyList<FileItem> items)
    {
        if (InTrash || items.Count == 0) return;
        var paths = items.Select(i => i.Path).ToArray();
        var data = new DataObject(DataFormats.FileDrop, paths);
        _dragging = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        try { DragDrop.DoDragDrop(_canvas, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
        catch (Exception ex) { Log.Error("Glisser-déposer", ex); }
        finally { _dragging = null; _canvas.DropTarget = null; }
    }

    private static string[]? DroppedPaths(IDataObject data)
    {
        try { return data.GetDataPresent(DataFormats.FileDrop) ? data.GetData(DataFormats.FileDrop) as string[] : null; }
        catch { return null; }
    }

    /// <summary>Comme l'Explorateur : meme lecteur = deplacer, autre lecteur = copier ; Ctrl copie, Maj deplace.</summary>
    private static DragDropEffects ChooseEffect(DragEventArgs e, string[] paths, string dest)
    {
        bool ctrl = (e.KeyStates & DragDropKeyStates.ControlKey) != 0, shift = (e.KeyStates & DragDropKeyStates.ShiftKey) != 0;
        DragDropEffects want;
        if (ctrl && !shift) want = DragDropEffects.Copy;
        else if (shift) want = DragDropEffects.Move;
        else
        {
            bool sameRoot = paths.All(p => string.Equals(Path.GetPathRoot(p), Path.GetPathRoot(dest), StringComparison.OrdinalIgnoreCase));
            want = sameRoot ? DragDropEffects.Move : DragDropEffects.Copy;
        }
        if ((e.AllowedEffects & want) == 0) want = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : e.AllowedEffects & DragDropEffects.Move;
        // rien a faire : deposer dans son propre dossier (sauf copie explicite) ou un dossier sur lui-meme
        if (paths.Any(p => string.Equals(p, dest, StringComparison.OrdinalIgnoreCase) || dest.StartsWith(Path.TrimEndingDirectorySeparator(p) + "\\", StringComparison.OrdinalIgnoreCase))) return DragDropEffects.None;
        if (want == DragDropEffects.Move && paths.All(p => string.Equals(Path.GetDirectoryName(p), Path.TrimEndingDirectorySeparator(dest), StringComparison.OrdinalIgnoreCase))) return DragDropEffects.None;
        return want;
    }

    private (string? Dest, FileItem? Target) CanvasDropDest(DragEventArgs e, string[] paths)
    {
        var it = _canvas.ItemAt(e.GetPosition(_canvas));
        if (it != null && it.IsDir && it.Pidl == null && !paths.Contains(it.Path, StringComparer.OrdinalIgnoreCase)) return (it.Path, it);
        return (CurrentFolder, null);
    }

    private void OnCanvasDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var paths = DroppedPaths(e.Data);
        if (paths == null || paths.Length == 0) { e.Effects = DragDropEffects.None; return; }
        if (InTrash) { e.Effects = _dragging == null ? DragDropEffects.Move : DragDropEffects.None; return; }
        var (dest, target) = CanvasDropDest(e, paths);
        _canvas.DropTarget = target;
        e.Effects = dest == null ? DragDropEffects.None : ChooseEffect(e, paths, dest);
    }

    private void OnCanvasDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        _canvas.DropTarget = null;
        var paths = DroppedPaths(e.Data);
        if (paths == null || paths.Length == 0) return;
        if (InTrash) { _ = DropRecycle(paths); e.Effects = DragDropEffects.Move; return; }
        var (dest, _) = CanvasDropDest(e, paths);
        if (dest == null) return;
        var eff = ChooseEffect(e, paths, dest);
        e.Effects = eff;
        if (eff != DragDropEffects.None) _ = DropInto(paths, dest, eff);
    }

    private async Task DropInto(string[] paths, string dest, DragDropEffects eff)
    {
        var r = eff == DragDropEffects.Move ? await FileOps.MoveAsync(_hwnd, paths, dest) : await FileOps.CopyAsync(_hwnd, paths, dest);
        AfterOp(r, eff == DragDropEffects.Move ? "déplacé" : "copié");
        if (r.Moved.Count > 0) PushUndo(new Undo("Déplacement", () => _ = FileOps.MoveAsAsync(_hwnd, r.Moved.Select(m => (m.To, m.From)).ToList())));
        else if (r.Copied.Count > 0) PushUndo(new Undo("Copie", () => _ = FileOps.RecycleAsync(_hwnd, r.Copied.Select(c => c.To).ToList())));
    }

    private async Task DropRecycle(string[] paths)
    {
        var r = await FileOps.RecycleAsync(_hwnd, paths);
        if (r.Error != null) Toast("Suppression impossible : " + r.Error);
        Reload();
        RefreshTrashCount();
    }

    /// <summary>Fait d'un element (barre laterale, fil d'Ariane) une cible de depot vers un dossier (ou la corbeille).</summary>
    private void AttachDropTarget(Border target, Func<string> destination)
    {
        target.AllowDrop = true;
        object? saved = null;
        void Over(object s, DragEventArgs e)
        {
            e.Handled = true;
            var paths = DroppedPaths(e.Data);
            string dest = destination();
            if (paths == null) { e.Effects = DragDropEffects.None; return; }
            e.Effects = dest == Places.TrashUri ? DragDropEffects.Move : dest.StartsWith("wenexa:") ? DragDropEffects.None : ChooseEffect(e, paths, dest);
            if (e.Effects != DragDropEffects.None && saved == null) { saved = target.ReadLocalValue(Border.BackgroundProperty); target.SetResourceReference(Border.BackgroundProperty, "PrimaryContainer"); }
        }
        void Leave()
        {
            if (saved == null) return;
            if (saved == DependencyProperty.UnsetValue) target.ClearValue(Border.BackgroundProperty); else target.Background = saved as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Transparent;
            saved = null;
        }
        target.DragEnter += Over;
        target.DragOver += Over;
        target.DragLeave += (_, _) => Leave();
        target.Drop += (_, e) =>
        {
            e.Handled = true;
            Leave();
            var paths = DroppedPaths(e.Data);
            string dest = destination();
            if (paths == null || paths.Length == 0) return;
            if (dest == Places.TrashUri) { _ = DropRecycle(paths); return; }
            if (dest.StartsWith("wenexa:")) return;
            var eff = ChooseEffect(e, paths, dest);
            e.Effects = eff;
            if (eff != DragDropEffects.None) _ = DropInto(paths, dest, eff);
        };
    }
}
