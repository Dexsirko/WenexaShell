using System.IO;
using System.Text.Json;
using System.Windows.Media;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui.Files;

public enum FileKind { Folder, Drive, Generic, Text, Document, Pdf, Sheet, Slides, Image, Video, Audio, Archive, Code, Executable, Shortcut, Font, DiskImage }

/// <summary>Un element affiche (fichier, dossier, lecteur, element de la corbeille, resultat de recherche).</summary>
public sealed class FileItem
{
    public required string Path { get; init; }
    public required string Name { get; set; }
    public string Display { get; set; } = "";
    public bool IsDir { get; init; }
    public long Size { get; init; } = -1;
    public DateTime Modified { get; init; }
    public string Ext { get; init; } = "";
    public string TypeName { get; set; } = "";
    public FileAttributes Attributes { get; init; }
    public FileKind Kind { get; init; }
    /// <summary>Glyphe pose sur l'icone de dossier (Documents, Telechargements...).</summary>
    public string? Badge { get; init; }
    /// <summary>Dossier parent, affiche pour les resultats de recherche (ou dossier d'origine dans la corbeille).</summary>
    public string? Location { get; init; }
    /// <summary>PIDL absolu (elements de la corbeille).</summary>
    public byte[]? Pidl { get; init; }

    // icone / miniature (remplies en arriere-plan)
    public ImageSource? Image { get; set; }
    public bool ImageIsThumb { get; set; }
    public int ImageSize { get; set; }
    internal int Requested;

    public bool Hidden => (Attributes & FileAttributes.Hidden) != 0;

    public static FileItem From(FileSystemInfo fi, string? location = null)
    {
        bool dir = (fi.Attributes & FileAttributes.Directory) != 0;
        string ext = dir ? "" : fi.Extension.ToLowerInvariant();
        string name = fi.Name;
        string display = name;
        // comme l'Explorateur : pas d'extension pour les raccourcis
        if (!dir && ext is ".lnk" or ".url" && name.Length > ext.Length) display = name[..^ext.Length];
        var item = new FileItem
        {
            Path = fi.FullName, Name = name, Display = display, IsDir = dir,
            Size = dir ? -1 : ((FileInfo)fi).Length,
            Modified = fi.LastWriteTime, Ext = ext, Attributes = fi.Attributes,
            Kind = dir ? FileKind.Folder : FileKinds.Of(ext), Location = location,
            Badge = dir ? Places.BadgeFor(fi.FullName) : null,
        };
        return item;
    }
}

public static class FileKinds
{
    private static readonly Dictionary<string, FileKind> Map = new(StringComparer.OrdinalIgnoreCase);

    static FileKinds()
    {
        void Add(FileKind k, string exts) { foreach (var e in exts.Split(' ')) Map["." + e] = k; }
        Add(FileKind.Text, "txt md log ini cfg conf nfo rtf csv tsv");
        Add(FileKind.Document, "doc docx odt pages wpd epub mobi");
        Add(FileKind.Pdf, "pdf xps oxps");
        Add(FileKind.Sheet, "xls xlsx xlsm ods numbers");
        Add(FileKind.Slides, "ppt pptx odp key");
        Add(FileKind.Image, "jpg jpeg png gif bmp webp tif tiff heic heif avif ico svg psd raw cr2 nef arw dng jxl tga dds");
        Add(FileKind.Video, "mp4 mkv avi mov webm wmv m4v flv mpg mpeg ts m2ts 3gp");
        Add(FileKind.Audio, "mp3 flac wav ogg opus m4a aac wma aiff alac mid midi");
        Add(FileKind.Archive, "zip rar 7z tar gz tgz bz2 xz zst cab lz lzma");
        Add(FileKind.Code, "cs js ts tsx jsx py lua c cpp h hpp java kt rs go rb php html htm css scss json xml yaml yml toml sh ps1 psm1 bat cmd sql csproj sln xaml vue svelte dart swift gd glsl hlsl shader vmf qc");
        Add(FileKind.Executable, "exe msi appx msix appinstaller com scr");
        Add(FileKind.Shortcut, "lnk url appref-ms");
        Add(FileKind.Font, "ttf otf woff woff2 fon");
        Add(FileKind.DiskImage, "iso img vhd vhdx vmdk dmg");
    }

