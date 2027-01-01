using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Mises a jour depuis les Releases GitHub du projet : verification, telechargement verifie
/// (empreinte SHA-256 obligatoire), puis remplacement du programme par un petit script qui
/// attend la fermeture du shell, copie la nouvelle version (avec retour en arriere si besoin) et relance.
/// </summary>
public static class Updater
{
    public const string Repo = "Dexsirko/WenexaShell";
    private const string ZipName = "WenexaShell-win-x64.zip";

    public sealed record Release(string Tag, Version Version, string Notes, string ZipUrl, string? ShaUrl, long Size, DateTime Published, string PageUrl);

    public static Version Current { get; } = Normalize(typeof(App).Assembly.GetName().Version ?? new Version(0, 0, 0));
    public static string CurrentText => Current.ToString(3);

    /// <summary>Derniere version trouvee (null tant qu'on n'a pas verifie).</summary>
    public static Release? Latest { get; private set; }
    public static DateTime LastCheck { get; private set; }
    public static bool UpdateAvailable => Latest != null && Latest.Version > Current;
    public static event Action? Changed;

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        // identifiant generique : aucune information personnelle
        h.DefaultRequestHeaders.UserAgent.ParseAdd("WenexaShell-updater");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    private static Version Normalize(Version v) => new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));

    /// <summary>Dossier d'installation normal (installe par install.ps1).</summary>
    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "WenexaShell");

    /// <summary>Le programme tourne depuis son dossier d'installation (sinon : copie compilee a la main, pas de mise a jour automatique).</summary>
    public static bool CanSelfUpdate
    {
        get
        {
            try
            {
                var here = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\');
                return string.Equals(here, Path.GetFullPath(InstallDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    private static string UpdateDir => Path.Combine(Paths.DataDir, "update");

    /// <summary>Interroge GitHub. Renvoie un message d'erreur lisible, ou null si tout va bien.</summary>
    public static async Task<string?> CheckAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var json = await Http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest", cts.Token);
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string tag = r.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V').Split('-')[0], out var ver)) return $"Numéro de version illisible : {tag}";
            string? zip = null, sha = null; long size = 0;
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString();
                var url = a.GetProperty("browser_download_url").GetString();
                if (name == ZipName) { zip = url; size = a.GetProperty("size").GetInt64(); }
                else if (name == ZipName + ".sha256") sha = url;
            }
            if (zip == null) return $"La version {tag} ne contient pas encore son paquet (publication en cours ?).";
            var notes = r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            var date = r.TryGetProperty("published_at", out var d) && d.TryGetDateTime(out var dt) ? dt.ToLocalTime() : DateTime.Now;
            var page = r.TryGetProperty("html_url", out var hu) ? hu.GetString() ?? "" : $"https://github.com/{Repo}/releases";
            Latest = new Release(tag, Normalize(ver), notes, zip, sha, size, date, page);
            LastCheck = DateTime.Now;
            Changed?.Invoke();
            return null;
        }
        catch (TaskCanceledException) { return "GitHub ne répond pas (délai dépassé)."; }
        catch (HttpRequestException ex) { return "Impossible de joindre GitHub : " + ex.Message; }
        catch (Exception ex) { Log.Error("Recherche de mise a jour", ex); return "Recherche impossible : " + ex.Message; }
    }

    /// <summary>
    /// Telecharge la version, verifie son empreinte et la prepare dans un dossier a part.
    /// Renvoie le dossier prepare, ou leve une exception avec un message lisible.
    /// </summary>
    public static async Task<string> DownloadAsync(Release rel, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (rel.ShaUrl == null) throw new InvalidOperationException("Cette version n'a pas d'empreinte SHA-256 : mise à jour refusée par sécurité.");
        Directory.CreateDirectory(UpdateDir);
        var zipPath = Path.Combine(UpdateDir, $"WenexaShell-{rel.Tag}.zip");

        // empreinte attendue (GitHub l'envoie comme un fichier binaire)
        var shaText = await Http.GetStringAsync(rel.ShaUrl, ct);
        var expected = shaText.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant() ?? "";
        if (expected.Length != 64) throw new InvalidOperationException("Empreinte SHA-256 illisible.");

        using (var resp = await Http.GetAsync(rel.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? rel.Size;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(zipPath);
            var buf = new byte[81920];
            long done = 0; int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0) progress?.Report(Math.Min(1, done / (double)total));
            }
        }

        string actual;
        await using (var f = File.OpenRead(zipPath)) actual = Convert.ToHexString(await SHA256.HashDataAsync(f, ct)).ToLowerInvariant();
        if (actual != expected)
        {
            try { File.Delete(zipPath); } catch { }
            throw new InvalidOperationException("Empreinte SHA-256 différente : fichier abîmé ou modifié. Mise à jour annulée.");
        }

        // extraction sure (aucun chemin hors du dossier)
        var staging = Path.Combine(UpdateDir, "staging-" + rel.Tag);
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);
        var root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
        using (var z = ZipFile.OpenRead(zipPath))
            foreach (var e in z.Entries)
            {
                var target = Path.GetFullPath(Path.Combine(staging, e.FullName));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Paquet invalide (chemin suspect).");
                if (e.FullName.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                e.ExtractToFile(target, overwrite: true);
            }
        try { File.Delete(zipPath); } catch { }
        if (!File.Exists(Path.Combine(staging, "WenexaShell.exe"))) throw new InvalidOperationException("WenexaShell.exe absent du paquet.");
        Log.Info($"Mise a jour {rel.Tag} telechargee et verifiee (SHA-256)");
        return staging;
    }

    /// <summary>
    /// Lance le script de remplacement puis demande au shell de se fermer proprement
    /// (les fenetres sont rendues). Le script relance la nouvelle version.
    /// </summary>
    public static void ApplyAndRestart(string staging, Action quitShell)
    {
        using var res = typeof(Updater).Assembly.GetManifestResourceStream("WenexaShell.update.ps1")
                        ?? throw new InvalidOperationException("Script de mise à jour introuvable dans le programme.");
        Directory.CreateDirectory(UpdateDir);
        var script = Path.Combine(UpdateDir, "update.ps1");
        using (var f = File.Create(script)) res.CopyTo(f);
        var args = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\" -Staging \"{staging}\" -InstallDir \"{InstallDir}\" -ProcessId {Environment.ProcessId}";
        // dossier de travail hors du dossier d'installation (sinon il ne pourrait pas etre deplace)
        Process.Start(new ProcessStartInfo("powershell.exe", args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = UpdateDir });
        Log.Info("Mise a jour : remplacement du programme puis relance");
        quitShell();
    }

    /// <summary>Resume des notes de version (premieres lignes utiles, sans Markdown lourd).</summary>
    public static string ShortNotes(Release r, int maxLines = 8)
    {
        var lines = r.Notes.Replace("\r", "").Split('\n')
            .Select(l => l.Trim().TrimStart('#', '*', '-', ' ').Replace("**", "").Replace("`", ""))
            .Where(l => l.Length > 0 && !l.StartsWith("Co-Authored", StringComparison.OrdinalIgnoreCase) && !l.Contains("Generated with"))
            .Take(maxLines).ToList();
        return string.Join("\n", lines.Select(l => "•  " + l));
    }
}
