using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Habille Spotify et Discord aux couleurs du shell SANS outil externe (ni Spicetify, ni Vencord).
/// Spotify : une feuille wenexa.css ajoutee dans xpui.spa (archive d'origine, sauvegardee). Si Spicetify
/// avait extrait l'interface dans Apps\xpui, l'archive d'origine est remise depuis sa sauvegarde et le
/// dossier de Spicetify est range dans nos sauvegardes (rien n'est supprime).
/// Discord classique (Electron) : quelques lignes en tete de discord_desktop_core\index.js qui injectent
/// skins\discord.css dans chaque fenetre et le rechargent a chaud.
/// Discord "phoenix" (2.x, WebView2, un seul Discord.exe sans fichier JavaScript a modifier) : Discord est
/// relance par le bouton des parametres avec un port de debogage local (127.0.0.1, choisi au hasard) et la
/// feuille est injectee en direct par ce port.
/// Tout est reversible et reapplique apres une mise a jour des applis (EnsureAfterUpdate). A appeler hors du
/// thread de l'interface : la reecriture de xpui.spa (~13 Mo) prend environ une seconde.
/// </summary>
public static partial class AppSkins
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
    // derniere modification de Spotify (pour savoir s'il doit redemarrer) et demarrage de Spotify deja prevenu
    private static DateTime _spotifyPatchedAt = DateTime.MinValue, _spotifyHinted = DateTime.MinValue;
    // fichiers deja verifies par EnsureAfterUpdate : chemin -> (date, taille)
    private static readonly Dictionary<string, (DateTime, long)> Checked = new(StringComparer.OrdinalIgnoreCase);

    private static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // ================================================================== Spotify

    private static string SpotifyDir => Path.Combine(Roaming, "Spotify");
    private static string SpotifyExe => Path.Combine(SpotifyDir, "Spotify.exe");
    private static string AppsDir => Path.Combine(SpotifyDir, "Apps");
    private static string SpaFile => Path.Combine(AppsDir, "xpui.spa");
    private static string XpuiDir => Path.Combine(AppsDir, "xpui");
    private static string XpuiIndex => Path.Combine(XpuiDir, "index.html");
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

    /// <summary>Spotify est ouvert (y compris reduit dans la zone de notification).</summary>
    public static bool SpotifyRunning => ProcessRunning("Spotify");

    /// <summary>Spotify est ouvert mais n'affichera nos couleurs qu'apres un redemarrage.</summary>
    public static bool SpotifyNeedsRestart
    {
        get
        {
            try
            {
                var start = StartTime("Spotify");
                return start != null && (_spotifyPending || _spotifyPatchedAt > start.Value);
            }
            catch { return false; }
        }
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

                string css = SpotifyCss(p), version = SpotifyVersion();

                // interface extraite et modifiee par Spicetify : on remet l'archive d'origine (Spotify doit etre ferme)
                var leave = LeaveSpicetify(version);
                bool waitClose = leave == PatchResult.Locked;

                bool hasSpa = File.Exists(SpaFile), hasDir = File.Exists(XpuiIndex);
                if (!hasSpa && !hasDir) return "Interface de Spotify introuvable (Apps\\xpui.spa).";

                bool changed = leave == PatchResult.Changed, locked = false;
                if (hasSpa)
                {
                    var r = PatchSpa(SpaFile, css, SpotifyBackupDir, version);
                    if (r == PatchResult.Locked) locked = true;
                    else if (r == PatchResult.Changed) changed = true;
                    else if (r == PatchResult.Failed) return "Impossible d'habiller Spotify (fichier xpui.spa inattendu, rien n'a été modifié).";
                }
                if (hasDir)
                {
                    var r = PatchXpuiFolder(XpuiDir, css, SpotifyBackupDir, version);
                    if (r == PatchResult.Locked) locked = true;
                    else if (r == PatchResult.Changed) changed = true;
                    else if (r == PatchResult.Failed) return "Impossible d'habiller Spotify (dossier xpui inattendu, rien n'a été modifié).";
                }
                _spotifyRestorePending = false;
                _spotifyPending = locked || waitClose;
                if (changed) _spotifyPatchedAt = DateTime.Now;
                if (changed) Log.Info("Spotify habille aux couleurs du shell (version " + version + (hasSpa ? ", xpui.spa" : ", dossier xpui") + ")");

                if (waitClose)
                    return "Spotify avait été modifié par Spicetify : clique sur « Appliquer et redémarrer Spotify » pour remettre son interface d'origine aux couleurs du shell.";
                if (locked)
                    return "Spotify est ouvert : ses couleurs seront appliquées dès sa fermeture (ou clique sur « Appliquer et redémarrer Spotify »).";
                if (!changed) return null;
                var start = StartTime("Spotify");
                if (start == null) return "Couleurs appliquées à Spotify.";
                // une seule fois par lancement de Spotify, pas a chaque changement de fond d'ecran
                if (_spotifyHinted == start.Value) return null;
                _spotifyHinted = start.Value;
                return "Spotify prendra les couleurs à son prochain démarrage (bouton « Appliquer et redémarrer Spotify »).";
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
                if (File.Exists(XpuiIndex) && UnpatchXpuiFolder(XpuiDir) == PatchResult.Locked) locked = true;
                _spotifyRestorePending = locked;
                _spotifyPatchedAt = locked ? _spotifyPatchedAt : DateTime.Now;
                Log.Info(locked ? "Spotify ouvert : retour aux couleurs d'origine des sa fermeture" : "Spotify remis comme avant");
            }
            catch (Exception ex) { Log.Error("Retour de Spotify", ex); }
        }
    }

    internal enum PatchResult { NoChange, Changed, Locked, Failed }

    // ------------------------------------------------------------------ verts de Spotify ecrits en dur

    // ses feuilles contiennent des verts en dur (hors variables) : remplaces par var(--wenexa-accent, #vert),
    // ce qui reste correct meme sans notre feuille, et se retire exactement
    private static readonly Regex GreenRx = new(@"#(1ed760|1db954|1fdf64|3be477|1abc54|169c46)(?![0-9a-fA-F])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex GreenBackRx = new(@"var\(--wenexa-accent(?:-hover|-press)?,(#[0-9a-fA-F]{6})\)", RegexOptions.Compiled);

    private static string TintGreens(string css) => GreenRx.Replace(css, m => m.Groups[1].Value.ToLowerInvariant() switch
    {
        "3be477" => $"var(--wenexa-accent-hover,{m.Value})",
        "1abc54" or "169c46" => $"var(--wenexa-accent-press,{m.Value})",
        _ => $"var(--wenexa-accent,{m.Value})",
    });

    private static string UntintGreens(string css) => GreenBackRx.Replace(css, "$1");

    // ------------------------------------------------------------------ archive xpui.spa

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
                if (!patched)
                {
                    WriteEntry(z, "index.html", InjectLink(html));
                    foreach (var name in z.Entries.Select(e => e.FullName).Where(n => n.EndsWith(".css", StringComparison.OrdinalIgnoreCase) && n != CssEntry).ToList())
                    {
                        var src = ReadEntry(z, name);
                        if (src == null || !GreenRx.IsMatch(src)) continue;
                        WriteEntry(z, name, TintGreens(src));
                    }
                }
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
                    foreach (var name in z.Entries.Select(e => e.FullName).Where(n => n.EndsWith(".css", StringComparison.OrdinalIgnoreCase)).ToList())
                    {
                        var src = ReadEntry(z, name);
                        if (src == null || !GreenBackRx.IsMatch(src)) continue;
                        WriteEntry(z, name, UntintGreens(src));
                    }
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

    // ------------------------------------------------------------------ restes de Spicetify

    private static bool IsSpicetified(string xpuiDir)
    {
        try
        {
            if (File.Exists(Path.Combine(xpuiDir, "helper", "spicetifyWrapper.js"))) return true;
            var index = Path.Combine(xpuiDir, "index.html");
            return File.Exists(index) && File.ReadAllText(index, Encoding.UTF8).Contains("spicetify", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Archive d'origine sauvegardee par Spicetify (xpui.spa, login.spa), si elle correspond a la version installee.</summary>
    private static string? SpicetifyBackup(string name, string version)
    {
        foreach (var root in new[] { Path.Combine(Roaming, "spicetify"), Path.Combine(Local, "spicetify"), Path.Combine(Home, ".spicetify"), Path.Combine(Home, ".config", "spicetify") })
        {
            try
            {
                var spa = Path.Combine(root, "Backup", name);
                var ini = Path.Combine(root, "config-xpui.ini");
                if (!File.Exists(spa) || !File.Exists(ini)) continue;
                // [Backup] version = 1.3.14.3042.gfdd7fef95d9f   (Spotify.exe : 1.3.14.3042)
                var m = Regex.Match(File.ReadAllText(ini), @"\[Backup\][^\[]*?^\s*version\s*=\s*(\S+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                var saved = m.Groups[1].Value.Trim();
                if (saved == version || saved.StartsWith(version + ".", StringComparison.OrdinalIgnoreCase)) return spa;
                Log.Info($"Sauvegarde de Spicetify ignoree : Spotify {saved} au lieu de {version}");
            }
            catch (Exception ex) { Log.Error("Lecture de la sauvegarde de Spicetify", ex); }
        }
        return null;
    }

    /// <summary>Archive lisible en entier ; pour xpui, index.html present et sans Spicetify ni notre feuille.</summary>
    private static bool VerifyOriginal(string path, bool xpui)
    {
        try
        {
            using var z = ZipFile.OpenRead(path);
            var html = ReadEntry(z, "index.html");
            if (html == null) return false;
            if (xpui && (html.Contains(Marker) || html.Contains("spicetify", StringComparison.OrdinalIgnoreCase) || z.GetEntry(CssEntry) != null)) return false;
            ReadAll(z);
            return true;
        }
        catch (Exception ex) { Log.Error("Verification de " + Path.GetFileName(path), ex); return false; }
    }

    /// <summary>
    /// Spicetify a extrait xpui.spa dans Apps\xpui et l'a modifie (couleurs remplacees, scripts ajoutes) :
    /// on remet l'archive d'origine depuis la sauvegarde de Spicetify et on range ses dossiers dans
    /// backup\spotify\spicetify-AAAAMMJJ-HHMMSS (rien n'est supprime). Spotify doit etre ferme.
    /// </summary>
    internal static PatchResult LeaveSpicetify(string version)
    {
        if (File.Exists(SpaFile) || !File.Exists(XpuiIndex) || !IsSpicetified(XpuiDir)) return PatchResult.NoChange;
        var bak = SpicetifyBackup("xpui.spa", version);
        if (bak == null)
        {
            Log.InfoOnce("Spotify modifie par Spicetify sans sauvegarde d'origine utilisable : habillage du dossier xpui (reinstaller Spotify le remettrait d'origine)");
            return PatchResult.NoChange;
        }
        if (SpotifyRunning) return PatchResult.Locked;
        if (!VerifyOriginal(bak, true)) { Log.Info("Sauvegarde de Spicetify illisible : habillage du dossier xpui"); return PatchResult.NoChange; }

        var keep = Path.Combine(SpotifyBackupDir, "spicetify-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        var tmp = SpaFile + ".wenexa.tmp";
        try
        {
            Directory.CreateDirectory(keep);
            TryDelete(tmp);
            File.Copy(bak, tmp, true);
            if (!VerifyOriginal(tmp, true)) { TryDelete(tmp); return PatchResult.NoChange; }
            try { Directory.Move(XpuiDir, Path.Combine(keep, "xpui")); }
            catch (Exception ex)
            {
                // autre disque ou fichier ouvert : on garde le mode dossier
                Log.Error("Rangement du dossier xpui de Spicetify impossible", ex);
                TryDelete(tmp);
                return PatchResult.NoChange;
            }
            try { File.Move(tmp, SpaFile); }
            catch (Exception ex)
            {
                Log.Error("Remise de xpui.spa impossible", ex);
                try { Directory.Move(Path.Combine(keep, "xpui"), XpuiDir); } catch (Exception ex2) { Log.Error("Remise du dossier xpui", ex2); }
                TryDelete(tmp);
                return PatchResult.NoChange;
            }

            // l'ecran de connexion, extrait de la meme facon (sans gravite si ca echoue)
            var loginDir = Path.Combine(AppsDir, "login");
            var loginSpa = Path.Combine(AppsDir, "login.spa");
            if (Directory.Exists(loginDir) && !File.Exists(loginSpa) && SpicetifyBackup("login.spa", version) is { } lb && VerifyOriginal(lb, false))
            {
                var ltmp = loginSpa + ".wenexa.tmp";
                try
                {
                    File.Copy(lb, ltmp, true);
                    Directory.Move(loginDir, Path.Combine(keep, "login"));
                    File.Move(ltmp, loginSpa);
                }
                catch (Exception ex)
                {
                    Log.Error("Remise de login.spa", ex);
                    try { if (!Directory.Exists(loginDir) && !File.Exists(loginSpa) && Directory.Exists(Path.Combine(keep, "login"))) Directory.Move(Path.Combine(keep, "login"), loginDir); } catch { }
                    TryDelete(ltmp);
                }
            }
            try
            {
                File.WriteAllText(Path.Combine(keep, "LISEZMOI.txt"),
                    "Interface de Spotify modifiee par Spicetify, rangee ici par WenexaShell le " + DateTime.Now.ToString("g") + ".\r\n"
                    + "Spotify utilise de nouveau son archive d'origine (Apps\\xpui.spa), habillee par WenexaShell.\r\n"
                    + "Pour revenir a Spicetify : remettre ces dossiers dans " + AppsDir + " et supprimer xpui.spa (ou lancer « spicetify apply »).\r\n", Utf8);
            }
            catch { }
            Log.Info("Spicetify retire de Spotify : archive d'origine remise, ancien dossier range dans " + keep);
            return PatchResult.Changed;
        }
        catch (Exception ex)
        {
            Log.Error("Retrait de Spicetify", ex);
            TryDelete(tmp);
            return PatchResult.NoChange;
        }
    }

    // ------------------------------------------------------------------ dossier Apps\xpui

    /// <summary>Mode "dossier" : Spotify charge Apps\xpui\ quand l'archive a ete extraite (par ex. par Spicetify, sans sauvegarde).</summary>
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
            if (!patched) WriteText(index, InjectLink(DedupeScripts(html)));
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

    /// <summary>Spicetify applique deux fois ajoute deux fois ses scripts (et xpui-modules.js) : on garde le premier.</summary>
    internal static string DedupeScripts(string html)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return Regex.Replace(html, @"<script\b[^>]*\bsrc\s*=\s*['""]([^'""]+)['""][^>]*>\s*</script>\s*", m => seen.Add(m.Groups[1].Value) ? m.Value : "");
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

    /// <summary>Notre feuille est bien en place dans l'interface que Spotify chargera.</summary>
    private static bool SpotifySkinInPlace()
    {
        try
        {
            if (File.Exists(SpaFile))
            {
                using var z = ZipFile.OpenRead(SpaFile);
                return ReadEntry(z, "index.html") is { } h && h.Contains(Marker) && z.GetEntry(CssEntry) != null;
            }
            return File.Exists(XpuiIndex) && File.ReadAllText(XpuiIndex, Encoding.UTF8).Contains(Marker) && File.Exists(Path.Combine(XpuiDir, CssEntry));
        }
        catch { return false; }
    }

    // ================================================================== Discord

    private static string DiscordCssFile => Path.Combine(Paths.DataDir, "skins", "discord.css");
    private static string DiscordPortFile => Path.Combine(Paths.DataDir, "skins", "discord.ports");
    private static string DiscordBackupDir => Path.Combine(Paths.DataDir, "backup", "discord");

    private static readonly (string Local, string Roaming, string Process)[] DiscordFlavors =
    [
        ("Discord", "discord", "Discord"),
        ("DiscordPTB", "discordptb", "DiscordPTB"),
        ("DiscordCanary", "discordcanary", "DiscordCanary"),
    ];

    /// <summary>Discord (stable, PTB ou Canary ; classique ou "phoenix") installe.</summary>
    public static bool DiscordInstalled
    {
        get
        {
            try { return DiscordFlavors.Any(f => PhoenixExe(f.Local) != null) || DiscordCoreFiles().Any(); }
            catch { return false; }
        }
    }

    /// <summary>Discord est ouvert (y compris reduit dans la zone de notification).</summary>
    public static bool DiscordRunning => DiscordFlavors.Any(f => ProcessRunning(f.Process));

    /// <summary>Les couleurs sont injectees en direct dans un Discord "phoenix" ouvert.</summary>
    public static bool DiscordLive => _live;

    /// <summary>Discord est ouvert mais n'a pas encore nos couleurs : il faut le relancer avec le bouton.</summary>
    public static bool DiscordNeedsRestart
    {
        get
        {
            try { return !_live && DiscordFlavors.Any(f => ProcessRunning(f.Process) && PhoenixActive(f.Local, out _)); }
            catch { return false; }
        }
    }

    /// <summary>index.js du module discord_desktop_core de la version la plus recente de chaque Discord classique installe.</summary>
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

    /// <summary>Discord.exe de la version "phoenix" (Discord 2.x : %LOCALAPPDATA%\Discord\phoenix-2.0.x\Discord.exe), ou null.</summary>
    internal static string? PhoenixExe(string flavorLocal)
    {
        try
        {
            var root = Path.Combine(Local, flavorLocal);
            if (!Directory.Exists(root)) return null;
            string? Exe(string dir)
            {
                if (!Directory.Exists(dir)) return null;
                // nom de l'executable donne par Discord lui-meme
                try
                {
                    var pk = Path.Combine(dir, "discord-packaging.json");
                    if (File.Exists(pk))
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(pk));
                        if (doc.RootElement.TryGetProperty("runtime_executable", out var re) && re.GetString() is { Length: > 0 } n && File.Exists(Path.Combine(dir, n)))
                            return Path.Combine(dir, n);
                    }
                }
                catch { }
                foreach (var n in new[] { flavorLocal + ".exe", "Discord.exe" })
                    if (File.Exists(Path.Combine(dir, n))) return Path.Combine(dir, n);
                return null;
            }
            // version choisie par le lanceur (install-state\phoenix.toml : next = "2.0.102170")
            var st = Path.Combine(root, "install-state", "phoenix.toml");
            if (File.Exists(st) && Regex.Match(File.ReadAllText(st), "next\\s*=\\s*\"([^\"]+)\"") is { Success: true } m
                && Exe(Path.Combine(root, "phoenix-" + m.Groups[1].Value)) is { } chosen)
                return chosen;
            return Directory.EnumerateDirectories(root, "phoenix-*")
                .Select(d => (Dir: d, V: ParseVersion(Path.GetFileName(d)["phoenix-".Length..])))
                .Where(x => x.V != null).OrderByDescending(x => x.V)
                .Select(x => Exe(x.Dir)).FirstOrDefault(x => x != null);
        }
        catch { return null; }
    }

    /// <summary>Le Discord lance est la version "phoenix" (et non l'ancienne version Electron encore presente sur le disque).</summary>
    internal static bool PhoenixActive(string flavorLocal, out string? exe)
    {
        exe = PhoenixExe(flavorLocal);
        if (exe == null) return false;
        var root = Path.Combine(Local, flavorLocal);
        // un Discord ouvert dit lequel est utilise
        foreach (var path in new[] { Path.GetFileNameWithoutExtension(exe), flavorLocal }.Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(ProcessPaths))
        {
            if (path.Contains(Path.DirectorySeparatorChar + "phoenix-", StringComparison.OrdinalIgnoreCase)) return true;
            if (path.StartsWith(Path.Combine(root, "app-"), StringComparison.OrdinalIgnoreCase)) return false;
        }
        try
        {
            var ls = Path.Combine(root, "launcher_settings.toml");
            if (File.Exists(ls) && Regex.IsMatch(File.ReadAllText(ls), "distribution\\s*=\\s*\"legacy\"", RegexOptions.IgnoreCase)) return false;
        }
        catch { }
        return true;
    }

    /// <summary>Bloc ajoute en tete de index.js (Discord classique). Tout est protege : Discord demarre meme si la feuille manque.</summary>
    internal static string DiscordJsBlock(string cssPath) => $$"""
        {{JsBegin}} (ajoute par WenexaShell : couleurs du shell, retire avec "Restaurer")
        try {
          (function () {
            const fs = require('fs');
            const electron = require('electron');
            const app = electron.app;
            const cssPath = {{JsonSerializer.Serialize(cssPath)}};
            const read = () => { try { return fs.readFileSync(cssPath, 'utf8'); } catch (e) { return null; } };
            let css = read();
            const keys = new WeakMap();
            const all = new Set();
            const apply = (wc) => {
              try {
                if (!wc || wc.isDestroyed()) return;
                const old = keys.get(wc);
                keys.delete(wc);
                const drop = () => { try { if (old && !wc.isDestroyed()) wc.removeInsertedCSS(old).catch(() => {}); } catch (e) {} };
                if (!css) { drop(); return; }
                wc.insertCSS(css).then((k) => { if (!wc.isDestroyed()) keys.set(wc, k); drop(); }).catch(() => {});
              } catch (e) {}
            };
            const hook = (wc) => {
              try {
                if (!wc || all.has(wc)) return;
                const type = typeof wc.getType === 'function' ? wc.getType() : 'window';
                if (type !== 'window' && type !== 'browserView' && type !== 'webview') return;
                all.add(wc);
                // chaque chargement de page efface les feuilles ajoutees : on la remet
                wc.on('dom-ready', () => { keys.delete(wc); apply(wc); });
                wc.once('destroyed', () => { all.delete(wc); });
                if (!wc.isLoading() && wc.getURL()) apply(wc);
              } catch (e) {}
            };
            app.on('web-contents-created', (_e, wc) => hook(wc));
            const start = () => { try { electron.webContents.getAllWebContents().forEach(hook); } catch (e) {} };
            if (app.isReady()) start(); else app.once('ready', start);
            // le shell reecrit la feuille a chaque changement de theme : rechargement a chaud
            fs.watchFile(cssPath, { interval: 1000 }, (cur, prev) => {
              if (cur.mtimeMs === prev.mtimeMs && cur.size === prev.size) return;
              css = read();
              all.forEach((wc) => apply(wc));
            });
            app.once('will-quit', () => { try { fs.unwatchFile(cssPath); } catch (e) {} });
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
                var phoenix = DiscordFlavors.Where(f => PhoenixActive(f.Local, out _)).Select(f => f.Local).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // l'ancienne version Electron reste souvent sur le disque : inutile de la modifier si phoenix est utilise
                var cores = DiscordCoreFiles().Where(c => !phoenix.Contains(c.Flavor)).ToList();
                if (cores.Count == 0 && phoenix.Count == 0) return "Discord est introuvable.";

                var css = DiscordCss(p);
                Directory.CreateDirectory(Path.GetDirectoryName(DiscordCssFile)!);
                if (!File.Exists(DiscordCssFile) || File.ReadAllText(DiscordCssFile, Encoding.UTF8) != css)
                    WriteText(DiscordCssFile, css);

                if (phoenix.Count > 0) SetLiveCss(css);

                int patched = 0, failed = 0;
                foreach (var (flavor, file) in cores)
                {
                    try { if (PatchDiscordIndex(file, flavor, DiscordCssFile, DiscordBackupDir)) patched++; }
                    catch (Exception ex) { failed++; Log.Error("Habillage de " + flavor, ex); }
                }
                if (failed > 0 && patched == 0 && phoenix.Count == 0) return "Impossible de modifier Discord (fichier protégé ?).";
                if (patched > 0)
                {
                    Log.Info($"Discord habille aux couleurs du shell ({patched} installation(s) classique(s))");
                    return DiscordRunning
                        ? "Redémarre Discord une fois (bouton « Appliquer et redémarrer Discord ») pour activer les couleurs ; ensuite elles suivront le shell en direct."
                        : "Discord prendra les couleurs au prochain démarrage.";
                }
                if (phoenix.Count > 0 && !_live && !_phoenixHinted)
                {
                    _phoenixHinted = true;
                    Log.Info("Discord phoenix (WebView2) : couleurs injectees en direct apres un lancement par WenexaShell");
                    return "Cette version de Discord ne peut plus être modifiée sur le disque : clique sur « Appliquer et redémarrer Discord » (Intégrations) pour activer les couleurs, elles suivront ensuite le shell en direct.";
                }
                return null;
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

    /// <summary>Remet Discord comme avant (classique : au prochain demarrage ; phoenix : tout de suite).</summary>
    public static void RestoreDiscord()
    {
        lock (Gate)
        {
            try
            {
                // phoenix : la boucle en direct retire la feuille des fenetres ouvertes puis s'arrete
                _discordWanted = false;
                _discordCss = null;
                Interlocked.Increment(ref _cssVersion);
                _phoenixHinted = false;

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

    // ================================================================== Discord phoenix : couleurs en direct

    // Discord 2.x affiche son interface dans WebView2. Lance avec WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS
    // = --remote-debugging-port=N (variable donnee au seul processus relance, rien de permanent), il ouvre un
    // port local (127.0.0.1) par lequel on pose une balise <style id="wenexa-skin"> dans chaque page Discord,
    // et un script qui la remet a chaque rechargement. Le port disparait a la fermeture de Discord.

    private static readonly object LiveLock = new();
    private static Task? _liveTask;
    private static volatile bool _discordWanted, _live, _phoenixHinted;
    private static volatile string? _discordCss;
    private static int _cssVersion;
    private static readonly Dictionary<string, CdpPage> LivePages = new();
    private static readonly HttpClient Cdp = new(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(1) }) { Timeout = TimeSpan.FromSeconds(2) };

    private static void SetLiveCss(string css)
    {
        if (_discordCss != css)
        {
            _discordCss = css;
            Interlocked.Increment(ref _cssVersion);
        }
        _discordWanted = true;
        StartLive();
    }

    private static void StartLive()
    {
        lock (LiveLock)
        {
            if (_liveTask != null) return;
            _liveTask = Task.Run(LiveLoop);
        }
    }

    private static async Task LiveLoop()
    {
        while (true)
        {
            try { _live = await LiveTick(); }
            catch (Exception ex) { _live = false; Log.Error("Couleurs de Discord en direct", ex); }
            lock (LiveLock)
            {
                if (!_discordWanted && LivePages.Count == 0) { _live = false; _liveTask = null; return; }
            }
            await Task.Delay(_live ? 2000 : 4000);
        }
    }

    private static List<int> KnownPorts()
    {
        try
        {
            if (!File.Exists(DiscordPortFile)) return [];
            return File.ReadAllLines(DiscordPortFile).Select(l => int.TryParse(l.Trim(), out var n) ? n : 0).Where(n => n is > 1024 and < 65536).Distinct().ToList();
        }
        catch { return []; }
    }

    private static void RememberPort(int port)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DiscordPortFile)!);
            var ports = KnownPorts();
            ports.Remove(port);
            ports.Insert(0, port);
            File.WriteAllLines(DiscordPortFile, ports.Take(3).Select(n => n.ToString()));
        }
        catch (Exception ex) { Log.Error("Port de Discord", ex); }
    }

    /// <summary>Un passage : relie les pages Discord ouvertes, leur envoie la feuille si elle a change. Vrai si au moins une page a nos couleurs.</summary>
    private static async Task<bool> LiveTick()
    {
        bool wanted = _discordWanted;
        string? css = wanted ? _discordCss : null;
        int version = Volatile.Read(ref _cssVersion);
        if (wanted && css == null && File.Exists(DiscordCssFile))
        {
            css = File.ReadAllText(DiscordCssFile, Encoding.UTF8);
            _discordCss = css;
        }

        var seen = new HashSet<string>();
        if (DiscordRunning)
        {
            foreach (var port in KnownPorts())
            {
                var targets = await ListTargets(port);
                if (targets == null) continue;
                foreach (var (id, ws) in targets)
                {
                    var key = port + "/" + id;
                    seen.Add(key);
                    if (!LivePages.TryGetValue(key, out var page) || !page.Open)
                    {
                        page?.Dispose();
                        LivePages.Remove(key);
                        if (!wanted) continue;
                        page = await CdpPage.Connect(ws);
                        if (page == null) continue;
                        LivePages[key] = page;
                    }
                    try
                    {
                        // deja a jour : on verifie juste que la balise est toujours la (rechargement, nouvelle page...)
                        if (page.Version == version && (css == null || await page.HasStyle())) continue;
                        await page.Push(css, version);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Envoi des couleurs a Discord", ex);
                        page.Dispose();
                        LivePages.Remove(key);
                    }
                }
            }
        }
        foreach (var key in LivePages.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            LivePages[key].Dispose();
            LivePages.Remove(key);
        }
        if (!wanted)
        {
            // couleurs retirees partout : on se deconnecte
            foreach (var pg in LivePages.Values) pg.Dispose();
            LivePages.Clear();
            return false;
        }
        return LivePages.Values.Any(pg => pg.Version == version && pg.Open);
    }

    /// <summary>Pages Discord exposees par le port de debogage (id, adresse websocket), null si le port ne repond pas.</summary>
    private static async Task<List<(string Id, string Ws)>?> ListTargets(int port)
    {
        try
        {
            var json = await Cdp.GetStringAsync($"http://127.0.0.1:{port}/json/list");
            using var doc = JsonDocument.Parse(json);
            var list = new List<(string, string)>();
            foreach (var t in doc.RootElement.EnumerateArray())
            {
                string type = t.TryGetProperty("type", out var ty) ? ty.GetString() ?? "" : "";
                string url = t.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                string? id = t.TryGetProperty("id", out var i) ? i.GetString() : null;
                string? ws = t.TryGetProperty("webSocketDebuggerUrl", out var w) ? w.GetString() : null;
                if (type != "page" || id == null || ws == null) continue;
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) continue;
                // uniquement les pages de Discord (pas les pages de paiement ou externes)
                bool discord = uri.Host.Equals("discord.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".discord.com", StringComparison.OrdinalIgnoreCase)
                               || uri.Host.Equals("discordapp.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".discordapp.com", StringComparison.OrdinalIgnoreCase)
                               || uri.Scheme.StartsWith("discord", StringComparison.OrdinalIgnoreCase);
                if (!discord) continue;
                if (!Uri.TryCreate(ws, UriKind.Absolute, out var wsUri) || !(wsUri.IsLoopback)) continue;
                list.Add((id, ws));
            }
            return list;
        }
        catch { return null; }
    }

    /// <summary>Script pose dans la page : met (ou met a jour) la balise de style, en dernier dans le document.</summary>
    private static string BootJs(string css) =>
        "(()=>{try{const id='wenexa-skin',css=" + JsonSerializer.Serialize(css) + ";"
        + "const put=()=>{const r=document.documentElement;if(!r)return false;let s=document.getElementById(id);"
        + "if(!s){s=document.createElement('style');s.id=id;}if(s.textContent!==css)s.textContent=css;"
        + "if(s.parentNode!==r||s.nextElementSibling)r.appendChild(s);return true;};"
        + "if(!put())document.addEventListener('readystatechange',put,{once:true});"
        + "document.addEventListener('DOMContentLoaded',put,{once:true});}catch(e){}})();";

    private const string RemoveJs = "(()=>{try{const s=document.getElementById('wenexa-skin');if(s)s.remove();}catch(e){}})();";

    /// <summary>Connexion au protocole de debogage d'une page (requetes une par une, aucun evenement active).</summary>
    private sealed class CdpPage : IDisposable
    {
        private readonly ClientWebSocket _ws;
        private int _seq;
        private string? _scriptId;
        private bool _pageOn;
        public int Version = -1;

        private CdpPage(ClientWebSocket ws) => _ws = ws;

        public bool Open => _ws.State == WebSocketState.Open;

        public static async Task<CdpPage?> Connect(string url)
        {
            var ws = new ClientWebSocket();
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            try
            {
                using var cts = new CancellationTokenSource(3000);
                await ws.ConnectAsync(new Uri(url), cts.Token);
                return new CdpPage(ws);
            }
            catch (Exception ex)
            {
                Log.Error("Connexion a Discord", ex);
                ws.Dispose();
                return null;
            }
        }

        private async Task<JsonElement?> Call(string method, object args)
        {
            int id = ++_seq;
            var msg = JsonSerializer.Serialize(new Dictionary<string, object> { ["id"] = id, ["method"] = method, ["params"] = args });
            using var cts = new CancellationTokenSource(5000);
            await _ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(msg)), WebSocketMessageType.Text, true, cts.Token);
            var buf = new byte[32 * 1024];
            while (true)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do
                {
                    r = await _ws.ReceiveAsync(new ArraySegment<byte>(buf), cts.Token);
                    if (r.MessageType == WebSocketMessageType.Close) throw new WebSocketException("page fermee");
                    ms.Write(buf, 0, r.Count);
                } while (!r.EndOfMessage);
                using var doc = JsonDocument.Parse(ms.ToArray());
                if (!doc.RootElement.TryGetProperty("id", out var rid) || rid.ValueKind != JsonValueKind.Number || rid.GetInt32() != id) continue;
                return doc.RootElement.TryGetProperty("result", out var res) ? res.Clone() : null;
            }
        }

        public async Task<bool> HasStyle()
        {
            var r = await Call("Runtime.evaluate", new { expression = "!!document.getElementById('wenexa-skin')", returnByValue = true });
            return r is { } e && e.TryGetProperty("result", out var res) && res.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.True;
        }

        /// <summary>Envoie la feuille (ou la retire si css est null) a la page et a ses prochains chargements.</summary>
        public async Task Push(string? css, int version)
        {
            // sans le domaine Page actif, les scripts "a chaque nouveau document" ne sont pas executes
            if (!_pageOn) { await Call("Page.enable", new { }); _pageOn = true; }
            if (_scriptId != null)
            {
                await Call("Page.removeScriptToEvaluateOnNewDocument", new { identifier = _scriptId });
                _scriptId = null;
            }
            if (css != null)
            {
                var src = BootJs(css);
                var r = await Call("Page.addScriptToEvaluateOnNewDocument", new { source = src });
                if (r is { } e && e.TryGetProperty("identifier", out var i)) _scriptId = i.GetString();
                await Call("Runtime.evaluate", new { expression = src, returnByValue = true });
            }
            else await Call("Runtime.evaluate", new { expression = RemoveJs, returnByValue = true });
            Version = version;
        }

        public void Dispose()
        {
            try { _ws.Abort(); } catch { }
            _ws.Dispose();
        }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try { return ((IPEndPoint)l.LocalEndpoint).Port; }
        finally { l.Stop(); }
    }

    // ================================================================== redemarrage des applis

    /// <summary>
    /// Ferme Spotify proprement (WM_CLOSE, puis arret force apres quelques secondes), applique les couleurs
    /// (y compris le retrait de Spicetify, qui demande Spotify ferme) et le relance. Vrai si les couleurs sont en place.
    /// A appeler uniquement sur demande de l'utilisateur.
    /// </summary>
    public static Task<bool> RestartSpotifyAsync() => Task.Run(async () =>
    {
        try
        {
            if (!File.Exists(SpotifyExe)) return false;
            if (!await CloseAppAsync(["Spotify"], 4000, 8000))
            {
                Log.Info("Spotify ne se ferme pas : redemarrage annule");
                return false;
            }
            var msg = ApplySpotify(Theme.Current);
            if (msg != null) Log.Info("Spotify : " + msg);
            bool ok = !_spotifyPending && SpotifySkinInPlace();
            Process.Start(new ProcessStartInfo(SpotifyExe) { UseShellExecute = true, WorkingDirectory = SpotifyDir })?.Dispose();
            Log.Info(ok ? "Spotify relance avec les couleurs du shell" : "Spotify relance, mais ses couleurs n'ont pas pu etre appliquees");
            return ok;
        }
        catch (Exception ex)
        {
            Log.Error("Redemarrage de Spotify", ex);
            return false;
        }
    });

    /// <summary>
    /// Ferme Discord (WM_CLOSE puis arret force : il se reduit sinon dans la zone de notification), applique
    /// les couleurs et le relance. Pour Discord "phoenix", la relance ouvre le port local qui permet les couleurs
    /// en direct ; on attend qu'elles soient en place. A appeler uniquement sur demande de l'utilisateur.
    /// </summary>
    public static Task<bool> RestartDiscordAsync() => Task.Run(async () =>
    {
        try
        {
            var msg = ApplyDiscord(Theme.Current);
            if (msg != null) Log.Info("Discord : " + msg);

            // Discord ouverts, sinon le premier installe (stable d'abord)
            var flavors = DiscordFlavors.Where(f => ProcessRunning(f.Process)).ToList();
            if (flavors.Count == 0)
                flavors = DiscordFlavors.Where(f => PhoenixExe(f.Local) != null || DiscordCoreFiles().Any(c => c.Flavor == f.Local)).Take(1).ToList();
            if (flavors.Count == 0) return false;

            bool ok = true, anyPhoenix = false;
            foreach (var f in flavors)
            {
                bool phoenix = PhoenixActive(f.Local, out var pexe); // avant la fermeture : le processus ouvert le dit
                if (!await CloseAppAsync([f.Process], 2500, 8000))
                {
                    Log.Info(f.Local + " ne se ferme pas : redemarrage annule");
                    ok = false;
                    continue;
                }
                var root = Path.Combine(Local, f.Local);
                ProcessStartInfo psi;
                if (phoenix && pexe != null)
                    psi = new ProcessStartInfo(pexe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(pexe)! };
                else if (File.Exists(Path.Combine(root, "Update.exe")))
                    psi = new ProcessStartInfo(Path.Combine(root, "Update.exe"), "--processStart " + f.Process + ".exe") { UseShellExecute = false, WorkingDirectory = root };
                else if (File.Exists(Path.Combine(root, f.Process + ".exe")))
                    psi = new ProcessStartInfo(Path.Combine(root, f.Process + ".exe")) { UseShellExecute = false, WorkingDirectory = root };
                else { ok = false; continue; }

                if (phoenix)
                {
                    int port = FreePort();
                    var extra = Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS");
                    psi.Environment["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = ((extra ?? "") + " --remote-debugging-port=" + port).Trim();
                    RememberPort(port);
                    anyPhoenix = true;
                }
                Process.Start(psi)?.Dispose();
                Log.Info(f.Local + " relance" + (phoenix ? " (couleurs en direct)" : ""));
            }
            if (anyPhoenix)
            {
                if (_discordCss == null && File.Exists(DiscordCssFile)) _discordCss = File.ReadAllText(DiscordCssFile, Encoding.UTF8);
                _discordWanted = true;
                StartLive();
                // Discord met quelques secondes a ouvrir sa fenetre
                var until = DateTime.UtcNow.AddSeconds(40);
                while (!_live && DateTime.UtcNow < until) await Task.Delay(1000);
                if (!_live) Log.Info("Discord relance, mais ses pages ne repondent pas encore au shell");
                ok &= _live;
            }
            return ok;
        }
        catch (Exception ex)
        {
            Log.Error("Redemarrage de Discord", ex);
            return false;
        }
    });

    private static bool ProcessRunning(string name)
    {
        try
        {
            var ps = Process.GetProcessesByName(name);
            bool r = ps.Length > 0;
            foreach (var p in ps) p.Dispose();
            return r;
        }
        catch { return false; }
    }

    /// <summary>Heure de demarrage du plus ancien processus de ce nom (le principal), ou null s'il n'est pas ouvert.</summary>
    private static DateTime? StartTime(string name)
    {
        DateTime? first = null;
        try
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { var t = p.StartTime; if (first == null || t < first) first = t; } catch { }
                p.Dispose();
            }
        }
        catch { }
        return first;
    }

    private static List<string> ProcessPaths(string name)
    {
        var list = new List<string>();
        try
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { if (p.MainModule?.FileName is { } f) list.Add(f); } catch { }
                p.Dispose();
            }
        }
        catch { }
        return list;
    }

    /// <summary>
    /// Demande la fermeture des fenetres principales (WM_CLOSE), attend, puis arrete ce qui reste.
    /// Vrai quand plus aucun processus de ces noms ne tourne.
    /// </summary>
    private static async Task<bool> CloseAppAsync(string[] names, int graceMs, int killMs)
    {
        bool Alive() => names.Any(ProcessRunning);
        if (!Alive()) return true;

        var pids = new HashSet<uint>();
        foreach (var n in names)
            foreach (var p in Process.GetProcessesByName(n)) { pids.Add((uint)p.Id); p.Dispose(); }
        const uint WM_CLOSE = 0x0010;
        var targets = new List<IntPtr>();
        W32.EnumWindows((h, _) =>
        {
            W32.GetWindowThreadProcessId(h, out uint pid);
            if (!pids.Contains(pid) || W32.GetWindowTextLength(h) == 0) return true;
            var cls = new StringBuilder(64);
            W32.GetClassName(h, cls, cls.Capacity);
            var c = cls.ToString();
            if (c.Contains("IME", StringComparison.OrdinalIgnoreCase) || c.StartsWith("MSCTF", StringComparison.OrdinalIgnoreCase)) return true;
            // fenetres visibles, et fenetre principale cachee de Chromium (appli reduite dans la zone de notification)
            if (W32.IsWindowVisible(h) || c.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) targets.Add(h);
            return true;
        }, IntPtr.Zero);
        foreach (var h in targets) W32.PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

        var until = DateTime.UtcNow.AddMilliseconds(graceMs);
        while (Alive() && DateTime.UtcNow < until) await Task.Delay(250);

        if (Alive())
        {
            foreach (var n in names)
                foreach (var p in Process.GetProcessesByName(n))
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                    p.Dispose();
                }
            until = DateTime.UtcNow.AddMilliseconds(killMs);
            while (Alive() && DateTime.UtcNow < until) await Task.Delay(250);
        }
        if (Alive()) return false;
        // les fichiers (xpui.spa, profil WebView2) se liberent juste apres la fin des processus
        await Task.Delay(1000);
        return true;
    }

    private static class W32
    {
        public delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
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
            if (_spotifyRestorePending && !SpotifyRunning) RestoreSpotify();
            if (spotify && File.Exists(SpotifyExe))
            {
                bool need = _spotifyPending && !SpotifyRunning;
                if (!need && File.Exists(SpaFile) && Changed(SpaFile))
                {
                    using (var z = ZipFile.OpenRead(SpaFile))
                        need = ReadEntry(z, "index.html") is { } h && !h.Contains(Marker) || z.GetEntry(CssEntry) == null;
                    if (!need) Remember(SpaFile);
                }
                if (!need && File.Exists(XpuiIndex) && Changed(XpuiIndex))
                {
                    need = !File.ReadAllText(XpuiIndex, Encoding.UTF8).Contains(Marker) || !File.Exists(Path.Combine(XpuiDir, CssEntry));
                    if (!need) Remember(XpuiIndex);
                }
                // dossier de Spicetify encore la (Spotify etait ouvert) : on termine des qu'il est ferme
                if (!need && !File.Exists(SpaFile) && File.Exists(XpuiIndex) && !SpotifyRunning && IsSpicetified(XpuiDir) && SpicetifyBackup("xpui.spa", SpotifyVersion()) != null)
                    need = true;
                if (need)
                {
                    Log.Info("Habillage de Spotify absent ou en attente : nouvelle application");
                    var msg = ApplySpotify(p);
                    if (msg != null) Log.Info("Spotify : " + msg);
                    if (File.Exists(SpaFile)) Remember(SpaFile);
                    if (File.Exists(XpuiIndex)) Remember(XpuiIndex);
                }
            }
            if (discord)
            {
                var phoenix = DiscordFlavors.Where(f => PhoenixActive(f.Local, out _)).Select(f => f.Local).ToHashSet(StringComparer.OrdinalIgnoreCase);
                bool need = !File.Exists(DiscordCssFile);
                foreach (var (flavor, file) in DiscordCoreFiles())
                {
                    if (phoenix.Contains(flavor) || !Changed(file)) continue;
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
                else if (phoenix.Count > 0 && (!_discordWanted || _liveTask == null))
                {
                    // shell redemarre alors que Discord tourne deja avec le port : on se reconnecte
                    if (_discordCss == null) _discordCss = File.ReadAllText(DiscordCssFile, Encoding.UTF8);
                    _discordWanted = true;
                    StartLive();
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