    public static FileKind Of(string ext) => Map.TryGetValue(ext, out var k) ? k : FileKind.Generic;

    /// <summary>Glyphe Material et couleur du theme pour ce type.</summary>
    public static (string Glyph, string Brush) Style(FileKind k) => k switch
    {
        FileKind.Folder => (Icons.Folder, "Primary"),
        FileKind.Drive => (Icons.Storage, "Primary"),
        FileKind.Text => ("\ue873", "OnSurfaceVariant"),
        FileKind.Document => ("\uef42", "Secondary"),
        FileKind.Pdf => ("\ue415", "Error"),
        FileKind.Sheet => ("\ue265", "Tertiary"),
        FileKind.Slides => ("\ue41b", "Tertiary"),
        FileKind.Image => ("\ue3f4", "Tertiary"),
        FileKind.Video => ("\ue02c", "Secondary"),
        FileKind.Audio => ("\ue405", "Tertiary"),
        FileKind.Archive => ("\ueb2c", "Secondary"),
        FileKind.Code => ("\ue86f", "Primary"),
        FileKind.Executable => ("\ue5c3", "Primary"),
        FileKind.Shortcut => ("\ue157", "Primary"),
        FileKind.Font => ("\ue167", "Secondary"),
        FileKind.DiskImage => ("\ue019", "Secondary"),
        _ => ("\ue24d", "OnSurfaceVariant"),
    };

    /// <summary>Types pour lesquels Windows sait faire une miniature (images, videos, PDF, pochettes...).</summary>
    public static bool HasThumbnail(FileItem i) => !i.IsDir && i.Kind is FileKind.Image or FileKind.Video or FileKind.Pdf or FileKind.Audio or FileKind.Slides or FileKind.Document
                                                   || i.Ext is ".blend" or ".3mf" or ".stl" or ".obj" or ".fbx" or ".kra" or ".xcf";

    /// <summary>Icone propre a chaque fichier (pas une icone par extension).</summary>
    public static bool PerFileIcon(string ext) => ext is ".exe" or ".lnk" or ".ico" or ".url" or ".cur" or ".ani" or ".appref-ms" or ".msc" or ".cpl" or ".scr" or ".dll" or ".msi";
}

/// <summary>Dossiers connus (barre laterale, badges des icones).</summary>
public static class Places
{
    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public static string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    public static string Pictures => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    public static string Music => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
    public static string Videos => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
    private static string? _downloads;
    public static string Downloads => _downloads ??= FileOps.Downloads;

    public const string HomeUri = "wenexa:home", TrashUri = "wenexa:trash";

    public static IEnumerable<(string Glyph, string Label, string Path)> UserFolders()
    {
        yield return (Icons.Desktop, "Bureau", Desktop);
        yield return ("\ue873", "Documents", Documents);
        yield return (Icons.Download, "Téléchargements", Downloads);
        yield return (Icons.Image, "Images", Pictures);
        yield return (Icons.Music, "Musique", Music);
        yield return ("\ue04b", "Vidéos", Videos);
    }

    private static Dictionary<string, string>? _badges;

