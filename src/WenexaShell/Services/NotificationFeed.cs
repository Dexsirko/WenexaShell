using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>Une notification affichee par le shell (venue de Windows ou du shell lui-meme).</summary>
public sealed class ShellNotification
{
    /// <summary>Identifiant : positif pour Windows (colonne Notification.Id), negatif pour le shell.</summary>
    public required long Id { get; init; }
    /// <summary>AppUserModelID de l'appli (null pour le shell).</summary>
    public string? AppId { get; init; }
    public required string AppName { get; init; }
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    /// <summary>Logo fourni par le toast (fichier local), deja charge et gele.</summary>
    public ImageSource? Image { get; init; }
    /// <summary>Glyphe Material a afficher a la place d'une icone (notifications du shell).</summary>
    public string? Glyph { get; init; }
    public DateTime Time { get; init; } = DateTime.Now;
    /// <summary>Argument d'activation par protocole du toast (ex. discord://...), si present.</summary>
    public string? LaunchUri { get; init; }
    public bool FromWindows => Id > 0;
}

/// <summary>
/// Lit les notifications de Windows dans sa base (wpndatabase.db, en lecture seule) et les publie
/// pour les bulles et le centre de notifications du shell. Ne doit jamais faire planter le shell :
/// en cas de probleme, il note l'erreur dans le journal et se desactive.
/// </summary>
public sealed class NotificationFeed
{
    private const int MaxHistory = 100;
    private static readonly TimeSpan PollEvery = TimeSpan.FromMilliseconds(1500);

    private static string DbPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Notifications", "wpndatabase.db");
    private static string StateFile => Path.Combine(Paths.DataDir, "notifications.json");
    private static string BannerBackup => Path.Combine(Paths.DataDir, "backup", "notification-banners.json");
    private static string CopyDir => Path.Combine(Path.GetTempPath(), "WenexaShell-notifications");

    private readonly Dispatcher _ui;
    private readonly List<ShellNotification> _history = new();
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<long> _dismissed = new();
    private long _clearedBelow;
    private long _lastId;
    private long _nextLocalId = -1;
    private Thread? _thread;
    private CancellationTokenSource? _cts;
    private SqliteConnection? _conn;
    private bool _copyMode;
    private (long, DateTime, long, DateTime) _copyStamp;
    private int _failures;
    private bool _disabled;
    private bool _doNotDisturb;

    /// <summary>Nouvelle notification (levee sur le fil de l'interface).</summary>
    public event Action<ShellNotification>? Arrived;
    /// <summary>L'historique a change (ajout, suppression, effacement). Leve sur le fil de l'interface.</summary>
    public event Action? HistoryChanged;
    /// <summary>Le mode Ne pas deranger a change.</summary>
    public event Action<bool>? DoNotDisturbChanged;

    /// <summary>Historique, le plus recent en premier. A lire sur le fil de l'interface.</summary>
    public IReadOnlyList<ShellNotification> History => _history;

    /// <summary>Faux si la lecture des notifications de Windows a echoue et a ete coupee.</summary>
    public bool Available => !_disabled;

    /// <summary>Ne pas deranger : les bulles ne s'affichent plus, l'historique continue de se remplir.</summary>
    public bool DoNotDisturb
    {
        get => _doNotDisturb;
        set { if (_doNotDisturb == value) return; _doNotDisturb = value; DoNotDisturbChanged?.Invoke(value); }
    }

    public NotificationFeed()
    {
        _ui = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    }

    public void Start()
    {
        if (_thread != null || _disabled) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _thread = new Thread(() => Run(token)) { IsBackground = true, Name = "WenexaShell notifications", Priority = ThreadPriority.BelowNormal };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        _thread = null;
        _cts = null;
    }

    /// <summary>Notification du shell lui-meme (appelable depuis n'importe quel fil).</summary>
    public void Post(string app, string title, string body, string? glyph)
    {
        _ui.BeginInvoke(() =>
        {
            var n = new ShellNotification
            {
                Id = _nextLocalId--, AppName = string.IsNullOrWhiteSpace(app) ? "WenexaShell" : app, Title = title ?? "", Body = body ?? "",
                Glyph = glyph ?? Icons.Bell, Time = DateTime.Now,
            };
            Add(n, raise: true);
        });
    }

