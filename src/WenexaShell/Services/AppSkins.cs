using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Habille Spotify et Discord aux couleurs du shell SANS outil externe (ni Spicetify, ni Vencord).
/// Spotify : une feuille wenexa.css ajoutee dans xpui.spa (ou dans le dossier xpui deja extrait).
/// Discord : quelques lignes en tete de discord_desktop_core\index.js qui injectent skins\discord.css
/// dans chaque fenetre et le rechargent a chaud. Tout est sauvegarde, reversible, et reapplique apres
/// une mise a jour des applis (EnsureAfterUpdate). A appeler hors du thread de l'interface :
/// la reecriture de xpui.spa (~13 Mo) prend environ une seconde.
/// </summary>
public static class AppSkins
{
    private const string Marker = "wenexa-skin";
    private const string LinkTag = "<link rel=\"stylesheet\" href=\"wenexa.css\"><!-- wenexa-skin -->";
    private const string CssEntry = "wenexa.css";
    private const string JsBegin = "// wenexa-skin:begin";
    private const string JsEnd = "// wenexa-skin:end";
    private static readonly UTF8Encoding Utf8 = new(false);
    private static readonly object Gate = new();

    // une modification qui n'a pas pu etre ecrite (fichier verrouille par Spotify ouvert) : on reessaie plus tard
    private static bool _spotifyPending, _spotifyRestorePending;
    // fichiers deja verifies par EnsureAfterUpdate : chemin -> (date, taille)
    private static readonly Dictionary<string, (DateTime, long)> Checked = new(StringComparer.OrdinalIgnoreCase);

    private static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    // ================================================================== Spotify

    private static string SpotifyDir => Path.Combine(Roaming, "Spotify");
    private static string SpotifyExe => Path.Combine(SpotifyDir, "Spotify.exe");
    private static string SpaFile => Path.Combine(SpotifyDir, "Apps", "xpui.spa");
    private static string XpuiIndex => Path.Combine(SpotifyDir, "Apps", "xpui", "index.html");
    private static string SpotifyBackupDir => Path.Combine(Paths.DataDir, "backup", "spotify");

    /// <summary>Spotify installe (version du site ou du Microsoft Store).</summary>
    public static bool SpotifyInstalled
    {
        get { try { return File.Exists(SpotifyExe) || SpotifyIsStore; } catch { return false; } }
    }

    /// <summary>Seule la version du Microsoft Store est presente (non prise en charge).</summary>
    public static bool SpotifyIsStore
    {
        get
        {
            try
            {
                if (File.Exists(SpotifyExe)) return false;
                var pk = Path.Combine(Local, "Packages");
                return Directory.Exists(pk) && Directory.EnumerateDirectories(pk, "SpotifyAB.SpotifyMusic_*").Any();
            }
            catch { return false; }
        }
    }

    private static bool SpotifyRunning()
    {
        try
        {
            var ps = Process.GetProcessesByName("Spotify");
            bool r = ps.Length > 0;
            foreach (var p in ps) p.Dispose();
            return r;
        }
        catch { return false; }
    }

