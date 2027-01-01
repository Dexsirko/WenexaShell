using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui.Files;

/// <summary>
/// Icones et miniatures des fichiers, chargees en arriere-plan (fils STA dedies, derniere demande servie en premier,
/// pour que ce qui est visible arrive d'abord). Cache partage entre les fenetres.
/// </summary>
internal static class FileIcons
{
    private sealed record Req(FileItem Item, int Px, bool Thumb, bool System, int Gen, Action<FileItem> Done);

    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, ImageSource?> Thumbs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();
    private static readonly List<Req> Pending = new();
    private static readonly SemaphoreSlim Signal = new(0);
    private static int _generation;
    private static bool _started;

    public static int Generation => Volatile.Read(ref _generation);

    /// <summary>On change de dossier : les demandes en attente ne servent plus.</summary>
    public static int NewGeneration()
    {
        lock (Gate) Pending.Clear();
        return Interlocked.Increment(ref _generation);
    }

    /// <summary>Faut-il une image (sinon un glyphe du theme suffit) ?</summary>
    public static bool WantsImage(FileItem i, bool thumbs, bool system)
    {
        if (i.IsDir || i.Kind == FileKind.Drive) return false;
        if (thumbs && FileKinds.HasThumbnail(i)) return true;
        return system || FileKinds.PerFileIcon(i.Ext);
    }

    private static string Key(FileItem i, int px, bool thumb)
    {
        if (thumb) return $"t|{i.Path}|{i.Modified.Ticks}|{px}";
        if (FileKinds.PerFileIcon(i.Ext)) return $"f|{i.Path}|{px}";
        return $"e|{i.Ext}|{px}";
    }

    /// <summary>Resultat deja connu ? (true meme si l'image est null : on sait qu'il n'y en a pas).</summary>
    public static bool TryCached(FileItem i, int px, bool thumbs, bool system, out ImageSource? img, out bool isThumb)
    {
        isThumb = false;
        img = null;
        if (thumbs && FileKinds.HasThumbnail(i))
        {
            if (!Thumbs.TryGetValue(Key(i, px, true), out img)) return false;
            if (img != null) { isThumb = true; return true; }
            if (!system && !FileKinds.PerFileIcon(i.Ext)) return true; // pas de miniature : glyphe
        }
        return Cache.TryGetValue(Key(i, px, false), out img);
    }

    public static void Request(FileItem item, int px, bool thumbs, bool system, Action<FileItem> done)
    {
        EnsureWorkers();
        var req = new Req(item, px, thumbs && FileKinds.HasThumbnail(item), system, Generation, done);
        lock (Gate)
        {
            Pending.Add(req);
            if (Pending.Count > 600) Pending.RemoveRange(0, Pending.Count - 600);
        }
        Signal.Release();
    }

    private static void EnsureWorkers()
    {
        if (_started) return;
        lock (Gate)
        {
            if (_started) return;
            _started = true;
            for (int n = 0; n < 2; n++)
            {
                var t = new Thread(Work) { IsBackground = true, Name = "Wenexa miniatures " + n, Priority = ThreadPriority.BelowNormal };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
        }
    }

    private static void Work()
    {
        while (true)
        {
            Signal.Wait();
            Req? r = null;
            lock (Gate)
            {
                if (Pending.Count > 0) { r = Pending[^1]; Pending.RemoveAt(Pending.Count - 1); }
            }
            if (r == null || r.Gen != Generation || r.Item.Requested == 0) continue;
            try
            {
                var item = r.Item;
                ImageSource? img = null;
                bool thumb = false;
                if (r.Thumb)
                {
                    string k = Key(item, r.Px, true);
                    if (!Thumbs.TryGetValue(k, out img))
                    {
                        img = Shell(item.Path, r.Px, 0x8); // SIIGBF_THUMBNAILONLY
                        if (Thumbs.Count > 700) Thumbs.Clear(); // les miniatures pesent lourd : cache borne
                        Thumbs[k] = img;
                    }
                    thumb = img != null;
                }
                if (img == null && (r.System || FileKinds.PerFileIcon(item.Ext)))
                {
                    string k = Key(item, r.Px, false);
                    if (!Cache.TryGetValue(k, out img))
                    {
                        img = PackIcon(item, r.Px) ?? Shell(item.Path, r.Px, 0x4); // SIIGBF_ICONONLY
                        Cache[k] = img;
                    }
                }
                if (Cache.Count > 4000) Cache.Clear();
                item.Image = img;
                item.ImageIsThumb = thumb;
                item.ImageSize = r.Px;
                var app = Application.Current;
                app?.Dispatcher.BeginInvoke(() => r.Done(item), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch (Exception ex) { Log.Error("Miniature " + r.Item.Path, ex); }
        }
    }

    /// <summary>Icone du pack (Papirus...) pour les applis et leurs raccourcis.</summary>
    private static ImageSource? PackIcon(FileItem item, int px)
    {
        if (IconPacks.Current == null || item.Kind is not (FileKind.Executable or FileKind.Shortcut)) return null;
        try
        {
            string? exe = item.Path;
            if (item.Ext == ".lnk") exe = FileOps.ShortcutTarget(item.Path);
            if (exe == null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return item.Ext == ".lnk" ? IconPacks.Find(item.Display, null, null, null, px) : null;
            return IconPacks.Find(item.Display, Path.GetFileNameWithoutExtension(exe), null, exe, px);
        }
        catch { return null; }
    }

    public static ImageSource? Shell(string path, int px, int flags)
    {
        IntPtr hbm = IntPtr.Zero;
        ShellApi.IShellItemImageFactory? f = null;
        try
        {
            var iid = ShellApi.IID_IImageFactory;
            ShellApi.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out f);
            if (f.GetImage(new ShellApi.SIZE { cx = px, cy = px }, flags, out hbm) == 0 && hbm != IntPtr.Zero)
                return ShellApi.ToBitmap(hbm);
        }
        catch { }
        finally
        {
            if (hbm != IntPtr.Zero) Native.DeleteObject(hbm);
            if (f != null) try { Marshal.ReleaseComObject(f); } catch { }
        }
        return null;
    }
}