    /// <summary>Retire une notification de l'historique (sans la supprimer de Windows).</summary>
    public void Dismiss(long id)
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(() => Dismiss(id)); return; }
        int i = _history.FindIndex(n => n.Id == id);
        if (i < 0) return;
        _history.RemoveAt(i);
        if (id > 0)
        {
            _dismissed.Add(id);
            SaveState();
        }
        HistoryChanged?.Invoke();
    }

    /// <summary>Vide l'historique (les notifications deja vues ne reviendront pas au prochain demarrage).</summary>
    public void Clear()
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(Clear); return; }
        if (_history.Count == 0) return;
        long max = _history.Where(n => n.Id > 0).Select(n => n.Id).DefaultIfEmpty(0).Max();
        _clearedBelow = Math.Max(_clearedBelow, Math.Max(max, Interlocked.Read(ref _lastId)));
        _dismissed.Clear();
        _history.Clear();
        SaveState();
        HistoryChanged?.Invoke();
    }

    /// <summary>Ouvre l'appli d'une notification (lien du toast si c'est un protocole, sinon l'appli via son AppUserModelID).</summary>
    public static void OpenApp(ShellNotification n)
    {
        try
        {
            if (n.LaunchUri is { } uri && Uri.TryCreate(uri, UriKind.Absolute, out var u) && !u.IsFile && !u.IsUnc
                && u.Scheme is not ("javascript" or "vbscript" or "data"))
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                return;
            }
            if (!string.IsNullOrWhiteSpace(n.AppId)) Launch.AppId(n.AppId);
        }
        catch (Exception ex) { Log.Error("Ouverture de l'appli d'une notification", ex); }
    }

    // ---------------------------------------------------------------- historique (fil de l'interface)

    private void Add(ShellNotification n, bool raise)
    {
        if (_history.Any(h => h.Id == n.Id)) return;
        int i = 0;
        while (i < _history.Count && _history[i].Time > n.Time) i++;
        _history.Insert(i, n);
        while (_history.Count > MaxHistory) _history.RemoveAt(_history.Count - 1);
        if (raise)
        {
            try { Arrived?.Invoke(n); } catch (Exception ex) { Log.Error("Affichage d'une notification", ex); }
        }
        HistoryChanged?.Invoke();
    }

    // ---------------------------------------------------------------- lecture de la base (fil de fond)

    private void Run(CancellationToken token)
    {
        try
        {
            LoadState();
            if (!File.Exists(DbPath)) { Disable("base des notifications de Windows introuvable", null); return; }
            if (!Connect()) return;

            // au demarrage : on reprend ce qui est encore dans le centre de Windows, sans bulles
            var existing = Query(0, initial: true);
            if (existing == null) return;
            long max = existing.Count > 0 ? existing.Max(e => e.Id) : 0;
            Interlocked.Exchange(ref _lastId, Math.Max(max, MaxId() ?? 0));
            if (existing.Count > 0)
                _ui.BeginInvoke(() =>
                {
                    foreach (var n in existing.Where(e => e.Id > _clearedBelow && !_dismissed.Contains(e.Id)).OrderBy(e => e.Id).TakeLast(50))
                        Add(n, raise: false);
                });
            Log.Info($"Notifications : lecture de Windows active ({(_copyMode ? "copie" : "directe")}).");

            while (!token.WaitHandle.WaitOne(PollEvery))
            {
                var fresh = Query(Interlocked.Read(ref _lastId), initial: false);
                if (fresh == null) { if (_disabled) return; continue; }
                foreach (var n in fresh.OrderBy(f => f.Id))
                {
                    Interlocked.Exchange(ref _lastId, Math.Max(Interlocked.Read(ref _lastId), n.Id));
                    if (n.AppId != null && File.Exists(BannerBackup)) HideBannerFor(n.AppId);
                    var item = n;
                    _ui.BeginInvoke(() => Add(item, raise: true));
                }
            }
        }
        catch (Exception ex) { Disable("lecture des notifications de Windows", ex); }
        finally
        {
            try { _conn?.Dispose(); } catch { }
            _conn = null;
        }
    }

    private void Disable(string what, Exception? ex)
    {
        _disabled = true;
        Log.Error($"Notifications desactivees : {what}", ex);
    }

    /// <summary>Ouvre la base en lecture seule ; si elle est verrouillee, travaille sur une copie.</summary>
    private bool Connect()
    {
        try
        {
            var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Shared }.ToString());
            c.Open();
            using (var cmd = c.CreateCommand()) { cmd.CommandText = "SELECT COUNT(*) FROM Notification"; cmd.ExecuteScalar(); }
            _conn = c;
            _copyMode = false;
            return true;
        }
        catch (Exception ex)
        {
            Log.Info($"Notifications : ouverture directe impossible ({ex.Message}), passage par une copie.");
        }
        try
        {
            _copyMode = true;
            _copyStamp = default;
            RefreshCopy(force: true);
            return _conn != null;
        }
        catch (Exception ex)
        {
            Disable("ouverture de la base des notifications", ex);
            return false;
        }
    }

    /// <summary>Recopie la base (et son journal WAL) dans un dossier temporaire si elle a change.</summary>
    private bool RefreshCopy(bool force)
    {
        string wal = DbPath + "-wal";
        var db = new FileInfo(DbPath);
        var w = new FileInfo(wal);
        var stamp = (db.Length, db.LastWriteTimeUtc, w.Exists ? w.Length : -1, w.Exists ? w.LastWriteTimeUtc : default);
        if (!force && stamp == _copyStamp && _conn != null) return false;
        _copyStamp = stamp;
        try { _conn?.Dispose(); } catch { }
        _conn = null;
        Directory.CreateDirectory(CopyDir);
        string target = Path.Combine(CopyDir, "wpndatabase.db");
        foreach (var f in new[] { target + "-wal", target + "-shm" }) if (File.Exists(f)) File.Delete(f);
        CopyShared(DbPath, target);
        if (w.Exists) CopyShared(wal, target + "-wal");
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = target, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        c.Open();
        _conn = c;
        return true;
    }

    private static void CopyShared(string from, string to)
    {
        using var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None);
        src.CopyTo(dst);
    }

    private long? MaxId()
    {
        try
        {
            using var cmd = _conn!.CreateCommand();
            cmd.CommandText = "SELECT MAX(Id) FROM Notification";
            return cmd.ExecuteScalar() is long l ? l : null;
        }
        catch { return null; }
    }

    /// <summary>Toasts d'Id superieur a <paramref name="after"/>. Null en cas d'echec.</summary>
    private List<ShellNotification>? Query(long after, bool initial)
    {
        try
        {
            if (_copyMode && !RefreshCopy(force: false) && !initial) return new List<ShellNotification>();
            if (_conn == null && !Connect()) return null;
            var list = new List<ShellNotification>();
            using (var cmd = _conn!.CreateCommand())
            {
                cmd.CommandText = "SELECT n.Id, n.Payload, n.ArrivalTime, h.PrimaryId FROM Notification n " +
                                  "LEFT JOIN NotificationHandler h ON h.RecordId = n.HandlerId " +
                                  "WHERE n.Type = 'toast' AND n.Id > $after ORDER BY n.Id DESC LIMIT 200";
                cmd.Parameters.AddWithValue("$after", after);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    long id = r.GetInt64(0);
                    string xml = r.IsDBNull(1) ? "" : r.GetValue(1) switch
                    {
                        byte[] b => Encoding.UTF8.GetString(b),
                        string s => s,
                        var o => o?.ToString() ?? "",
                    };
                    long ft = r.IsDBNull(2) ? 0 : r.GetInt64(2);
                    string? app = r.IsDBNull(3) ? null : r.GetString(3);
                    if (Parse(id, xml, ft, app) is { } n) list.Add(n);
                }
            }
            _failures = 0;
            return list;
        }
        catch (Exception ex)
        {
            _failures++;
            if (_failures == 1) Log.Error("Notifications : lecture de la base", ex);
            try { _conn?.Dispose(); } catch { }
            _conn = null;
            if (_failures >= 8) Disable("trop d'echecs de lecture", null);
            return null;
        }
    }

    // ---------------------------------------------------------------- toast XML

    private ShellNotification? Parse(long id, string xml, long filetime, string? appId)
    {
        try
        {
            xml = xml.Trim('\0', '\uFEFF', ' ', '\r', '\n', '\t');
            if (xml.Length == 0) return null;
            var doc = XDocument.Parse(xml);
            var toast = doc.Root;
            if (toast == null) return null;
            var bindings = toast.Descendants().Where(e => e.Name.LocalName == "binding").ToList();
            var binding = bindings.FirstOrDefault(b => string.Equals((string?)b.Attribute("template"), "ToastGeneric", StringComparison.OrdinalIgnoreCase))
                          ?? bindings.FirstOrDefault();
            var scope = (XElement?)binding ?? toast;

            var texts = scope.Elements().Where(e => e.Name.LocalName == "text" && (string?)e.Attribute("placement") != "attribution")
                .Select(e => e.Value.Trim()).Where(t => t.Length > 0).ToList();
            if (texts.Count == 0)
                texts = scope.Descendants().Where(e => e.Name.LocalName == "text").Select(e => e.Value.Trim()).Where(t => t.Length > 0).ToList();
            string title = texts.Count > 0 ? texts[0] : "";
            string body = string.Join("\n", texts.Skip(1));

            var images = scope.Elements().Where(e => e.Name.LocalName == "image").ToList();
            var logo = images.FirstOrDefault(e => string.Equals((string?)e.Attribute("placement"), "appLogoOverride", StringComparison.OrdinalIgnoreCase));
            string template = (string?)binding?.Attribute("template") ?? "";
            if (logo == null && template.StartsWith("ToastImage", StringComparison.OrdinalIgnoreCase))
                logo = images.FirstOrDefault(e => e.Attribute("placement") == null);
            var image = LoadImage((string?)logo?.Attribute("src"));

            string? launch = null;
            if (string.Equals((string?)toast.Attribute("activationType"), "protocol", StringComparison.OrdinalIgnoreCase))
                launch = (string?)toast.Attribute("launch");

            string appName = appId != null ? DisplayName(appId) : "Windows";
            if (title.Length == 0 && body.Length == 0) return null;
            if (title.Length == 0) { title = appName; }

            DateTime time = DateTime.Now;
            if (filetime > 0)
            {
                try { time = DateTime.FromFileTimeUtc(filetime).ToLocalTime(); } catch { }
            }
            return new ShellNotification { Id = id, AppId = appId, AppName = appName, Title = title, Body = body, Image = image, Time = time, LaunchUri = launch };
        }
        catch (Exception ex)
        {
            Log.Info($"Notifications : toast {id} illisible ({ex.Message}).");
            return null;
        }
    }

    /// <summary>Charge une image locale du toast (file:///, chemin absolu). Les images distantes sont ignorees.</summary>
    private static ImageSource? LoadImage(string? src)
    {
        if (string.IsNullOrWhiteSpace(src)) return null;
        try
        {
            string? path = null;
            if (Uri.TryCreate(src, UriKind.Absolute, out var u))
            {
                if (u.IsFile) path = u.LocalPath;
                else return null;
            }
            else if (Path.IsPathRooted(src)) path = src;
            if (path == null || !File.Exists(path)) return null;
            var bmp = new BitmapImage();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.DecodePixelWidth = 96;
                bmp.StreamSource = fs;
                bmp.EndInit();
            }
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- noms des applis

    private string DisplayName(string appId)
    {
        if (_names.TryGetValue(appId, out var name)) return name;
        // bulles d'icones de la zone de notification : Windows ne dit pas de quelle appli elles viennent
        if (appId.StartsWith("NotifyIconGeneratedAumid", StringComparison.OrdinalIgnoreCase)) return "Zone de notification";
        name = ShellDisplayName(appId) ?? CleanId(appId);
        _names[appId] = name;
        return name;
    }

    /// <summary>Nom affiche par l'explorateur pour shell:AppsFolder\id.</summary>
    private static string? ShellDisplayName(string appId)
    {
        try
        {
            var iid = typeof(IShellItem).GUID;
            SHCreateItemFromParsingName("shell:AppsFolder\\" + appId, IntPtr.Zero, ref iid, out var item);
            try
            {
                item.GetDisplayName(0 /* SIGDN_NORMALDISPLAY */, out var p);
                string? s = p != IntPtr.Zero ? Marshal.PtrToStringUni(p) : null;
                if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
                if (string.IsNullOrWhiteSpace(s) || s.Equals(appId, StringComparison.OrdinalIgnoreCase) || s.Contains('\\')) return null;
                return s.Trim();
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        catch { return null; }
    }

    /// <summary>"com.squirrel.Discord.Discord" -> "Discord", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App" -> "WindowsTerminal".</summary>
    public static string CleanId(string appId)
    {
        string s = appId.Trim();
        if (s.Contains('\\') || s.Contains('/'))
        {
            string f = Path.GetFileNameWithoutExtension(s.Replace('/', '\\').TrimEnd('\\'));
            if (f.Length > 0) return Capitalize(f);
        }
        int bang = s.IndexOf('!');
        if (bang > 0) s = s[..bang];
        int us = s.IndexOf('_');
        if (us > 0) s = s[..us];
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        var parts = s.Split('.', StringSplitOptions.RemoveEmptyEntries);
        string last = parts.Length > 0 ? parts[^1] : s;
        if (parts.Length > 1 && (last.Equals("App", StringComparison.OrdinalIgnoreCase) || last.Length <= 2)) last = parts[^2];
        return last.Length > 0 ? Capitalize(last) : appId;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, out IntPtr ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

    // ---------------------------------------------------------------- etat persistant

    private sealed class State
    {
        public long ClearedBelow { get; set; }
        public List<long> Dismissed { get; set; } = [];
    }

    private void LoadState()
    {
        try
        {
            if (!File.Exists(StateFile)) return;
            var s = JsonSerializer.Deserialize<State>(File.ReadAllText(StateFile));
            if (s == null) return;
            _ui.Invoke(() =>
            {
                _clearedBelow = s.ClearedBelow;
                foreach (var id in s.Dismissed) _dismissed.Add(id);
            });
        }
        catch (Exception ex) { Log.Error("Notifications : lecture de l'etat", ex); }
    }

    private void SaveState()
    {
        try
        {
            var ids = _dismissed.Where(i => i > _clearedBelow).OrderByDescending(i => i).Take(500).ToList();
            Directory.CreateDirectory(Paths.DataDir);
            File.WriteAllText(StateFile, JsonSerializer.Serialize(new State { ClearedBelow = _clearedBelow, Dismissed = ids }));
        }
        catch (Exception ex) { Log.Error("Notifications : enregistrement de l'etat", ex); }
    }

    // ---------------------------------------------------------------- bulles de Windows

    private const string SettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private static readonly object BannerGate = new();

    /// <summary>Vrai si les bulles de Windows sont masquees par le shell (une sauvegarde existe).</summary>
    public static bool WindowsBannersHidden => File.Exists(BannerBackup);

    /// <summary>
    /// Masque (show = false) ou rétablit les bulles de Windows. Les notifications restent dans le centre de Windows,
    /// donc le shell continue de les lire. Les anciennes valeurs sont sauvegardees pour pouvoir revenir en arriere.
    /// </summary>
    public static void SetWindowsBanners(bool show)
    {
        lock (BannerGate)
        {
            try
            {
                if (show) RestoreBanners();
                else
                {
                    foreach (var id in HandlerIds()) HideBannerFor(id);
                }
            }
            catch (Exception ex) { Log.Error("Notifications : reglage des bulles de Windows", ex); }
        }
    }

    private static List<string> HandlerIds()
    {
        var ids = new List<string>();
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Shared }.ToString());
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT PrimaryId FROM NotificationHandler WHERE PrimaryId IS NOT NULL";
            using var r = cmd.ExecuteReader();
            while (r.Read()) ids.Add(r.GetString(0));
        }
        catch (Exception ex) { Log.Error("Notifications : liste des applis", ex); }
        // les applis deja reglees dans le registre comptent aussi
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(SettingsKey);
            if (k != null) ids.AddRange(k.GetSubKeyNames());
        }
        catch { }
        return ids.Distinct(StringComparer.OrdinalIgnoreCase).Where(i => i.Length > 0).ToList();
    }

    private static Dictionary<string, int?> ReadBackup()
    {
        try
        {
            if (File.Exists(BannerBackup))
                return JsonSerializer.Deserialize<Dictionary<string, int?>>(File.ReadAllText(BannerBackup)) ?? new();
        }
        catch (Exception ex) { Log.Error("Notifications : lecture de la sauvegarde des bulles", ex); }
        return new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Met ShowBanner = 0 pour une appli, en notant d'abord l'ancienne valeur.</summary>
    private static void HideBannerFor(string appId)
    {
        lock (BannerGate)
        {
            try
            {
                var backup = new Dictionary<string, int?>(ReadBackup(), StringComparer.OrdinalIgnoreCase);
                if (backup.ContainsKey(appId) && File.Exists(BannerBackup)) return;
                using var k = Registry.CurrentUser.CreateSubKey(SettingsKey + "\\" + appId, writable: true);
                if (k == null) return;
                int? previous = k.GetValue("ShowBanner") is int v ? v : null;
                backup[appId] = previous;
                Directory.CreateDirectory(Path.GetDirectoryName(BannerBackup)!);
                File.WriteAllText(BannerBackup, JsonSerializer.Serialize(backup));
                k.SetValue("ShowBanner", 0, RegistryValueKind.DWord);
            }
            catch (Exception ex) { Log.Error($"Notifications : masquage des bulles de {appId}", ex); }
        }
    }

    private static void RestoreBanners()
    {
        if (!File.Exists(BannerBackup)) return;
        var backup = ReadBackup();
        foreach (var (appId, previous) in backup)
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(SettingsKey + "\\" + appId, writable: true);
                if (k == null) continue;
                if (previous is int v) k.SetValue("ShowBanner", v, RegistryValueKind.DWord);
                else k.DeleteValue("ShowBanner", throwOnMissingValue: false);
            }
            catch (Exception ex) { Log.Error($"Notifications : retour des bulles de {appId}", ex); }
        }
        try { File.Delete(BannerBackup); } catch (Exception ex) { Log.Error("Notifications : suppression de la sauvegarde des bulles", ex); }
    }
}
