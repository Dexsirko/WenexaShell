using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Explorateur aux couleurs du theme. Windows ne laisse pas recolorer le contenu de l'Explorateur de l'exterieur :
/// on s'appuie sur ExplorerBlurMica (open source, LGPL 3, github.com/Maplespe/ExplorerBlurMica), une extension de
/// l'Explorateur qui rend son fond translucide (Mica / acrylique) teinte d'une couleur au choix. Facultatif :
/// l'utilisateur l'installe d'un clic (Windows demande les droits administrateur pour l'enregistrer) et peut l'enlever.
/// </summary>
public static class ExplorerSkin
{
    private const string Version = "2.1.0";
    private const string Url = "https://github.com/Maplespe/ExplorerBlurMica/releases/download/2.1.0/Release_x64.zip";
    // empreinte publiee par GitHub pour ce fichier : un fichier modifie est refuse
    private const string Sha256 = "71f678c2356a11a18f9b1e3935d64e035c4f3db71ecf76ff3d27878694f358d5";

    public static string Dir => Path.Combine(Paths.DataDir, "ExplorerBlurMica");
    private static string Marker => Path.Combine(Dir, "wenexa-registered.txt");
    public static string? Dll => Directory.Exists(Dir) ? Directory.EnumerateFiles(Dir, "ExplorerBlurMica.dll", SearchOption.AllDirectories).FirstOrDefault() : null;

    /// <summary>Installe et enregistre (on garde une trace apres que regsvr32 a reussi).</summary>
    public static bool Installed => File.Exists(Marker) && Dll != null;

    /// <summary>Telecharge, verifie, extrait, ecrit les couleurs puis enregistre l'extension (fenetre UAC de Windows). Renvoie un message d'erreur ou null.</summary>
    public static async Task<string?> InstallAsync(Palette p, bool dark, IProgress<string>? progress = null)
    {
        try
        {
            progress?.Report("Téléchargement d'ExplorerBlurMica " + Version + "…");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("WenexaShell");
            var bytes = await http.GetByteArrayAsync(Url);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (hash != Sha256) return "Le fichier téléchargé ne correspond pas à l'empreinte attendue : installation annulée.";

            progress?.Report("Extraction…");
            Directory.CreateDirectory(Dir);
            using (var zip = new ZipArchive(new MemoryStream(bytes)))
            {
                foreach (var e in zip.Entries)
                {
                    if (e.FullName.EndsWith('/')) continue;
                    var dest = Path.GetFullPath(Path.Combine(Dir, e.FullName));
                    if (!dest.StartsWith(Path.GetFullPath(Dir), StringComparison.OrdinalIgnoreCase)) continue; // chemin piege
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    try { e.ExtractToFile(dest, overwrite: true); } catch (IOException) { /* DLL deja chargee par l'Explorateur : on garde l'ancienne */ }
                }
            }
            var dll = Dll;
            if (dll == null) return "ExplorerBlurMica.dll introuvable dans l'archive.";
            WriteConfig(p, dark);

            progress?.Report("Windows va demander l'autorisation d'enregistrer l'extension…");
            int code = await RunElevatedAsync("regsvr32.exe", $"/s \"{dll}\"");
            if (code != 0) return code == -1 ? "Autorisation refusée : rien n'a été enregistré." : $"L'enregistrement a échoué (code {code}).";
            File.WriteAllText(Marker, DateTime.Now.ToString("s"));
            Log.Info("ExplorerBlurMica enregistre : " + dll);
            progress?.Report("Installé : ferme et rouvre les fenêtres de l'Explorateur.");
            return null;
        }
        catch (Exception ex)
        {
            Log.Error("ExplorerBlurMica", ex);
            return "Installation impossible : " + ex.Message;
        }
    }

    /// <summary>Desenregistre l'extension (fenetre UAC). Les fichiers sont supprimes quand l'Explorateur les libere.</summary>
    public static async Task<string?> UninstallAsync()
    {
        try
        {
            var dll = Dll;
            if (dll != null)
            {
                int code = await RunElevatedAsync("regsvr32.exe", $"/s /u \"{dll}\"");
                if (code == -1) return "Autorisation refusée : l'extension est toujours là.";
            }
            try { File.Delete(Marker); } catch { }
            try { Directory.Delete(Dir, true); } catch { /* DLL encore chargee : supprimee au prochain essai */ }
            Log.Info("ExplorerBlurMica retire");
            return null;
        }
        catch (Exception ex) { Log.Error("ExplorerBlurMica (retrait)", ex); return ex.Message; }
    }

    /// <summary>Couleur de teinte = fond du theme ; relu par l'Explorateur a chaque nouvelle fenetre.</summary>
    public static void WriteConfig(Palette p, bool dark)
    {
        var dll = Dll;
        if (dll == null) return;
        var c = p.Surface;
        var ini = new StringBuilder()
            .AppendLine("[config]")
            .AppendLine("effect=2")          // Mica, teinte par la couleur ci-dessous
            .AppendLine("clearAddress=true")
            .AppendLine("clearBarBg=true")
            .AppendLine("clearWinUIBg=true")
            .AppendLine("showLine=false")
            .AppendLine("[light]")
            .AppendLine($"r={c.R}").AppendLine($"g={c.G}").AppendLine($"b={c.B}").AppendLine("a=150")
            .AppendLine("[dark]")
            .AppendLine($"r={c.R}").AppendLine($"g={c.G}").AppendLine($"b={c.B}").AppendLine("a=150")
            .ToString();
        var path = Path.Combine(Path.GetDirectoryName(dll)!, "config.ini");
        if (!File.Exists(path) || File.ReadAllText(path) != ini) File.WriteAllText(path, ini, new UTF8Encoding(false));
    }

    private static async Task<int> RunElevatedAsync(string exe, string args)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            if (p == null) return -1;
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return -1; } // UAC refuse
    }
}