    private static string SpotifyVersion()
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(SpotifyExe).FileVersion;
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        }
        catch { }
        try { return File.GetLastWriteTimeUtc(SpotifyExe).Ticks.ToString(); } catch { return "inconnue"; }
    }

    /// <summary>
    /// Applique les couleurs a Spotify. Renvoie un message pour l'utilisateur (info ou erreur),
    /// ou null si rien n'a change.
    /// </summary>
    public static string? ApplySpotify(Palette p)
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(SpotifyExe))
                    return SpotifyIsStore
                        ? "Spotify du Microsoft Store n'est pas pris en charge : installe la version du site spotify.com pour l'habiller."
                        : "Spotify est introuvable.";
                if (SpotifyExe.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
                    return "Spotify du Microsoft Store n'est pas pris en charge.";

                bool hasSpa = File.Exists(SpaFile), hasDir = File.Exists(XpuiIndex);
                if (!hasSpa && !hasDir) return "Interface de Spotify introuvable (Apps\\xpui.spa).";

                string css = SpotifyCss(p), version = SpotifyVersion();
                bool changed = false, locked = false;
                if (hasSpa)
                {
                    var r = PatchSpa(SpaFile, css, SpotifyBackupDir, version);
                    if (r == PatchResult.Locked) locked = true;
                    else if (r == PatchResult.Changed) changed = true;
                    else if (r == PatchResult.Failed) return "Impossible d'habiller Spotify (fichier xpui.spa inattendu, rien n'a ete modifie).";
                }
                if (hasDir)
                {
                    var r = PatchXpuiFolder(Path.GetDirectoryName(XpuiIndex)!, css, SpotifyBackupDir, version);
                    if (r == PatchResult.Locked) locked = true;
                    else if (r == PatchResult.Changed) changed = true;
                    else if (r == PatchResult.Failed) return "Impossible d'habiller Spotify (dossier xpui inattendu, rien n'a ete modifie).";
                }
                _spotifyRestorePending = false;
                _spotifyPending = locked;
                if (locked)
                    return "Spotify est ouvert : ses couleurs seront appliquees des qu'il sera ferme, puis au prochain demarrage.";
                if (!changed) return null;
                Log.Info("Spotify habille aux couleurs du shell (version " + version + ")");
                return SpotifyRunning()
                    ? "Spotify prendra les couleurs au prochain démarrage."
                    : "Couleurs appliquées à Spotify.";
            }
            catch (Exception ex)
            {
                Log.Error("Habillage Spotify", ex);
                return "Erreur pendant l'habillage de Spotify : " + ex.Message;
            }
        }
    }

    /// <summary>Remet l'interface d'origine de Spotify.</summary>
    public static void RestoreSpotify()
    {
        lock (Gate)
        {
            try
            {
                _spotifyPending = false;
                bool locked = false;
                if (File.Exists(SpaFile))
                {
                    var r = RestoreSpa(SpaFile, SpotifyBackupDir, File.Exists(SpotifyExe) ? SpotifyVersion() : "");
                    if (r == PatchResult.Locked) locked = true;
                }
                var dir = Path.GetDirectoryName(XpuiIndex)!;
                if (File.Exists(XpuiIndex) && UnpatchXpuiFolder(dir) == PatchResult.Locked) locked = true;
                _spotifyRestorePending = locked;
                Log.Info(locked ? "Spotify ouvert : retour aux couleurs d'origine des sa fermeture" : "Spotify remis comme avant");
            }
            catch (Exception ex) { Log.Error("Retour de Spotify", ex); }
        }
    }

    internal enum PatchResult { NoChange, Changed, Locked, Failed }

    /// <summary>Ajoute (ou met a jour) wenexa.css dans une archive xpui.spa. Ecrit dans un fichier temporaire, verifie, puis remplace.</summary>
    internal static PatchResult PatchSpa(string spa, string css, string backupDir, string version)
    {
        // etat actuel : deja a jour ?
        string? html, oldCss;
        int count;
        using (var z = ZipFile.OpenRead(spa))
        {
            html = ReadEntry(z, "index.html");
            oldCss = ReadEntry(z, CssEntry);
            count = z.Entries.Count;
        }
        if (html == null) { Log.Info("xpui.spa sans index.html : habillage ignore"); return PatchResult.Failed; }
        bool patched = html.Contains(Marker);
        if (patched && oldCss == css) return PatchResult.NoChange;

        BackupSpa(spa, backupDir, version, patched);

        var tmp = spa + ".wenexa.tmp";
        try
        {
            TryDelete(tmp);
            File.Copy(spa, tmp, true);
            using (var z = ZipFile.Open(tmp, ZipArchiveMode.Update))
            {
                WriteEntry(z, CssEntry, css);
                if (!patched) WriteEntry(z, "index.html", InjectLink(html));
            }
            int expected = count + (oldCss == null ? 1 : 0);
            if (!VerifySpa(tmp, css, expected)) { Log.Info("xpui.spa modifie illisible : rien n'est remplace"); TryDelete(tmp); return PatchResult.Failed; }
            return Replace(tmp, spa) ? PatchResult.Changed : PatchResult.Locked;
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    /// <summary>Sauvegarde xpui.spa d'origine une fois par version de Spotify.exe.</summary>
    private static void BackupSpa(string spa, string backupDir, string version, bool currentIsPatched)
    {
        var bak = Path.Combine(backupDir, "xpui.spa");
        var ver = Path.Combine(backupDir, "version.txt");
        string saved = File.Exists(ver) ? File.ReadAllText(ver).Trim() : "";
        if (File.Exists(bak) && saved == version) return;
        if (currentIsPatched)
        {
            // le fichier actuel contient deja notre feuille : on ne l'enregistre pas comme "original"
            Log.Info("Sauvegarde de xpui.spa ignoree : le fichier est deja habille");
            return;
        }
        Directory.CreateDirectory(backupDir);
        var tmp = bak + ".tmp";
        File.Copy(spa, tmp, true);
        File.Move(tmp, bak, true);
        File.WriteAllText(ver, version);
        Log.Info("Sauvegarde de xpui.spa (Spotify " + version + ")");
    }

    /// <summary>Remet xpui.spa d'origine : la sauvegarde si elle correspond a cette version, sinon on retire nos ajouts sur place.</summary>
    internal static PatchResult RestoreSpa(string spa, string backupDir, string version)
    {
        string? html;
        bool hasCss;
        using (var z = ZipFile.OpenRead(spa))
        {
            html = ReadEntry(z, "index.html");
            hasCss = z.GetEntry(CssEntry) != null;
        }
        if (html == null || (!html.Contains(Marker) && !hasCss)) return PatchResult.NoChange;

        var tmp = spa + ".wenexa.tmp";
        try
        {
            TryDelete(tmp);
            var bak = Path.Combine(backupDir, "xpui.spa");
            var ver = Path.Combine(backupDir, "version.txt");
            bool useBackup = File.Exists(bak) && File.Exists(ver) && File.ReadAllText(ver).Trim() == version && version != "";
            if (useBackup)
            {
                File.Copy(bak, tmp, true);
                if (!VerifyClean(tmp)) { Log.Info("Sauvegarde de xpui.spa illisible : retrait sur place"); useBackup = false; TryDelete(tmp); }
            }
            if (!useBackup)
            {
                File.Copy(spa, tmp, true);
                using (var z = ZipFile.Open(tmp, ZipArchiveMode.Update))
                {
                    z.GetEntry(CssEntry)?.Delete();
                    if (html.Contains(Marker)) WriteEntry(z, "index.html", RemoveLink(html));
                }
                if (!VerifyClean(tmp)) { TryDelete(tmp); return PatchResult.Failed; }
            }
            return Replace(tmp, spa) ? PatchResult.Changed : PatchResult.Locked;
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    /// <summary>Mode "dossier" : Spotify charge Apps\xpui\ quand l'archive a ete extraite (par ex. par Spicetify).</summary>
    internal static PatchResult PatchXpuiFolder(string dir, string css, string backupDir, string version)
    {
        var index = Path.Combine(dir, "index.html");
        var cssFile = Path.Combine(dir, CssEntry);
        var html = File.ReadAllText(index, Encoding.UTF8);
        bool patched = html.Contains(Marker);
        string? oldCss = File.Exists(cssFile) ? File.ReadAllText(cssFile, Encoding.UTF8) : null;
        if (patched && oldCss == css) return PatchResult.NoChange;

        if (!patched)
        {
            var bak = Path.Combine(backupDir, "xpui-index.html");
            var ver = Path.Combine(backupDir, "xpui-index.version.txt");
            string saved = File.Exists(ver) ? File.ReadAllText(ver).Trim() : "";
            if (!File.Exists(bak) || saved != version)
            {
                Directory.CreateDirectory(backupDir);
                File.Copy(index, bak, true);
                File.WriteAllText(ver, version);
            }
        }
        try
        {
            if (oldCss != css) WriteText(cssFile, css);
            if (!patched) WriteText(index, InjectLink(html));
            return PatchResult.Changed;
        }
        catch (IOException ex)
        {
            Log.Error("Dossier xpui verrouille", ex);
            return PatchResult.Locked;
        }
        catch (UnauthorizedAccessException ex)
        {
            Log.Error("Dossier xpui verrouille", ex);
            return PatchResult.Locked;
        }
    }

    internal static PatchResult UnpatchXpuiFolder(string dir)
    {
        var index = Path.Combine(dir, "index.html");
        var cssFile = Path.Combine(dir, CssEntry);
        try
        {
            bool changed = false;
            if (File.Exists(index))
            {
                var html = File.ReadAllText(index, Encoding.UTF8);
                if (html.Contains(Marker)) { WriteText(index, RemoveLink(html)); changed = true; }
            }
            if (File.Exists(cssFile)) { File.Delete(cssFile); changed = true; }
            return changed ? PatchResult.Changed : PatchResult.NoChange;
        }
        catch (IOException ex) { Log.Error("Dossier xpui verrouille", ex); return PatchResult.Locked; }
        catch (UnauthorizedAccessException ex) { Log.Error("Dossier xpui verrouille", ex); return PatchResult.Locked; }
    }

    internal static string InjectLink(string html)
    {
        if (html.Contains(Marker)) return html;
        // en fin de <body> : apres les feuilles de Spotify (et de Spicetify), donc prioritaire a egalite
        int i = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (i < 0) i = html.LastIndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        return i < 0 ? html + LinkTag : html.Insert(i, LinkTag);
    }

    internal static string RemoveLink(string html) => html.Replace(LinkTag, "");

    private static string? ReadEntry(ZipArchive z, string name)
    {
        var e = z.GetEntry(name);
        if (e == null) return null;
        using var r = new StreamReader(e.Open(), Encoding.UTF8);
        return r.ReadToEnd();
    }

    private static void WriteEntry(ZipArchive z, string name, string content)
    {
        z.GetEntry(name)?.Delete();
        var e = z.CreateEntry(name, CompressionLevel.Optimal);
        using var w = new StreamWriter(e.Open(), Utf8);
        w.Write(content);
    }

    /// <summary>Relit toute l'archive (decompression complete) et controle nos ajouts.</summary>
    private static bool VerifySpa(string path, string css, int expectedEntries)
    {
        try
        {
            using var z = ZipFile.OpenRead(path);
            if (z.Entries.Count != expectedEntries) return false;
            var html = ReadEntry(z, "index.html");
            if (html == null || !html.Contains(Marker)) return false;
            if (ReadEntry(z, CssEntry) != css) return false;
            ReadAll(z);
            return true;
        }
        catch (Exception ex) { Log.Error("Verification de xpui.spa", ex); return false; }
    }

    private static bool VerifyClean(string path)
    {
        try
        {
            using var z = ZipFile.OpenRead(path);
            var html = ReadEntry(z, "index.html");
            if (html == null || html.Contains(Marker) || z.GetEntry(CssEntry) != null) return false;
            ReadAll(z);
            return true;
        }
        catch (Exception ex) { Log.Error("Verification de xpui.spa", ex); return false; }
    }

    private static void ReadAll(ZipArchive z)
    {
        var buf = new byte[81920];
        foreach (var e in z.Entries)
        {
            using var s = e.Open();
            while (s.Read(buf, 0, buf.Length) > 0) { }
        }
    }

    /// <summary>Remplace dst par tmp. Faux si le fichier est verrouille (appli ouverte) ; tmp est alors supprime.</summary>
    private static bool Replace(string tmp, string dst)
    {
        try
        {
            File.Move(tmp, dst, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Remplacement de " + Path.GetFileName(dst) + " impossible (fichier utilise ?)", ex);
            TryDelete(tmp);
            return false;
        }
    }

    private static void WriteText(string path, string content)
    {
        var tmp = path + ".wenexa.tmp";
        File.WriteAllText(tmp, content, Utf8);
        try { File.Move(tmp, path, true); }
        catch { TryDelete(tmp); throw; }
    }

    private static void TryDelete(string f)
    {
        try { if (File.Exists(f)) File.Delete(f); } catch { }
    }

    // ------------------------------------------------------------------ couleurs

    private static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";
    private static string Rgb(Color c) => $"{c.R},{c.G},{c.B}";
    private static string Rgba(Color c, double a) => $"rgba({c.R},{c.G},{c.B},{a.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)})";
    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static void Var(StringBuilder sb, string name, string value) => sb.Append("  ").Append(name).Append(": ").Append(value).Append(" !important;\n");

    internal static string SpotifyCss(Palette p)
    {
        var sb = new StringBuilder();
        sb.Append("/* wenexa-skin : couleurs de WenexaShell (genere automatiquement, ne pas modifier) */\n");

        // variables Spicetify aussi : si l'interface a ete modifiee par Spicetify elle les utilise partout
        sb.Append(":root {\n");
        void Spice(string n, Color c) { Var(sb, "--spice-" + n, Hex(c)); Var(sb, "--spice-rgb-" + n, Rgb(c)); }
        Spice("text", p.OnSurface); Spice("subtext", p.OnSurfaceVariant); Spice("main", p.SurfaceContainer); Spice("main-elevated", p.SurfaceHigh);
        Spice("sidebar", p.Surface); Spice("player", p.Surface); Spice("card", p.SurfaceHigh); Spice("shadow", Colors.Black);
        Spice("selected-row", p.OnSurfaceVariant); Spice("button", p.Primary); Spice("button-active", p.Primary); Spice("button-disabled", p.Outline);
        Spice("tab-active", p.SurfaceHigh); Spice("notification", p.Primary); Spice("notification-error", p.Error); Spice("misc", p.Outline);
        Spice("highlight", p.SurfaceHigh); Spice("highlight-elevated", p.SurfaceHighest);
        sb.Append("}\n");

        // jeu de base (vues, cartes, menus)
        sb.Append(":root, .encore-dark-theme, .encore-dark-theme .encore-base-set {\n");
        Var(sb, "--background-base", Hex(p.SurfaceContainer));
        Var(sb, "--background-highlight", Hex(p.SurfaceHigh));
        Var(sb, "--background-press", Hex(p.SurfaceHighest));
        Var(sb, "--background-elevated-base", Hex(p.SurfaceHigh));
        Var(sb, "--background-elevated-highlight", Hex(p.SurfaceHighest));
        Var(sb, "--background-elevated-press", Hex(Mix(p.SurfaceHighest, p.OnSurface, 0.08)));
        Var(sb, "--background-tinted-base", Rgba(p.OnSurface, 0.10));
        Var(sb, "--background-tinted-highlight", Rgba(p.OnSurface, 0.14));
        Var(sb, "--background-tinted-press", Rgba(p.OnSurface, 0.21));
        Var(sb, "--text-base", Hex(p.OnSurface));
        Var(sb, "--text-subdued", Hex(p.OnSurfaceVariant));
        Var(sb, "--text-bright-accent", Hex(p.Primary));
        Var(sb, "--text-positive", Hex(p.Primary));
        Var(sb, "--text-negative", Hex(p.Error));
        Var(sb, "--essential-base", Hex(p.OnSurface));
        Var(sb, "--essential-subdued", Hex(p.Outline));
        Var(sb, "--essential-bright-accent", Hex(p.Primary));
        Var(sb, "--essential-positive", Hex(p.Primary));
        Var(sb, "--essential-negative", Hex(p.Error));
        Var(sb, "--decorative-base", Hex(p.OnSurface));
        Var(sb, "--decorative-subdued", Hex(p.SurfaceHighest));
        sb.Append("}\n");

        // cadre de l'appli (fond autour des panneaux, barre de lecture)
        sb.Append(".encore-dark-theme .encore-app-frame-set {\n");
        Var(sb, "--background-base", Hex(p.Surface));
        Var(sb, "--background-highlight", Hex(p.SurfaceContainer));
        Var(sb, "--background-press", Hex(p.SurfaceHigh));
        Var(sb, "--background-elevated-base", Hex(p.SurfaceContainer));
        Var(sb, "--background-elevated-highlight", Hex(p.SurfaceHigh));
        Var(sb, "--background-elevated-press", Hex(p.SurfaceHighest));
        Var(sb, "--background-tinted-base", Rgba(p.OnSurface, 0.12));
        Var(sb, "--background-tinted-highlight", Rgba(p.OnSurface, 0.16));
        Var(sb, "--background-tinted-press", Rgba(p.OnSurface, 0.23));
        Var(sb, "--text-base", Hex(p.OnSurface));
        Var(sb, "--text-subdued", Hex(p.OnSurfaceVariant));
        Var(sb, "--text-bright-accent", Hex(p.Primary));
        Var(sb, "--essential-base", Hex(p.OnSurface));
        Var(sb, "--essential-subdued", Hex(p.Outline));
        Var(sb, "--essential-bright-accent", Hex(p.Primary));
        Var(sb, "--decorative-base", Hex(p.OnSurface));
        Var(sb, "--decorative-subdued", Hex(p.SurfaceHigh));
        sb.Append("}\n");

        // boutons verts (lecture, suivre...) -> couleur principale
        sb.Append(".encore-dark-theme .encore-bright-accent-set, .encore-bright-accent-set {\n");
        Var(sb, "--background-base", Hex(p.Primary));
        Var(sb, "--background-highlight", Hex(Mix(p.Primary, Colors.White, 0.15)));
        Var(sb, "--background-press", Hex(Mix(p.Primary, Colors.Black, 0.15)));
        Var(sb, "--background-elevated-base", Hex(Mix(p.Primary, Colors.White, 0.15)));
        Var(sb, "--background-elevated-highlight", Hex(Mix(p.Primary, Colors.White, 0.15)));
        Var(sb, "--background-elevated-press", Hex(Mix(p.Primary, Colors.Black, 0.15)));
        Var(sb, "--background-tinted-base", Hex(p.Primary));
        Var(sb, "--background-tinted-highlight", Hex(p.Primary));
        Var(sb, "--background-tinted-press", Hex(p.Primary));
        foreach (var n in new[] { "--text-base", "--text-subdued", "--text-bright-accent", "--text-positive", "--essential-base", "--essential-subdued", "--essential-bright-accent", "--essential-positive", "--decorative-base" })
            Var(sb, n, Hex(p.OnPrimary));
        Var(sb, "--decorative-subdued", Hex(Mix(p.Primary, Colors.Black, 0.15)));
        sb.Append("}\n");

        string surface = Hex(p.Surface), container = Hex(p.SurfaceContainer), primary = Hex(p.Primary), onPrimary = Hex(p.OnPrimary);
        sb.Append($$"""
            body, .Root, .Root__top-container { background-color: {{surface}} !important; }
            .Root__main-view, .main-yourLibraryX-libraryContainer { background-color: {{container}} !important; border-radius: 14px !important; }
            .Root__globalNav, .Root__now-playing-bar, .main-nowPlayingBar-container, footer[data-testid="now-playing-bar"] { background-color: {{surface}} !important; }
            .main-entityHeader-backgroundColor, .main-actionBarBackground-background { background-color: {{container}} !important; background-image: none !important; }
            .main-playButton-PlayButton > button > span, [data-testid="play-button"] > span, [data-testid="control-button-playpause"] {
              background-color: {{primary}} !important; color: {{onPrimary}} !important;
            }
            [data-testid="control-button-playpause"] svg, .main-playButton-PlayButton svg { fill: {{onPrimary}} !important; }
            .progress-bar { --fg-color: {{Hex(p.OnSurface)}} !important; --bg-color: {{Rgba(p.OnSurface, 0.25)}} !important; }
            .playback-bar:hover .progress-bar, .volume-bar:hover .progress-bar, .progress-bar:focus-within { --fg-color: {{primary}} !important; }
            ::selection { background: {{Hex(p.PrimaryContainer)}}; color: {{Hex(p.OnPrimaryContainer)}}; }
            .os-scrollbar-handle, ::-webkit-scrollbar-thumb { background-color: {{Rgba(p.OnSurfaceVariant, 0.35)}} !important; border-radius: 8px !important; }
            .os-scrollbar-handle:hover, ::-webkit-scrollbar-thumb:hover { background-color: {{Rgba(p.OnSurfaceVariant, 0.55)}} !important; }
            ::-webkit-scrollbar-track { background: transparent !important; }

            """);
        return sb.ToString();
    }

    internal static string DiscordCss(Palette p)
    {
        var sb = new StringBuilder();
        sb.Append("/* wenexa-skin : couleurs de WenexaShell pour Discord (genere automatiquement) */\n");
        sb.Append(":root, .theme-dark, .theme-darker, .theme-midnight, .theme-light, .visual-refresh, .visual-refresh.theme-dark {\n");
        string S = Hex(p.Surface), C = Hex(p.SurfaceContainer), Hi = Hex(p.SurfaceHigh), Hh = Hex(p.SurfaceHighest);
        string T = Hex(p.OnSurface), M = Hex(p.OnSurfaceVariant), P = Hex(p.Primary), OP = Hex(p.OnPrimary);
        (string, string)[] vars =
        [
            ("--wx-surface", S), ("--wx-container", C), ("--wx-high", Hi), ("--wx-highest", Hh),
            ("--wx-text", T), ("--wx-muted", M), ("--wx-primary", P), ("--wx-on-primary", OP),
            ("--background-primary", S), ("--background-secondary", C), ("--background-secondary-alt", Hi),
            ("--background-tertiary", S), ("--background-floating", C), ("--background-accent", Hh),
            ("--background-base-lowest", S), ("--background-base-lower", S), ("--background-base-low", C),
            ("--background-surface-high", C), ("--background-surface-higher", Hi), ("--background-surface-highest", Hh),
            ("--bg-base-primary", S), ("--bg-base-secondary", C), ("--bg-base-tertiary", S),
            ("--bg-surface-raised", C), ("--bg-surface-overlay", C),
            ("--channeltextarea-background", Hi), ("--modal-background", C), ("--chat-background", S),
            ("--input-background", Hi), ("--background-message-hover", Rgba(p.OnSurface, 0.04)),
            ("--background-modifier-hover", Rgba(p.OnSurface, 0.06)), ("--background-modifier-active", Rgba(p.OnSurface, 0.10)),
            ("--background-modifier-selected", Rgba(p.OnSurface, 0.12)), ("--background-mod-subtle", Rgba(p.OnSurface, 0.06)),
            ("--background-mod-normal", Rgba(p.OnSurface, 0.10)), ("--background-mod-strong", Rgba(p.OnSurface, 0.16)),
            ("--text-normal", T), ("--text-default", T), ("--text-strong", T), ("--text-muted", M), ("--text-subtle", M),
            ("--header-primary", T), ("--header-secondary", M), ("--channels-default", M),
            ("--interactive-normal", M), ("--interactive-hover", T), ("--interactive-active", T), ("--interactive-muted", Hex(p.Outline)),
            ("--brand-500", P), ("--brand-560", P), ("--brand-experiment", P), ("--text-link", P), ("--text-brand", P),
            ("--control-brand-foreground", P), ("--control-brand-foreground-new", P),
            ("--button-filled-brand-background", P), ("--button-filled-brand-background-hover", Hex(Mix(p.Primary, Colors.White, 0.12))),
            ("--button-filled-brand-text", OP), ("--status-danger", Hex(p.Error)), ("--text-danger", Hex(p.Error)),
            ("--border-subtle", Rgba(p.Outline, 0.35)), ("--border-faint", Rgba(p.Outline, 0.2)),
            ("--scrollbar-thin-thumb", Rgba(p.OnSurfaceVariant, 0.35)), ("--scrollbar-auto-thumb", Rgba(p.OnSurfaceVariant, 0.35)),
            ("--scrollbar-auto-track", "transparent"), ("--scrollbar-auto-scrollbar-color-thumb", Rgba(p.OnSurfaceVariant, 0.35)),
        ];
        foreach (var (n, v) in vars) Var(sb, n, v);
        sb.Append("}\n");
        sb.Append($"::selection {{ background: {Hex(p.PrimaryContainer)}; color: {Hex(p.OnPrimaryContainer)}; }}\n");
        return sb.ToString();
    }

    // ================================================================== Discord

    private static string DiscordCssFile => Path.Combine(Paths.DataDir, "skins", "discord.css");
    private static string DiscordBackupDir => Path.Combine(Paths.DataDir, "backup", "discord");

    private static readonly (string Local, string Roaming, string Process)[] DiscordFlavors =
    [
        ("Discord", "discord", "Discord"),
        ("DiscordPTB", "discordptb", "DiscordPTB"),
        ("DiscordCanary", "discordcanary", "DiscordCanary"),
    ];

    /// <summary>Discord (stable, PTB ou Canary) installe.</summary>
    public static bool DiscordInstalled
    {
        get { try { return DiscordCoreFiles().Any(); } catch { return false; } }
    }

    /// <summary>index.js du module discord_desktop_core de la version la plus recente de chaque Discord installe.</summary>
    internal static List<(string Flavor, string File)> DiscordCoreFiles()
    {
        var list = new List<(string, string)>();
        foreach (var f in DiscordFlavors)
        {
            try
            {
                // disposition actuelle : %LOCALAPPDATA%\Discord\app-1.0.9xxx\modules\discord_desktop_core-N\discord_desktop_core\index.js
                var root = Path.Combine(Local, f.Local);
                string? found = null;
                if (Directory.Exists(root))
                {
                    var app = Directory.EnumerateDirectories(root, "app-*")
                        .Select(d => (Dir: d, V: ParseVersion(Path.GetFileName(d)[4..])))
                        .Where(x => x.V != null && Directory.Exists(Path.Combine(x.Dir, "modules")))
                        .OrderByDescending(x => x.V).FirstOrDefault();
                    if (app.Dir != null)
                    {
                        var core = Directory.EnumerateDirectories(Path.Combine(app.Dir, "modules"), "discord_desktop_core*")
                            .Select(d => (Dir: d, N: int.TryParse(Path.GetFileName(d).Split('-').LastOrDefault(), out var n) ? n : 0))
                            .OrderByDescending(x => x.N)
                            .Select(x => Path.Combine(x.Dir, "discord_desktop_core", "index.js"))
                            .FirstOrDefault(File.Exists);
                        found = core;
                    }
                }
                // ancienne disposition : %APPDATA%\discord\0.0.xxx\modules\discord_desktop_core\index.js
                if (found == null)
                {
                    var old = Path.Combine(Roaming, f.Roaming);
                    if (Directory.Exists(old))
                        found = Directory.EnumerateDirectories(old)
                            .Select(d => (Dir: d, V: ParseVersion(Path.GetFileName(d))))
                            .Where(x => x.V != null).OrderByDescending(x => x.V)
                            .Select(x => Path.Combine(x.Dir, "modules", "discord_desktop_core", "index.js"))
                            .FirstOrDefault(File.Exists);
                }
                if (found != null) list.Add((f.Local, found));
            }
            catch (Exception ex) { Log.Error("Recherche de " + f.Local, ex); }
        }
        return list;
    }

    private static Version? ParseVersion(string s) => Version.TryParse(s, out var v) ? v : null;

    private static bool DiscordRunning()
    {
        try
        {
            bool r = false;
            foreach (var f in DiscordFlavors)
            {
                var ps = Process.GetProcessesByName(f.Process);
                r |= ps.Length > 0;
                foreach (var p in ps) p.Dispose();
            }
            return r;
        }
        catch { return false; }
    }

    /// <summary>Bloc ajoute en tete de index.js. Tout est protege : Discord demarre meme si la feuille manque.</summary>
    internal static string DiscordJsBlock(string cssPath) => $$"""
        {{JsBegin}} (ajoute par WenexaShell : couleurs du shell, retire avec "Restaurer")
        try {
          (function () {
            const fs = require('fs');
            const { app, BrowserWindow } = require('electron');
            const cssPath = {{JsonSerializer.Serialize(cssPath)}};
            const keys = new Map();
            const hooked = new Set();
            const read = () => { try { return fs.readFileSync(cssPath, 'utf8'); } catch (e) { return null; } };
            const apply = async (wc) => {
              try {
                if (!wc || wc.isDestroyed()) return;
                const id = wc.id, old = keys.get(id), css = read();
                if (css) keys.set(id, await wc.insertCSS(css, { cssOrigin: 'user' })); else keys.delete(id);
                if (old && !wc.isDestroyed()) wc.removeInsertedCSS(old).catch(() => {});
              } catch (e) {}
            };
            const hook = (win) => {
              try {
                const wc = win && win.webContents;
                if (!wc || hooked.has(wc)) return;
                const id = wc.id;
                hooked.add(wc);
                wc.on('dom-ready', () => { keys.delete(id); apply(wc); });
                wc.once('destroyed', () => { hooked.delete(wc); keys.delete(id); });
                if (!wc.isLoading()) apply(wc);
              } catch (e) {}
            };
            app.on('browser-window-created', (_e, win) => hook(win));
            try { BrowserWindow.getAllWindows().forEach(hook); } catch (e) {}
            fs.watchFile(cssPath, { interval: 1000 }, (cur, prev) => {
              if (cur.mtimeMs === prev.mtimeMs && cur.size === prev.size) return;
              hooked.forEach((wc) => apply(wc));
            });
            app.on('will-quit', () => { try { fs.unwatchFile(cssPath); } catch (e) {} });
          })();
        } catch (e) {}
        {{JsEnd}}

        """;

    /// <summary>
    /// Applique les couleurs a Discord. Les changements de couleur suivants sont pris a chaud ;
    /// renvoie un message seulement quand un redemarrage de Discord est necessaire (ou en cas d'erreur).
    /// </summary>
    public static string? ApplyDiscord(Palette p)
    {
        lock (Gate)
        {
            try
            {
                var cores = DiscordCoreFiles();
                if (cores.Count == 0) return "Discord est introuvable.";

                var css = DiscordCss(p);
                Directory.CreateDirectory(Path.GetDirectoryName(DiscordCssFile)!);
                if (!File.Exists(DiscordCssFile) || File.ReadAllText(DiscordCssFile, Encoding.UTF8) != css)
                    WriteText(DiscordCssFile, css);

                int patched = 0, failed = 0;
                foreach (var (flavor, file) in cores)
                {
                    try { if (PatchDiscordIndex(file, flavor, DiscordCssFile, DiscordBackupDir)) patched++; }
                    catch (Exception ex) { failed++; Log.Error("Habillage de " + flavor, ex); }
                }
                if (failed > 0 && patched == 0) return "Impossible de modifier Discord (fichier protege ?).";
                if (patched == 0) return null;
                Log.Info($"Discord habille aux couleurs du shell ({patched} installation(s))");
                return DiscordRunning()
                    ? "Redémarre Discord une fois pour activer les couleurs ; ensuite elles suivront le shell en direct."
                    : "Discord prendra les couleurs au prochain démarrage.";
            }
            catch (Exception ex)
            {
                Log.Error("Habillage Discord", ex);
                return "Erreur pendant l'habillage de Discord : " + ex.Message;
            }
        }
    }

    /// <summary>Ajoute (ou met a jour) notre bloc dans index.js. Vrai si le fichier a ete modifie.</summary>
    internal static bool PatchDiscordIndex(string file, string flavor, string cssPath, string backupDir)
    {
        var src = File.ReadAllText(file, Encoding.UTF8);
        var block = DiscordJsBlock(cssPath);
        if (src.Contains(block)) return false;

        bool had = src.Contains(JsBegin);
        var clean = had ? StripJsBlock(src) : src;
        if (clean == null) return false; // bloc abime : on n'y touche pas (Restaurer le remettra depuis la sauvegarde)

        if (!had)
        {
            // sauvegarde de l'original, une par version (le chemin contient la version de Discord)
            var key = flavor + "_" + string.Join("_", file.Split(Path.DirectorySeparatorChar).Where(s => s.StartsWith("app-") || s.StartsWith("discord_desktop_core-") || ParseVersion(s) != null));
            Directory.CreateDirectory(backupDir);
            var bak = Path.Combine(backupDir, key + ".index.js");
            if (!File.Exists(bak)) File.Copy(file, bak);
            File.WriteAllText(Path.Combine(backupDir, key + ".path.txt"), file);
        }
        if (string.IsNullOrWhiteSpace(clean)) clean = "module.exports = require('./core.asar');\n";
        WriteText(file, block + clean);
        return true;
    }

    /// <summary>Retire notre bloc ; null si le bloc est incomplet.</summary>
    internal static string? StripJsBlock(string src)
    {
        int b = src.IndexOf(JsBegin, StringComparison.Ordinal);
        if (b < 0) return src;
        int e = src.IndexOf(JsEnd, b, StringComparison.Ordinal);
        if (e < 0) return null;
        e += JsEnd.Length;
        while (e < src.Length && (src[e] == '\r' || src[e] == '\n')) e++;
        return src[..b] + src[e..];
    }

    /// <summary>Remet les index.js de Discord comme avant (les couleurs disparaissent au prochain demarrage de Discord).</summary>
    public static void RestoreDiscord()
    {
        lock (Gate)
        {
            try
            {
                var files = DiscordCoreFiles().Select(c => c.File).ToList();
                // aussi les fichiers sauvegardes encore presents (anciennes versions)
                if (Directory.Exists(DiscordBackupDir))
                    foreach (var t in Directory.EnumerateFiles(DiscordBackupDir, "*.path.txt"))
                    {
                        try { var f = File.ReadAllText(t).Trim(); if (File.Exists(f) && !files.Contains(f, StringComparer.OrdinalIgnoreCase)) files.Add(f); } catch { }
                    }
                foreach (var file in files)
                {
                    try
                    {
                        var src = File.ReadAllText(file, Encoding.UTF8);
                        if (!src.Contains(JsBegin)) continue;
                        var clean = StripJsBlock(src);
                        if (clean == null)
                        {
                            var bak = FindDiscordBackup(file);
                            clean = bak != null ? File.ReadAllText(bak, Encoding.UTF8) : "module.exports = require('./core.asar');\n";
                        }
                        if (string.IsNullOrWhiteSpace(clean)) clean = "module.exports = require('./core.asar');\n";
                        WriteText(file, clean);
                        Log.Info("Discord remis comme avant : " + file);
                    }
                    catch (Exception ex) { Log.Error("Retour de Discord (" + file + ")", ex); }
                }
                try { if (File.Exists(DiscordCssFile)) File.Delete(DiscordCssFile); } catch { }
            }
            catch (Exception ex) { Log.Error("Retour de Discord", ex); }
        }
    }

    private static string? FindDiscordBackup(string file)
    {
        if (!Directory.Exists(DiscordBackupDir)) return null;
        foreach (var t in Directory.EnumerateFiles(DiscordBackupDir, "*.path.txt"))
        {
            try
            {
                if (!string.Equals(File.ReadAllText(t).Trim(), file, StringComparison.OrdinalIgnoreCase)) continue;
                var bak = t[..^".path.txt".Length] + ".index.js";
                if (File.Exists(bak)) return bak;
            }
            catch { }
        }
        return null;
    }

    // ================================================================== apres une mise a jour

    /// <summary>
    /// Verification legere (taille et date des fichiers, puis presence du marqueur) : reapplique
    /// l'habillage si une mise a jour de Spotify ou de Discord l'a efface, et termine une
    /// modification restee en attente. Peut etre appelee toutes les quelques minutes.
    /// </summary>
    public static void EnsureAfterUpdate(Palette p, bool spotify, bool discord)
    {
        try
        {
            if (_spotifyRestorePending && !SpotifyRunning()) RestoreSpotify();
            if (spotify && File.Exists(SpotifyExe))
            {
                bool need = _spotifyPending && !SpotifyRunning();
                if (!need && File.Exists(SpaFile) && Changed(SpaFile))
                {
                    using (var z = ZipFile.OpenRead(SpaFile))
                        need = ReadEntry(z, "index.html") is { } h && !h.Contains(Marker) || z.GetEntry(CssEntry) == null;
                    if (!need) Remember(SpaFile);
                }
                if (!need && File.Exists(XpuiIndex) && Changed(XpuiIndex))
                {
                    need = !File.ReadAllText(XpuiIndex, Encoding.UTF8).Contains(Marker) || !File.Exists(Path.Combine(Path.GetDirectoryName(XpuiIndex)!, CssEntry));
                    if (!need) Remember(XpuiIndex);
                }
                if (need)
                {
                    Log.Info("Habillage de Spotify absent (mise a jour ?) : nouvelle application");
                    var msg = ApplySpotify(p);
                    if (msg != null) Log.Info("Spotify : " + msg);
                    if (File.Exists(SpaFile)) Remember(SpaFile);
                    if (File.Exists(XpuiIndex)) Remember(XpuiIndex);
                }
            }
            if (discord)
            {
                bool need = !File.Exists(DiscordCssFile);
                foreach (var (_, file) in DiscordCoreFiles())
                {
                    if (!Changed(file)) continue;
                    if (File.ReadAllText(file, Encoding.UTF8).Contains(JsBegin)) Remember(file);
                    else need = true;
                }
                if (need)
                {
                    Log.Info("Habillage de Discord absent (mise a jour ?) : nouvelle application");
                    var msg = ApplyDiscord(p);
                    if (msg != null) Log.Info("Discord : " + msg);
                    foreach (var (_, file) in DiscordCoreFiles()) Remember(file);
                }
            }
        }
        catch (Exception ex) { Log.Error("Verification des habillages", ex); }
    }

    private static (DateTime, long) Stamp(string f)
    {
        var i = new FileInfo(f);
        return (i.LastWriteTimeUtc, i.Length);
    }

    private static bool Changed(string f)
    {
        lock (Checked) return !Checked.TryGetValue(f, out var s) || s != Stamp(f);
    }

    private static void Remember(string f)
    {
        try { lock (Checked) Checked[f] = Stamp(f); } catch { }
    }
}
