using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SharpVectors.Converters;
using SharpVectors.Renderers.Wpf;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Packs d'icones d'applications (comme les themes d'icones Linux).
/// Un pack = un dossier dans %AppData%\WenexaShell\icons\&lt;Nom&gt; : soit des fichiers a plat
/// (spotify.svg, discord.png...), soit un theme freedesktop (index.theme + 48x48/apps, scalable/apps...).
/// <see cref="Find"/> renvoie l'icone du pack actif pour une appli, ou null (=> icone Windows par defaut).
/// Correspondances personnalisees : icons\aliases.txt (ou &lt;pack&gt;\aliases.txt), lignes « appli = icone1, icone2 ».
/// </summary>
public static class IconPacks
{
    // ---------------------------------------------------------------- etat

    private static readonly object Gate = new();
    private static readonly object SvgGate = new();
    private static readonly ConcurrentDictionary<string, Hit?> Cache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, ImageSource?> FileCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Dictionary<string, string>> SteamLibraries = new(StringComparer.OrdinalIgnoreCase);
    private static volatile PackIndex? _index;
    private static volatile string? _current;
    private static Task? _warmTask;
    private static string? _warmPack;
    private static int _generation;
    private static int _missedWhileLoading;
    private static int _logBudget;
    private static volatile bool _svgReady;

    private sealed record Hit(string File, string Via, ImageSource Image);

    /// <summary>Dossier qui contient les packs (un sous-dossier par pack).</summary>
    public static string PackFolder => Path.Combine(Paths.ConfigDir, "icons");

    /// <summary>Declenche quand le pack actif change, qu'un pack vient d'etre telecharge ou que l'index est pret (thread quelconque).</summary>
    public static event Action? Changed;

    /// <summary>Nom du pack actif (nom de dossier), null = aucun. Changer la valeur vide le cache et relance l'indexation en arriere-plan.</summary>
    public static string? Current
    {
        get => _current;
        set
        {
            string? v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (string.Equals(v, _current, StringComparison.OrdinalIgnoreCase)) return;
            _current = v;
            Reset();
            Log.Info("Pack d'icones : " + (v ?? "aucun"));
            if (v != null) _ = EnsureWarm(v);
            RaiseChanged();
        }
    }

    /// <summary>Noms des packs installes (sous-dossiers de <see cref="PackFolder"/>), tries.</summary>
    public static IReadOnlyList<string> Available()
    {
        try
        {
            if (!Directory.Exists(PackFolder)) return [];
            return Directory.GetDirectories(PackFolder)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(n => n.Length > 0 && !n.StartsWith('.'))
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception ex) { Log.Error("IconPacks.Available", ex); return []; }
    }

    /// <summary>Ouvre le dossier des packs dans l'explorateur (le cree si besoin).</summary>
    public static void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(PackFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + PackFolder + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("IconPacks.OpenFolder", ex); }
    }

    /// <summary>
    /// Construit l'index du pack actif puis prechauffe le lecteur SVG, en arriere-plan
    /// (le tout premier SVG coute ~0,7 s de chargement de SharpVectors). Sans danger si appele plusieurs fois.
    /// </summary>
    public static Task WarmUpAsync()
    {
        var p = _current;
        return p == null ? Task.CompletedTask : EnsureWarm(p);
    }

    /// <summary>Vide les caches (a appeler si le contenu du dossier du pack a change). L'index est reconstruit au prochain besoin.</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            Interlocked.Increment(ref _generation);
            _index = null;
            _warmTask = null;
            _warmPack = null;
        }
        Cache.Clear();
        FileCache.Clear();
        SteamLibraries.Clear();
        Interlocked.Exchange(ref _logBudget, 0);
    }

    private static void RaiseChanged()
    {
        try { Changed?.Invoke(); } catch (Exception ex) { Log.Error("IconPacks.Changed", ex); }
    }

    private static Task EnsureWarm(string pack)
    {
        lock (Gate)
        {
            if (_warmTask != null && string.Equals(_warmPack, pack, StringComparison.OrdinalIgnoreCase)) return _warmTask;
            int gen = _generation;
            _warmPack = pack;
            return _warmTask = Task.Run(() =>
            {
                var idx = BuildIndex(pack);
                lock (Gate)
                    if (gen == _generation && string.Equals(_current, pack, StringComparison.OrdinalIgnoreCase)) _index = idx;
                WarmSvg();
                // des Find ont repondu « pas pret » pendant ce temps : on previent pour qu'ils redemandent
                if (gen == Volatile.Read(ref _generation) && Interlocked.Exchange(ref _missedWhileLoading, 0) == 1) RaiseChanged();
            });
        }
    }

    private static void WarmSvg()
    {
        if (_svgReady) return;
        try
        {
            const string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"4\" height=\"4\"><rect width=\"4\" height=\"4\" fill=\"#000\"/></svg>";
            lock (SvgGate)
            {
                using var reader = new FileSvgReader(SvgSettings());
                reader.Read(new MemoryStream(Encoding.UTF8.GetBytes(svg)))?.Freeze();
            }
        }
        catch (Exception ex) { Log.Error("IconPacks : prechauffage SVG", ex); }
        _svgReady = true;
    }

    private static bool OnUiThread()
    {
        try { return System.Windows.Application.Current?.Dispatcher.CheckAccess() == true; }
        catch { return false; }
    }

    /// <summary>
    /// Index du pack, pret a servir. Sur le fil d'interface on n'attend que tres peu : si l'index (ou SharpVectors)
    /// n'est pas encore pret, on renvoie null et <see cref="Changed"/> sera declenche quand il le sera.
    /// </summary>
    private static PackIndex? Ready(string pack)
    {
        var idx = _index;
        if (idx != null && _svgReady && string.Equals(idx.Pack, pack, StringComparison.OrdinalIgnoreCase)) return idx;
        var task = EnsureWarm(pack);
        bool ui = OnUiThread();
        try { task.Wait(ui ? 120 : 20_000); } catch { }
        idx = _index;
        if (idx != null && (_svgReady || !ui) && string.Equals(idx.Pack, pack, StringComparison.OrdinalIgnoreCase)) return idx;
        Interlocked.Exchange(ref _missedWhileLoading, 1);
        if (task.IsCompleted && Interlocked.Exchange(ref _missedWhileLoading, 0) == 1) RaiseChanged();
        return null;
    }

    // ---------------------------------------------------------------- recherche

    /// <summary>
    /// Icone du pack actif pour une appli. Tous les parametres sont optionnels : nom affiche (AppEntry.Name),
    /// nom du processus, AppId du menu Demarrer (AppUserModelID, chemin, steam://...), chemin de l'exe.
    /// <paramref name="size"/> = taille d'affichage en px (choix du PNG / de la taille du theme ; les SVG restent vectoriels).
    /// Renvoie null si aucun pack, pas d'icone, ou index pas encore pret (voir <see cref="Changed"/>).
    /// Resultat fige (Freeze), mis en cache (echecs compris), utilisable depuis n'importe quel thread.
    /// </summary>
    public static ImageSource? Find(string? appName, string? processName, string? appId, string? exePath, int size = 64)
    {
        string? pack = _current;
        if (pack == null) return null;
        if (string.IsNullOrWhiteSpace(appName) && string.IsNullOrWhiteSpace(processName)
            && string.IsNullOrWhiteSpace(appId) && string.IsNullOrWhiteSpace(exePath)) return null;

        int bucket = Bucket(size);
        string key = string.Concat(appName, "|", processName, "|", appId, "|", exePath, "|", bucket.ToString(CultureInfo.InvariantCulture)).ToLowerInvariant();
        if (Cache.TryGetValue(key, out var hit)) return hit?.Image;

        var idx = Ready(pack);
        if (idx == null) return null; // pas encore pret : pas mis en cache

        int gen = Volatile.Read(ref _generation);
        Hit? r = null;
        Query? q = null;
        try
        {
            q = BuildQuery(appName, processName, appId, exePath);
            r = Resolve(idx, q, bucket);
        }
        catch (Exception ex) { Log.Error("IconPacks.Find", ex); }

        if (Volatile.Read(ref _generation) == gen)
        {
            if (Cache.Count > 4000) Cache.Clear();
            Cache[key] = r;
            if (idx.ByName.Count > 0 && Interlocked.Increment(ref _logBudget) <= 40)
                Log.Info(r != null
                    ? $"Icone {pack} : {Label(appName, processName, appId)} -> {Path.GetFileName(r.File)} ({r.Via})"
                    : $"Icone {pack} : rien pour {Label(appName, processName, appId)} (essaye : {(q == null ? "-" : string.Join(", ", q.All.Take(10)))})");
        }
        return r?.Image;
    }

    /// <summary>Diagnostic : quel fichier du pack actif serait utilise pour cette appli, et pourquoi (attend l'index si besoin).</summary>
    public static string Explain(string? appName, string? processName, string? appId, string? exePath, int size = 64)
    {
        string? pack = _current;
        if (pack == null) return "aucun pack d'icônes actif";
        try { EnsureWarm(pack).Wait(30_000); } catch { }
        var idx = _index;
        if (idx == null || !string.Equals(idx.Pack, pack, StringComparison.OrdinalIgnoreCase)) return "index du pack pas prêt";
        if (idx.ByName.Count == 0) return $"pack « {pack} » vide ou introuvable ({idx.Root})";
        var q = BuildQuery(appName, processName, appId, exePath);
        var r = Resolve(idx, q, Bucket(size));
        return r == null
            ? "aucune icône (essayé : " + string.Join(", ", q.All) + ")"
            : $"{Path.GetRelativePath(idx.Root, r.File)} ({r.Via})";
    }

    private static string Label(string? a, string? p, string? id) =>
        string.Join(" | ", new[] { a, p, id }.Where(s => !string.IsNullOrWhiteSpace(s)));

    private static int Bucket(int size) => size <= 24 ? 24 : size <= 32 ? 32 : size <= 48 ? 48 : size <= 64 ? 64 : size <= 128 ? 128 : 256;

    /// <summary>Sources a essayer : A = fiables (processus, exe, nom, AppId), B = indices (morceaux d'AppId, dossier de l'exe, description).</summary>
    private sealed class Query
    {
        public readonly List<string> A = new(6), B = new(6);
        public string? ExePath;
        public bool DescriptionAdded;
        public IEnumerable<string> All => A.Concat(B);

        public void Add(List<string> list, string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return;
            s = s.Trim();
            if (s.Length < 2 || A.Contains(s, StringComparer.OrdinalIgnoreCase) || B.Contains(s, StringComparer.OrdinalIgnoreCase)) return;
            list.Add(s);
        }
    }

    private static readonly HashSet<string> IdStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "apps", "application", "main", "default", "launcher", "update", "client", "desktop", "microsoft", "windows", "com", "org", "net", "www",
        "squirrel", "exe", "x64", "x86", "win64", "win32", "autogenerated", "corporation", "corporationii", "inc", "ltd", "llc", "gmbh", "beta", "stable",
    };

    private static readonly HashSet<string> GenericDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "bin64", "bin32", "x64", "x86", "win64", "win32", "binaries", "program", "programs", "app", "apps", "application", "current", "release",
        "build", "dist", "common", "steamapps", "program files", "program files (x86)", "windows", "system32", "syswow64", "local", "roaming", "appdata",
        "users", "windowsapps", "resources", "game", "games", "launcher", "client", "runtime", "shipping", "retail", "live",
    };

    private static readonly Regex VersionDir = new(@"^(app-)?v?\d[\d.\-_]*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static Query BuildQuery(string? appName, string? processName, string? appId, string? exePath)
    {
        var q = new Query { ExePath = string.IsNullOrWhiteSpace(exePath) ? null : exePath.Trim() };

        // Steam : steam://rungameid/4000 ou ...\steamapps\common\GarrysMod\hl2.exe -> steam_icon_4000 (Papirus en a des centaines)
        string? steamId = SteamIdFromAppId(appId);
        string? installDir = SteamInstallDir(q.ExePath);
        if (steamId == null && installDir != null) steamId = SteamIdFromExe(q.ExePath!, installDir);
        if (steamId != null) q.Add(q.A, "steam_icon_" + steamId);

        q.Add(q.A, StripExe(processName));
        if (q.ExePath != null) q.Add(q.A, SafeFileName(q.ExePath));
        q.Add(q.A, installDir);
        q.Add(q.A, appName);
        AddAppId(q, appId);
        if (q.ExePath != null) q.Add(q.B, MeaningfulParentDir(q.ExePath));
        return q;
    }

    /// <summary>
    /// AppId du menu Demarrer : "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "{GUID}\Microsoft VS Code\Code.exe",
    /// "com.squirrel.Discord.Discord", "Chrome", "MSEdge", "Microsoft.Windows.Explorer", "steam://rungameid/4000"...
    /// </summary>
    private static void AddAppId(Query q, string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return;
        string id = appId.Trim();
        if (id.Contains("://") || id.StartsWith("Microsoft.AutoGenerated.", StringComparison.OrdinalIgnoreCase)) return;

        int bang = id.IndexOf('!');
        if (bang >= 0)
        {
            string entry = id[(bang + 1)..], family = id[..bang];
            int us = family.IndexOf('_');
            if (us > 0) family = family[..us];
            if (!IdStopWords.Contains(entry))
            {
                q.Add(q.A, entry);
                if (entry.Contains('.')) q.Add(q.B, entry.Split('.', StringSplitOptions.RemoveEmptyEntries).Last());
            }
            q.Add(q.A, family);
            AddParts(q, family);
            return;
        }
        if (id.Contains('\\') || id.Contains('/'))
        {
            q.Add(q.A, SafeFileName(id));
            q.Add(q.B, MeaningfulParentDir(id));
            return;
        }
        if (id.StartsWith('{')) return;
        q.Add(q.A, StripExe(id));
        if (id.Contains('.')) AddParts(q, StripExe(id)!);
    }

    private static void AddParts(Query q, string dotted)
    {
        foreach (var part in dotted.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length <= 2 || IdStopWords.Contains(part)) continue;
            q.Add(q.B, part);
            // "WindowsTerminal" -> "Terminal", "WindowsCalculator" -> "Calculator"
            if (part.Length > 9 && part.StartsWith("Windows", StringComparison.OrdinalIgnoreCase)) q.Add(q.B, part[7..]);
        }
    }

    private static string? StripExe(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
    }

    private static string? SafeFileName(string path)
    {
        try { return Path.GetFileNameWithoutExtension(path.TrimEnd('\\', '/')); } catch { return null; }
    }

    /// <summary>Dossier de l'exe s'il dit quelque chose ("Microsoft VS Code", "GarrysMod"), en sautant bin, x64, app-1.0.9...</summary>
    private static string? MeaningfulParentDir(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            for (int i = 0; i < 3 && !string.IsNullOrEmpty(dir); i++, dir = Path.GetDirectoryName(dir))
            {
                string n = Path.GetFileName(dir);
                if (n.Length < 2 || n.StartsWith('{') || n.EndsWith(':') || GenericDirs.Contains(n) || VersionDir.IsMatch(n)) continue;
                // paquet du Store : "Microsoft.WindowsTerminal_1.21.3231.0_x64__8wekyb3d8bbwe" -> "Microsoft.WindowsTerminal"
                int us = n.IndexOf('_');
                if (us > 0 && n.Contains("__")) n = n[..us];
                return n;
            }
        }
        catch { }
        return null;
    }

    // ---------------------------------------------------------------- Steam

    private static readonly Regex SteamRun = new(@"^steam://(?:rungameid|run|launch)/(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AcfAppId = new("\"appid\"\\s+\"(\\d+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AcfInstallDir = new("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private const string SteamCommon = @"\steamapps\common\";

    private static string? SteamIdFromAppId(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return null;
        var m = SteamRun.Match(appId.Trim());
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string? SteamInstallDir(string? exe)
    {
        if (exe == null) return null;
        int i = exe.Replace('/', '\\').IndexOf(SteamCommon, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        string rest = exe[(i + SteamCommon.Length)..];
        int s = rest.IndexOfAny(['\\', '/']);
        return s > 0 ? rest[..s] : null;
    }

    /// <summary>appmanifest_*.acf de la bibliotheque Steam : dossier d'installation -> appid (lu une fois par bibliotheque).</summary>
    private static string? SteamIdFromExe(string exe, string installDir)
    {
        try
        {
            string norm = exe.Replace('/', '\\');
            int i = norm.IndexOf(SteamCommon, StringComparison.OrdinalIgnoreCase);
            string steamapps = norm[..(i + @"\steamapps".Length)];
            var map = SteamLibraries.GetOrAdd(steamapps, static dir =>
            {
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "appmanifest_*.acf"))
                    {
                        string text = File.ReadAllText(f);
                        var id = AcfAppId.Match(text);
                        var inst = AcfInstallDir.Match(text);
                        if (id.Success && inst.Success) d[inst.Groups[1].Value] = id.Groups[1].Value;
                    }
                }
                catch { }
                return d;
            });
            return map.TryGetValue(installDir, out var appid) ? appid : null;
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- resolution

    private static Hit? Resolve(PackIndex idx, Query q, int bucket)
    {
        if (idx.ByName.Count == 0) return null;
        Hit? h;

        // 0) correspondances de l'utilisateur (icons\aliases.txt)
        if (idx.UserAliases.Count > 0)
            foreach (var s in q.All)
                if (idx.UserAliases.TryGetValue(Letters(s), out var names) && (h = TryNames(idx, names, bucket, "aliases.txt « " + s + " »")) != null) return h;

        // 1) sources fiables : alias Windows -> freedesktop, puis nom direct, puis nom sans ponctuation
        if ((h = Pass(idx, q.A, bucket)) != null) return h;

        // 2) indices : morceaux d'AppId, dossier de l'exe, puis description de l'exe ("Code.exe" -> "Visual Studio Code")
        if ((h = Pass(idx, q.B, bucket)) != null) return h;
        if (!q.DescriptionAdded && q.ExePath != null)
        {
            q.DescriptionAdded = true;
            int before = q.B.Count;
            try
            {
                if (File.Exists(q.ExePath))
                {
                    var vi = FileVersionInfo.GetVersionInfo(q.ExePath);
                    q.Add(q.B, vi.FileDescription);
                    q.Add(q.B, vi.ProductName);
                }
            }
            catch { }
            if (q.B.Count > before && (h = Pass(idx, q.B.Skip(before).ToList(), bucket)) != null) return h;
        }

        // 3) alias par prefixe ("IntelliJ IDEA Community Edition 2024.1" -> intellijidea), seulement sur les sources fiables
        foreach (var s in q.A)
        {
            string l = Letters(s);
            if (l.Length < 6) continue;
            string? best = null;
            foreach (var k in AliasPrefixes)
                if (l.StartsWith(k, StringComparison.Ordinal) && (best == null || k.Length > best.Length)) best = k;
            if (best != null && (h = TryNames(idx, Aliases[best], bucket, "alias « " + best + " »")) != null) return h;
        }

        // 4) noms secondaires du pack : icones Wine ("09BE_EpicGamesLauncher.0"), lutris_garrys-mod, appimagekit-xxx
        foreach (var s in q.All)
            if (idx.Weak.TryGetValue(Letters(s), out var weakKey) && (h = TryKey(idx, weakKey, bucket, "nom secondaire « " + s + " »")) != null) return h;

        // 5) derniers recours (hl2 -> garrysmod / steam...)
        foreach (var s in q.All)
            if (FallbackAliases.TryGetValue(Letters(s), out var names) && (h = TryNames(idx, names, bucket, "repli « " + s + " »")) != null) return h;
        return null;
    }

    private static Hit? Pass(PackIndex idx, List<string> sources, int bucket)
    {
        Hit? h;
        foreach (var s in sources)
            if (Aliases.TryGetValue(Letters(s), out var names) && (h = TryNames(idx, names, bucket, "alias « " + s + " »")) != null) return h;
        foreach (var s in sources)
            foreach (var v in Variants(s))
                if ((h = TryKey(idx, v, bucket, "nom « " + s + " »")) != null) return h;
        foreach (var s in sources)
        {
            string l = Letters(s);
            if (l.Length >= 3 && idx.ByLetters.TryGetValue(l, out var key) && (h = TryKey(idx, key, bucket, "nom approché « " + s + " »")) != null) return h;
        }
        return null;
    }

    private static Hit? TryNames(PackIndex idx, string[] names, int bucket, string via)
    {
        foreach (var n in names)
            if (TryKey(idx, Normalize(n), bucket, via) is { } h) return h;
        return null;
    }

    private static Hit? TryKey(PackIndex idx, string key, int bucket, string via)
    {
        if (key.Length == 0 || !idx.ByName.TryGetValue(key, out var cands)) return null;
        foreach (var c in cands.Count == 1 ? cands : cands.OrderByDescending(c => Rank(c, bucket)).ToList())
            if (Load(idx, c, bucket) is { } img) return new Hit(c.Path, via, img);
        return null;
    }

    // ---------------------------------------------------------------- normalisation

    private static readonly Regex Parens = new(@"\s*[\(\[].*?[\)\]]\s*", RegexOptions.Compiled);
    private static readonly Regex TrailingVersion = new(@"[\s\-_]+v?\d[\d.]*$", RegexOptions.Compiled);
    private static readonly Regex Dashes = new(@"-{2,}", RegexOptions.Compiled);

    /// <summary>Cle d'index : minuscules, espaces/underscores -> '-', sans ".exe", sans ™ ® © ni apostrophes.</summary>
    internal static string Normalize(string s)
    {
        s = s.Trim().ToLowerInvariant();
        if (s.EndsWith(".exe", StringComparison.Ordinal)) s = s[..^4];
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c is '™' or '®' or '©' or '\'' or '’' or '"') continue;
            sb.Append(c is ' ' or '_' or '\t' ? '-' : c);
        }
        return Dashes.Replace(sb.ToString(), "-").Trim('-');
    }

    private static IEnumerable<string> Variants(string raw)
    {
        string n = Normalize(raw);
        if (n.Length > 0) yield return n;
        string noAccent = StripAccents(n);
        if (noAccent != n) yield return noAccent;
        string cleaned = Normalize(TrailingVersion.Replace(Parens.Replace(raw, " "), ""));
        if (cleaned.Length > 0 && cleaned != n)
        {
            yield return cleaned;
            string ca = StripAccents(cleaned);
            if (ca != cleaned) yield return ca;
        }
    }

    private static string StripAccents(string s)
    {
        string d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (char c in d) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Lettres et chiffres seulement, minuscules, sans accents ni ".exe" ; '+' = "plus" (Notepad++, Disney+).</summary>
    internal static string Letters(string s)
    {
        s = StripAccents(s.Trim().ToLowerInvariant());
        if (s.EndsWith(".exe", StringComparison.Ordinal)) s = s[..^4];
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else if (c == '+') sb.Append("plus");
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- alias Windows -> freedesktop (table : IconAliases.cs)

    private static readonly Dictionary<string, string[]> Aliases = BuildAliases(IconAliases.Table);
    private static readonly Dictionary<string, string[]> FallbackAliases = BuildAliases(IconAliases.Fallbacks);
    private static readonly string[] AliasPrefixes = Aliases.Keys.Where(k => k.Length >= 6).ToArray();

    private static Dictionary<string, string[]> BuildAliases((string[] Keys, string[] Names)[] table)
    {
        var d = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (keys, names) in table)
            foreach (var k in keys)
            {
                string l = Letters(k);
                if (l.Length == 0) continue;
                d[l] = d.TryGetValue(l, out var old) ? old.Concat(names).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : names;
            }
        return d;
    }

    /// <summary>icons\aliases.txt puis &lt;pack&gt;\aliases.txt : « appli = icone1, icone2 » (# = commentaire). Le pack l'emporte.</summary>
    private static Dictionary<string, string[]> LoadUserAliases(string packRoot)
    {
        var d = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var file in new[] { Path.Combine(PackFolder, "aliases.txt"), Path.Combine(packRoot, "aliases.txt") })
        {
            try
            {
                if (!File.Exists(file)) continue;
                foreach (var raw in File.ReadLines(file))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] is '#' or ';') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = Letters(line[..eq]);
                    var names = line[(eq + 1)..].Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(n => n.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n)
                        .Where(n => n.Length > 0).ToArray();
                    if (key.Length > 0 && names.Length > 0) d[key] = names;
                }
            }
            catch (Exception ex) { Log.Error("IconPacks : lecture de " + file, ex); }
        }
        return d;
    }

    // ---------------------------------------------------------------- index d'un pack

    private enum Kind : byte { Svg, Png, Ico }

    private sealed class Cand
    {
        public required string Path { get; init; }
        public required Kind Kind { get; init; }
        public required bool Apps { get; init; }
        public bool Scalable { get; init; }
        public int Size { get; set; } // 0 = inconnue (pack a plat)
    }

    private sealed class PackIndex
    {
        public required string Pack { get; init; }
        public required string Root { get; init; }
        public Dictionary<string, List<Cand>> ByName { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> ByLetters { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Weak { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string[]> UserAliases { get; set; } = new(StringComparer.Ordinal);
    }

    private static readonly Regex SizeDir = new(@"^(\d{1,4})(?:x(\d{1,4}))?(?:@(\d)x)?$", RegexOptions.Compiled);
    private static readonly Regex WineName = new(@"^[0-9a-f]{4}-(.+?)\.\d+$", RegexOptions.Compiled);
    private static readonly string[] WeakPrefixes = ["lutris-", "appimagekit-", "bottles-", "wine-"];

    // contextes freedesktop sans icones d'applis (monochromes, types de fichiers, etats...)
    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "actions", "animations", "emblems", "emotes", "mimetypes", "mimes", "panel", "status", "stock", "symbolic", "intl", "cursors",
    };

    private static bool IsAppsDir(string d) => d.Equals("apps", StringComparison.OrdinalIgnoreCase) || d.Equals("applications", StringComparison.OrdinalIgnoreCase);

    private static PackIndex BuildIndex(string pack)
    {
        var sw = Stopwatch.StartNew();
        string root = Path.Combine(PackFolder, pack);
        var idx = new PackIndex { Pack = pack, Root = root };
        if (!Directory.Exists(root)) { Log.Info($"Pack d'icones introuvable : {root}"); return idx; }
        idx.UserAliases = LoadUserAliases(root);

        var files = new List<(string Path, string[] Dirs, Kind Kind, bool Apps)>();
        bool themed = false;
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6, AttributesToSkip = FileAttributes.System };
            foreach (var f in Directory.EnumerateFiles(root, "*", opts))
            {
                Kind kind;
                if (f.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) kind = Kind.Svg;
                else if (f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) kind = Kind.Png;
                else if (f.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) kind = Kind.Ico;
                else continue;
                string relDir = Path.GetRelativePath(root, Path.GetDirectoryName(f) ?? root);
                string[] dirs = relDir == "." ? [] : relDir.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (dirs.Any(d => d.StartsWith('.') || SkipDirs.Contains(d))) continue;
                bool apps = dirs.Any(IsAppsDir);
                themed |= apps;
                files.Add((f, dirs, kind, apps));
                if (files.Count > 400_000) break;
            }
        }
        catch (Exception ex) { Log.Error("IconPacks : lecture du pack " + pack, ex); }

        foreach (var (path, dirs, kind, apps) in files)
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            if (stem.EndsWith("-symbolic", StringComparison.OrdinalIgnoreCase)) continue;
            string key = Normalize(stem);
            if (key.Length == 0) continue;
            int size = 0;
            bool scalable = false;
            foreach (var d in dirs)
            {
                if (d.Equals("scalable", StringComparison.OrdinalIgnoreCase)) { scalable = true; continue; }
                var m = SizeDir.Match(d);
                if (!m.Success) continue;
                int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int scale = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : 1;
                size = Math.Max(size, n * scale);
            }
            if (!idx.ByName.TryGetValue(key, out var list)) idx.ByName[key] = list = new List<Cand>(1);
            // pack a plat : tout compte comme appli ; theme : apps/ d'abord, places/devices/categories en secours
            list.Add(new Cand { Path = path, Kind = kind, Apps = apps || !themed, Scalable = scalable, Size = size });
        }

        foreach (var (key, list) in idx.ByName)
        {
            string l = Letters(key);
            if (l.Length == 0) continue;
            if (!idx.ByLetters.TryGetValue(l, out var other) || (!idx.ByName[other].Any(c => c.Apps) && list.Any(c => c.Apps)))
                idx.ByLetters[l] = key;
        }
        foreach (var key in idx.ByName.Keys)
        {
            string? rest = null;
            var m = WineName.Match(key);
            if (m.Success) rest = m.Groups[1].Value;
            else
                foreach (var p in WeakPrefixes)
                    if (key.StartsWith(p, StringComparison.Ordinal) && key.Length > p.Length + 2) { rest = key[p.Length..]; break; }
            if (rest == null) continue;
            string l = Letters(rest);
            if (l.Length >= 3 && !idx.ByLetters.ContainsKey(l)) idx.Weak.TryAdd(l, key);
        }

        Log.Info($"Pack d'icones {pack} : {idx.ByName.Count} icones indexees ({files.Count} fichiers, {(themed ? "theme freedesktop" : "a plat")}"
                 + (idx.UserAliases.Count > 0 ? $", {idx.UserAliases.Count} alias perso" : "") + $") en {sw.ElapsedMilliseconds} ms");
        return idx;
    }

    /// <summary>Preference : dossier apps, puis SVG (taille du theme la plus proche au-dessus), puis PNG/ICO assez grand pour l'ecran.</summary>
    private static int Rank(Cand c, int bucket)
    {
        int s = c.Apps ? 1_000_000 : 0;
        if (c.Kind == Kind.Svg)
        {
            s += 500_000;
            if (c.Scalable || c.Size == 0) s += 900;
            else if (c.Size >= bucket) s += 1000 - Math.Min(c.Size - bucket, 99);
            else s += 300 + c.Size;
            return s;
        }
        if (c.Size == 0) c.Size = c.Kind == Kind.Png ? PngWidth(c.Path) : 256;
        int want = bucket * 2; // ecrans a 150-200 %
        s += c.Size >= want ? 200_000 - Math.Min(c.Size - want, 9999) : 100_000 + c.Size;
        return s;
    }

    private static int PngWidth(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 32);
            Span<byte> h = stackalloc byte[24];
            if (fs.Read(h) < 24 || h[0] != 0x89 || h[1] != (byte)'P') return 1;
            return Math.Max(1, (h[16] << 24) | (h[17] << 16) | (h[18] << 8) | h[19]);
        }
        catch { return 1; }
    }

    // ---------------------------------------------------------------- chargement des images

    private static ImageSource? Load(PackIndex idx, Cand c, int bucket)
    {
        string fkey = c.Kind == Kind.Svg ? c.Path : c.Path + "|" + bucket.ToString(CultureInfo.InvariantCulture);
        if (FileCache.TryGetValue(fkey, out var img)) return img;
        img = null;
        try
        {
            string? real = FollowTextLinks(c.Path, idx);
            if (real != null)
                img = Path.GetExtension(real).ToLowerInvariant() switch
                {
                    ".svg" => LoadSvg(real),
                    ".png" => LoadPng(real, bucket),
                    ".ico" => LoadIco(real, bucket),
                    _ => null,
                };
        }
        catch (Exception ex) { Log.Error("IconPacks : icone illisible " + c.Path, ex); }
        if (FileCache.Count > 3000) FileCache.Clear();
        FileCache[fkey] = img;
        return img;
    }

    /// <summary>
    /// Liens symboliques Linux extraits sur Windows : petit fichier texte (&lt; 300 octets, ne commence pas par '&lt;')
    /// qui contient le nom ou le chemin relatif de la cible ("brave-browser.svg", "../../48x48/apps/foo.svg").
    /// Renvoie le vrai fichier, ou null si le lien est casse.
    /// </summary>
    private static string? FollowTextLinks(string path, PackIndex? idx)
    {
        for (int hop = 0; hop < 10; hop++)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length == 0) return null;
            if (fi.Length >= 300) return path;
            byte[] b = File.ReadAllBytes(path);
            int i = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF ? 3 : 0;
            while (i < b.Length && b[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') i++;
            if (i >= b.Length) return null;
            if (b[i] == '<' || b[0] == 0x89 || (b[0] == 0x1F && b.Length > 1 && b[1] == 0x8B) || (b.Length > 3 && b[0] == 0 && b[1] == 0 && b[2] == 1)) return path;

            string target = Encoding.UTF8.GetString(b, i, b.Length - i).Trim().Trim('\0').Trim();
            if (target.Length == 0 || target.Contains('\n') || target.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
            target = target.Replace('/', Path.DirectorySeparatorChar);
            string dir = fi.DirectoryName ?? "";
            string? next = null;
            try
            {
                string direct = Path.GetFullPath(Path.Combine(dir, target));
                if (File.Exists(direct)) next = direct;
                else
                {
                    // pack aplati : "../../48x48/apps/foo.svg" se trouve juste a cote ; nom sans extension : meme extension que le lien
                    string name = Path.GetFileName(target);
                    if (!Path.HasExtension(name)) name += fi.Extension;
                    string beside = Path.Combine(dir, name);
                    if (File.Exists(beside)) next = beside;
                    else if (idx != null && idx.ByName.TryGetValue(Normalize(Path.GetFileNameWithoutExtension(name)), out var cands))
                        next = cands.Select(c => c.Path).FirstOrDefault(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase));
                }
            }
            catch { return null; }
            if (next == null || next.Equals(path, StringComparison.OrdinalIgnoreCase)) return null;
            path = next;
        }
        return null;
    }

    private static WpfDrawingSettings SvgSettings() => new()
    {
        IncludeRuntime = false,
        TextAsGeometry = true,
        OptimizePath = true,
        // garde la toile du SVG (64x64) : icones toutes a la meme echelle, ombre et marges respectees
        EnsureViewboxSize = true,
        EnsureViewboxPosition = true,
    };

    private static ImageSource? LoadSvg(string path)
    {
        DrawingGroup? dg;
        // SharpVectors n'est pas garanti sur en acces concurrent (surtout a l'initialisation) : un SVG a la fois
        lock (SvgGate)
        {
            using var reader = new FileSvgReader(SvgSettings());
            dg = reader.Read(path);
        }
        if (dg == null || dg.Bounds.IsEmpty || dg.Bounds.Width < 0.5 || dg.Bounds.Height < 0.5) return null;
        if (dg.CanFreeze) dg.Freeze();
        var di = new DrawingImage(dg);
        di.Freeze();
        return di;
    }

    private static ImageSource? LoadPng(string path, int bucket)
    {
        var bytes = File.ReadAllBytes(path);
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        int want = Math.Max(48, bucket * 2);
        if (bytes.Length > 24 && bytes[0] == 0x89 && ((bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19]) > want)
            bi.DecodePixelWidth = want; // evite de garder du 512 px en memoire pour une icone de 24 px
        bi.StreamSource = new MemoryStream(bytes);
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    private static ImageSource? LoadIco(string path, int bucket)
    {
        using var ms = new MemoryStream(File.ReadAllBytes(path));
        var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        int want = bucket * 2;
        var frames = dec.Frames.OrderBy(f => f.PixelWidth).ThenByDescending(f => f.Format.BitsPerPixel).ToList();
        BitmapFrame? frame = frames.FirstOrDefault(f => f.PixelWidth >= want) ?? frames.LastOrDefault();
        if (frame == null) return null;
        if (frame.CanFreeze) frame.Freeze();
        return frame;
    }

    // ---------------------------------------------------------------- telechargement de Papirus

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("WenexaShell/1.0");
        return h;
    }

    private const string PapirusRepo = "PapirusDevelopmentTeam/papirus-icon-theme";

    // Dans le depot, Papirus-Dark/64x64 est un lien vers ../Papirus/64x64 : on prend le premier vrai dossier trouve.
    private static readonly string[] PapirusSources =
    [
        "Papirus-Dark/64x64/apps/", "Papirus/64x64/apps/", "Papirus-Dark/48x48/apps/", "Papirus/48x48/apps/",
    ];

    // quelques icones hors apps/ utiles au shell (corbeille, dossier personnel)
    private static readonly string[] PapirusExtras = ["user-trash", "user-trash-full", "user-home", "folder", "user-desktop", "folder-download"];

    /// <summary>
    /// Telecharge le theme Papirus depuis GitHub et installe ses icones d'applications (SVG 64 px, liens resolus)
    /// a plat dans icons\Papirus. Renvoie null si tout va bien, sinon un message d'erreur en francais.
    /// </summary>
    public static Task<string?> DownloadPapirusAsync(IProgress<string>? progress, CancellationToken ct = default)
        => Task.Run(() => DownloadPapirusCoreAsync(progress, ct), ct);

    private static async Task<string?> DownloadPapirusCoreAsync(IProgress<string>? progress, CancellationToken ct)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "WenexaShell-papirus-" + Guid.NewGuid().ToString("N")[..8]);
        string zipPath = Path.Combine(tempRoot, "papirus.zip");
        string staging = Path.Combine(PackFolder, ".papirus-" + Guid.NewGuid().ToString("N")[..8]);
        string dest = Path.Combine(PackFolder, "Papirus");
        try
        {
            Directory.CreateDirectory(tempRoot);
            Directory.CreateDirectory(PackFolder);

            // 1) adresse de l'archive (derniere version publiee, sinon la branche master)
            progress?.Report("Recherche de la dernière version de Papirus…");
            string url = $"https://github.com/{PapirusRepo}/archive/refs/heads/master.zip";
            string version = "master";
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{PapirusRepo}/releases/latest");
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var resp = await Http.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("zipball_url", out var z) && z.GetString() is { Length: > 0 } zu) url = zu;
                    if (doc.RootElement.TryGetProperty("tag_name", out var t) && t.GetString() is { Length: > 0 } tag) version = tag;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error("Papirus : API GitHub", ex); }

            // 2) telechargement
            progress?.Report($"Téléchargement de Papirus {version}…");
            try
            {
                using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!resp.IsSuccessStatusCode) return $"Téléchargement impossible (GitHub a répondu {(int)resp.StatusCode}).";
                long? total = resp.Content.Headers.ContentLength;
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
                var buf = new byte[1 << 16];
                long done = 0, lastReport = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if (done - lastReport >= 2 << 20)
                    {
                        lastReport = done;
                        progress?.Report(total is > 0
                            ? $"Téléchargement… {done >> 20} / {total.Value >> 20} Mo"
                            : $"Téléchargement… {done >> 20} Mo");
                    }
                }
            }
            catch (HttpRequestException ex) { Log.Error("Papirus : telechargement", ex); return "Pas de connexion à GitHub : " + ex.Message; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return "Le téléchargement a pris trop de temps (délai dépassé)."; }

            // 3) extraction du seul dossier d'icones d'applications, dans un dossier temporaire
            progress?.Report("Extraction des icônes d'applications…");
            int count;
            try { count = ExtractPapirusApps(zipPath, staging, progress, ct); }
            catch (InvalidDataException ex) { Log.Error("Papirus : archive", ex); return "L'archive téléchargée est abîmée, réessaie."; }
            if (count < 0) return "Archive Papirus inattendue : dossier des icônes d'applications introuvable.";
            if (count == 0) return "Aucune icône trouvée dans l'archive Papirus.";

            // 4) remplacement de l'ancien pack (on garde son aliases.txt s'il y en a un)
            progress?.Report("Installation…");
            string? old = null;
            if (Directory.Exists(dest))
            {
                string userAliases = Path.Combine(dest, "aliases.txt");
                if (File.Exists(userAliases)) File.Copy(userAliases, Path.Combine(staging, "aliases.txt"), true);
                old = Path.Combine(PackFolder, ".papirus-old-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.Move(dest, old);
            }
            Directory.Move(staging, dest);
            if (old != null) TryDelete(old);

            if (string.Equals(_current, "Papirus", StringComparison.OrdinalIgnoreCase)) { Reset(); _ = EnsureWarm("Papirus"); }
            Log.Info($"Papirus {version} installe : {count} icones dans {dest}");
            progress?.Report($"Papirus installé : {count} icônes.");
            RaiseChanged();
            return null;
        }
        catch (OperationCanceledException) { return "Téléchargement annulé."; }
        catch (UnauthorizedAccessException ex) { Log.Error("Papirus", ex); return "Accès refusé au dossier des icônes : " + ex.Message; }
        catch (IOException ex) { Log.Error("Papirus", ex); return "Erreur disque pendant l'installation : " + ex.Message; }
        catch (Exception ex) { Log.Error("Papirus", ex); return "Installation de Papirus impossible : " + ex.Message; }
        finally
        {
            TryDelete(tempRoot);
            TryDelete(staging);
        }
    }

    /// <summary>
    /// Extrait les icones d'applis (liens symboliques resolus : de vrais SVG, pas de « faux liens ») a plat dans
    /// <paramref name="outDir"/>. Renvoie le nombre d'icones distinctes, -1 = dossier introuvable.
    /// </summary>
    private static int ExtractPapirusApps(string zipPath, string outDir, IProgress<string>? progress, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(zipPath);

        // chemins sans le dossier racine de l'archive ("PapirusDevelopmentTeam-papirus-icon-theme-xxxx/")
        var map = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var e in zip.Entries)
        {
            string full = e.FullName.Replace('\\', '/');
            int slash = full.IndexOf('/');
            if (slash < 0 || slash == full.Length - 1) continue;
            map[full[(slash + 1)..]] = e;
        }

        string? srcDir = null;
        foreach (var cand in PapirusSources)
        {
            int real = map.Keys.Count(k => k.StartsWith(cand, StringComparison.Ordinal) && k.Length > cand.Length);
            if (real >= 50) { srcDir = cand; break; }
        }
        if (srcDir == null) return -1;
        string placesDir = srcDir[..^"apps/".Length] + "places/";

        Directory.CreateDirectory(outDir);
        // NTFS ignore la casse : "Zoom.svg" et "zoom.svg" sont le meme fichier
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var invalid = Path.GetInvalidFileNameChars();
        foreach (var (rel, entry) in map)
        {
            ct.ThrowIfCancellationRequested();
            string name;
            if (rel.StartsWith(srcDir, StringComparison.Ordinal)) name = rel[srcDir.Length..];
            else if (rel.StartsWith(placesDir, StringComparison.Ordinal)
                     && Array.IndexOf(PapirusExtras, Path.GetFileNameWithoutExtension(rel[placesDir.Length..])) >= 0) name = rel[placesDir.Length..];
            else continue;
            if (name.Length == 0 || name.Contains('/') || name.IndexOfAny(invalid) >= 0 || name.StartsWith('.')) continue;
            string ext = Path.GetExtension(name).ToLowerInvariant();
            if (ext is not (".svg" or ".png")) continue;
            if (written.Contains(name)) continue;

            var target = ResolveZipLink(map, rel, entry);
            if (target == null || target.Length == 0 || target.Length > 4 << 20) continue;

            string outPath = Path.Combine(outDir, name);
            using (var s = target.Open())
            using (var f = File.Create(outPath))
                s.CopyTo(f);
            written.Add(name);
            if (written.Count % 1000 == 0) progress?.Report($"Extraction… {written.Count} icônes");
        }

        // licence GPL de Papirus, a garder avec les icones
        if (map.TryGetValue("LICENSE", out var lic) && !IsZipSymlink(lic))
            try { lic.ExtractToFile(Path.Combine(outDir, "LICENSE.txt"), true); } catch { }
        return written.Count;
    }

    private static bool IsZipSymlink(ZipArchiveEntry e) => ((e.ExternalAttributes >> 16) & 0xF000) == 0xA000;

    /// <summary>Suit les liens symboliques stockes dans l'archive (le contenu d'un lien = chemin relatif de la cible).</summary>
    private static ZipArchiveEntry? ResolveZipLink(Dictionary<string, ZipArchiveEntry> map, string rel, ZipArchiveEntry entry)
    {
        for (int hop = 0; hop < 12; hop++)
        {
            if (!IsZipSymlink(entry)) return entry;
            if (entry.Length > 1024) return null;
            string link;
            using (var s = entry.Open())
            using (var r = new StreamReader(s, Encoding.UTF8))
                link = r.ReadToEnd().Trim();
            if (link.Length == 0) return null;
            string? next = CombineZipPath(rel, link);
            if (next == null || !map.TryGetValue(next, out var e2)) return null;
            rel = next;
            entry = e2;
        }
        return null;
    }

    private static string? CombineZipPath(string from, string link)
    {
        if (link.StartsWith('/')) return null;
        var parts = from.Split('/').ToList();
        parts.RemoveAt(parts.Count - 1); // dossier du lien
        foreach (var p in link.Split('/'))
        {
            if (p.Length == 0 || p == ".") continue;
            if (p == "..") { if (parts.Count == 0) return null; parts.RemoveAt(parts.Count - 1); }
            else parts.Add(p);
        }
        return string.Join('/', parts);
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); else if (File.Exists(dir)) File.Delete(dir); }
        catch (Exception ex) { Log.Error("IconPacks : nettoyage " + dir, ex); }
    }
}