    public static string? BadgeFor(string path)
    {
        if (_badges == null)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (g, _, p) in UserFolders()) if (!string.IsNullOrEmpty(p)) d[Path.TrimEndingDirectorySeparator(p)] = g;
            d[Path.TrimEndingDirectorySeparator(Home)] = Icons.Person;
            _badges = d;
        }
        return _badges.TryGetValue(Path.TrimEndingDirectorySeparator(path), out var b) ? b : null;
    }

    /// <summary>Nom lisible d'un emplacement (titre de l'onglet et de la fenetre).</summary>
    public static string Title(string location)
    {
        if (location == HomeUri) return "Accueil";
        if (location == TrashUri) return "Corbeille";
        foreach (var (_, label, p) in UserFolders())
            if (string.Equals(Path.TrimEndingDirectorySeparator(p), Path.TrimEndingDirectorySeparator(location), StringComparison.OrdinalIgnoreCase)) return label;
        var root = Path.GetPathRoot(location);
        if (root != null && string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(location), StringComparison.OrdinalIgnoreCase))
            return DriveLabel(root);
        return Path.GetFileName(Path.TrimEndingDirectorySeparator(location)) is { Length: > 0 } n ? n : location;
    }

    public static string DriveLabel(string root)
    {
        try
        {
            var d = new DriveInfo(root);
            string letter = root.TrimEnd('\\');
            if (d.IsReady && d.VolumeLabel.Length > 0) return $"{d.VolumeLabel} ({letter})";
            return d.DriveType switch
            {
                DriveType.Removable => $"Lecteur amovible ({letter})",
                DriveType.Network => $"Lecteur réseau ({letter})",
                DriveType.CDRom => $"Lecteur optique ({letter})",
                _ => $"Disque local ({letter})",
            };
        }
        catch { return root; }
    }
}

public enum SortKey { Name, Modified, Size, Type }

public sealed class FileSorter(SortKey key, bool desc, bool foldersFirst) : IComparer<FileItem>
{
    public int Compare(FileItem? a, FileItem? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a == null) return -1;
        if (b == null) return 1;
        if (foldersFirst && a.IsDir != b.IsDir) return a.IsDir ? -1 : 1;
        int c = key switch
        {
            SortKey.Modified => a.Modified.CompareTo(b.Modified),
            SortKey.Size => a.Size.CompareTo(b.Size),
            SortKey.Type => string.Compare(a.TypeName, b.TypeName, StringComparison.CurrentCultureIgnoreCase),
            _ => 0,
        };
        if (c == 0) c = FileOps.CompareNatural(a.Display, b.Display);
        return desc ? -c : c;
    }
}

/// <summary>Reglages de Fichiers Wenexa (%AppData%\WenexaShell\files.json).</summary>
public sealed class FilesSettings
{
    public List<string> Pinned { get; set; } = [];
    public string View { get; set; } = "grid";
    public int IconSize { get; set; } = 64;
    public string Sort { get; set; } = "name";
    public bool SortDesc { get; set; }
    public bool FoldersFirst { get; set; } = true;
    public bool ShowHidden { get; set; }
    /// <summary>theme = glyphes Material aux couleurs du shell ; system = icones de Windows.</summary>
    public string FileIcons { get; set; } = "theme";
    public bool Thumbnails { get; set; } = true;
    /// <summary>Fond translucide (acrylique de Windows 11) derriere la couleur du theme.</summary>
    public bool Translucent { get; set; } = true;
    public double Opacity { get; set; } = 0.86;
    public double Width { get; set; } = 1180;
    public double Height { get; set; } = 760;
    public bool SidebarCollapsed { get; set; }

    /// <summary>Chemin du fichier de reglages (modifiable pour les tests).</summary>
    public static string FilePath { get; set; } = System.IO.Path.Combine(Paths.ConfigDir, "files.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    private static FilesSettings? _current;
    public static FilesSettings Current => _current ??= Load();

    private static FilesSettings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<FilesSettings>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch (Exception ex) { Log.Error("files.json illisible", ex); }
        return new FilesSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { Log.Error("Enregistrement de files.json", ex); }
    }

    public SortKey SortKey => Sort switch { "modified" => SortKey.Modified, "size" => SortKey.Size, "type" => SortKey.Type, _ => SortKey.Name };
}
