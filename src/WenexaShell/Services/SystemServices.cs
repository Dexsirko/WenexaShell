using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>Processeur, memoire, disque, reseau, batterie. Lu seulement quand quelqu'un regarde.</summary>
public sealed class SystemStats
{
    private ulong _lastIdle, _lastTotal;
    private long _lastRx, _lastTx;
    private DateTime _lastNet = DateTime.MinValue;

    public double Cpu { get; private set; }
    public double Memory { get; private set; }
    public double MemoryUsedGb { get; private set; }
    public double MemoryTotalGb { get; private set; }
    public double Disk { get; private set; }
    public double DiskFreeGb { get; private set; }
    public double DownKbps { get; private set; }
    public double UpKbps { get; private set; }

    public void Refresh()
    {
        if (Native.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            ulong i = idle.Value, total = kernel.Value + user.Value;
            if (_lastTotal != 0 && total > _lastTotal)
                Cpu = Math.Clamp(1.0 - (double)(i - _lastIdle) / (total - _lastTotal), 0, 1);
            _lastIdle = i; _lastTotal = total;
        }

        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (Native.GlobalMemoryStatusEx(ref m))
        {
            MemoryTotalGb = m.ullTotalPhys / 1073741824.0;
            MemoryUsedGb = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
            Memory = MemoryTotalGb > 0 ? MemoryUsedGb / MemoryTotalGb : 0;
        }

        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
            Disk = 1 - (double)d.AvailableFreeSpace / d.TotalSize;
            DiskFreeGb = d.AvailableFreeSpace / 1073741824.0;
        }
        catch { }

        try
        {
            long rx = 0, tx = 0;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var s = ni.GetIPv4Statistics();
                rx += s.BytesReceived; tx += s.BytesSent;
            }
            var now = DateTime.UtcNow;
            double sec = (now - _lastNet).TotalSeconds;
            if (_lastNet != DateTime.MinValue && sec > 0)
            {
                DownKbps = Math.Max(0, (rx - _lastRx) / 1024.0 / sec);
                UpKbps = Math.Max(0, (tx - _lastTx) / 1024.0 / sec);
            }
            _lastRx = rx; _lastTx = tx; _lastNet = now;
        }
        catch { }
    }

    public static (bool Connected, bool Wifi) Network()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (ni.GetIPProperties().GatewayAddresses.Count == 0) continue;
                return (true, ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
            }
        }
        catch { }
        return (false, false);
    }

    /// <summary>Pourcentage de batterie, ou null sur un PC fixe.</summary>
    public static (int Percent, bool Charging)? Battery()
    {
        var ps = System.Windows.Forms.SystemInformation.PowerStatus;
        if (ps.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)
            || ps.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.Unknown) return null;
        return ((int)Math.Round(ps.BatteryLifePercent * 100), ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online);
    }

    public static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);
}

/// <summary>Volume du peripherique de sortie par defaut (et suivi des changements).</summary>
public sealed class AudioService : IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator _enum = new();
    private MMDevice? _device;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;

    public event Action<float, bool>? VolumeChanged;

    public AudioService()
    {
        try { _enum.RegisterEndpointNotificationCallback(this); } catch { }
        Bind();
    }

    private void Bind()
    {
        try
        {
            if (_device != null) _device.AudioEndpointVolume.OnVolumeNotification -= OnNotify;
            _device = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            _device.AudioEndpointVolume.OnVolumeNotification += OnNotify;
        }
        catch (Exception ex) { _device = null; Log.Error("Audio indisponible", ex); }
    }

    private void OnNotify(AudioVolumeNotificationData d) => Post(() => VolumeChanged?.Invoke(d.MasterVolume, d.Muted));

    private void Post(Action a)
    {
        if (_ui != null) _ui.Post(_ => a(), null); else a();
    }

    public float Volume => _device?.AudioEndpointVolume.MasterVolumeLevelScalar ?? 0;
    public bool Muted => _device?.AudioEndpointVolume.Mute ?? false;

    public void Change(float delta)
    {
        if (_device == null) return;
        var v = _device.AudioEndpointVolume;
        v.MasterVolumeLevelScalar = Math.Clamp(v.MasterVolumeLevelScalar + delta, 0f, 1f);
        if (v.Mute && delta > 0) v.Mute = false;
    }

    public void ToggleMute()
    {
        if (_device != null) _device.AudioEndpointVolume.Mute = !_device.AudioEndpointVolume.Mute;
    }

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id)
    {
        if (flow == DataFlow.Render && role == Role.Multimedia) Post(Bind);
    }
    public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
    public void OnDeviceAdded(string pwstrDeviceId) { }
    public void OnDeviceRemoved(string deviceId) { }
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        try { _enum.UnregisterEndpointNotificationCallback(this); } catch { }
        if (_device != null) _device.AudioEndpointVolume.OnVolumeNotification -= OnNotify;
    }
}

/// <summary>
/// Meteo via open-meteo.com (gratuit, sans cle) : conditions actuelles, 24 h et 7 jours.
/// Utilise seulement si une ville est configuree. Mise en cache 20 minutes, une seule requete a la fois.
/// </summary>
public sealed class WeatherService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(20);
    private DateTime _last = DateTime.MinValue;
    private string _city = "";
    private (double Lat, double Lon, string Name)? _place;
    private Task<bool>? _pending;
    private string _pendingCity = "";
    private int _offsetSeconds;

    public double? Temperature { get; private set; }
    public double? Feels { get; private set; }
    public double? Max { get; private set; }
    public double? Min { get; private set; }
    public int Humidity { get; private set; }
    public int Code { get; private set; }
    public bool IsDay { get; private set; } = true;
    public double? DewPoint { get; private set; }
    public double? WindKmh { get; private set; }
    public double? GustKmh { get; private set; }
    /// <summary>Direction d'ou vient le vent, en degres (0 = nord).</summary>
    public double? WindDirection { get; private set; }
    public double? PressureHpa { get; private set; }
    public double? Uv { get; private set; }
    public double? VisibilityKm { get; private set; }
    public double? PrecipitationMm { get; private set; }
    public int? CloudCover { get; private set; }
    public DateTime? Sunrise { get; private set; }
    public DateTime? Sunset { get; private set; }
    /// <summary>Heure locale du lieu lors de la derniere mise a jour.</summary>
    public DateTime? ObservedAt { get; private set; }
    /// <summary>Heure (locale du PC) de la derniere mise a jour reussie.</summary>
    public DateTime? UpdatedAt { get; private set; }
    public IReadOnlyList<HourForecast> Hourly { get; private set; } = [];
    public IReadOnlyList<DayForecast> Daily { get; private set; } = [];
    public string Place => _place?.Name ?? _city;
    /// <summary>Heure actuelle au lieu de la meteo.</summary>
    public DateTime LocalNow => DateTime.UtcNow.AddSeconds(_offsetSeconds);

    /// <summary>Nouvelles donnees disponibles (sur le fil de l'appelant).</summary>
    public event Action? Updated;

    public Task<bool> RefreshAsync(string city, bool force = false)
    {
        if (string.IsNullOrWhiteSpace(city)) return Task.FromResult(false);
        if (!force && city == _city && DateTime.UtcNow - _last < CacheFor) return Task.FromResult(Temperature != null);
        // le tableau de bord et la barre du haut demandent souvent en meme temps : une seule requete
        if (_pending is { IsCompleted: false } && _pendingCity == city) return _pending;
        _pendingCity = city;
        return _pending = FetchAsync(city);
    }

    private async Task<bool> FetchAsync(string city)
    {
        try
        {
            if ((city != _city || _place == null) && city.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                // position approximative d'apres l'adresse IP (comme Caelestia)
                var ip = await Http.GetStringAsync("https://ipwho.is/?fields=success,latitude,longitude,city");
                using var id = JsonDocument.Parse(ip);
                var root = id.RootElement;
                if (!root.TryGetProperty("success", out var ok) || !ok.GetBoolean()) return Temperature != null;
                _place = (root.GetProperty("latitude").GetDouble(), root.GetProperty("longitude").GetDouble(), root.GetProperty("city").GetString() ?? "");
                _city = city;
            }
            else if (city != _city || _place == null)
            {
                var geo = await Http.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?count=1&language=fr&name={Uri.EscapeDataString(city)}");
                using var gd = JsonDocument.Parse(geo);
                if (!gd.RootElement.TryGetProperty("results", out var res) || res.GetArrayLength() == 0) return false;
                var r = res[0];
                _place = (r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble(), r.GetProperty("name").GetString() ?? city);
                _city = city;
            }
            var (lat, lon, _) = _place.Value;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var json = await Http.GetStringAsync(
                $"https://api.open-meteo.com/v1/forecast?latitude={lat.ToString(inv)}&longitude={lon.ToString(inv)}" +
                "&current=temperature_2m,apparent_temperature,relative_humidity_2m,dew_point_2m,is_day,precipitation,weather_code,cloud_cover," +
                "pressure_msl,wind_speed_10m,wind_direction_10m,wind_gusts_10m,uv_index,visibility" +
                "&hourly=temperature_2m,weather_code,precipitation_probability,is_day" +
                "&daily=weather_code,temperature_2m_max,temperature_2m_min,sunrise,sunset,uv_index_max,precipitation_probability_max,precipitation_sum" +
                "&timezone=auto&forecast_days=7&forecast_hours=25&wind_speed_unit=kmh");
            Parse(json);
            _last = DateTime.UtcNow;
            UpdatedAt = DateTime.Now;
            Updated?.Invoke();
            return true;
        }
        catch (Exception ex) { Log.Error("Meteo", ex); return Temperature != null; }
    }

    private void Parse(string json)
    {
        using var d = JsonDocument.Parse(json);
        var root = d.RootElement;
        _offsetSeconds = root.TryGetProperty("utc_offset_seconds", out var off) ? off.GetInt32() : 0;

        static double? Num(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        static double NumAt(JsonElement arr, int i, double def = 0) =>
            i < arr.GetArrayLength() && arr[i].ValueKind == JsonValueKind.Number ? arr[i].GetDouble() : def;
        static DateTime? Time(JsonElement e) =>
            e.ValueKind == JsonValueKind.String && DateTime.TryParse(e.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var t) ? t : null;
        static JsonElement Arr(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v : default;
        static int Len(JsonElement a) => a.ValueKind == JsonValueKind.Array ? a.GetArrayLength() : 0;

        var cur = root.GetProperty("current");
        Temperature = Num(cur, "temperature_2m");
        Feels = Num(cur, "apparent_temperature");
        Humidity = (int)Math.Round(Num(cur, "relative_humidity_2m") ?? 0);
        Code = (int)(Num(cur, "weather_code") ?? 0);
        IsDay = (Num(cur, "is_day") ?? 1) >= 1;
        DewPoint = Num(cur, "dew_point_2m");
        WindKmh = Num(cur, "wind_speed_10m");
        GustKmh = Num(cur, "wind_gusts_10m");
        WindDirection = Num(cur, "wind_direction_10m");
        PressureHpa = Num(cur, "pressure_msl");
        Uv = Num(cur, "uv_index");
        VisibilityKm = Num(cur, "visibility") is double vis ? vis / 1000 : null;
        PrecipitationMm = Num(cur, "precipitation");
        CloudCover = Num(cur, "cloud_cover") is double cc ? (int)Math.Round(cc) : null;
        ObservedAt = cur.TryGetProperty("time", out var ct) ? Time(ct) : null;

        var hours = new List<HourForecast>();
        if (root.TryGetProperty("hourly", out var h))
        {
            var t = Arr(h, "time"); var temp = Arr(h, "temperature_2m"); var code = Arr(h, "weather_code");
            var rain = Arr(h, "precipitation_probability"); var day = Arr(h, "is_day");
            for (int i = 0; i < Len(t); i++)
            {
                if (Time(t[i]) is not { } at) continue;
                hours.Add(new HourForecast(at, (int)NumAt(code, i), NumAt(day, i, 1) >= 1, NumAt(temp, i), (int)Math.Round(NumAt(rain, i))));
            }
        }
        Hourly = hours;

        var days = new List<DayForecast>();
        if (root.TryGetProperty("daily", out var dl))
        {
            var t = Arr(dl, "time"); var code = Arr(dl, "weather_code"); var max = Arr(dl, "temperature_2m_max"); var min = Arr(dl, "temperature_2m_min");
            var rise = Arr(dl, "sunrise"); var set = Arr(dl, "sunset"); var uv = Arr(dl, "uv_index_max");
            var rain = Arr(dl, "precipitation_probability_max"); var mm = Arr(dl, "precipitation_sum");
            for (int i = 0; i < Len(t); i++)
            {
                if (Time(t[i]) is not { } at) continue;
                days.Add(new DayForecast(at.Date, (int)NumAt(code, i), NumAt(min, i), NumAt(max, i), (int)Math.Round(NumAt(rain, i)), NumAt(mm, i),
                    i < Len(rise) ? Time(rise[i]) : null, i < Len(set) ? Time(set[i]) : null, NumAt(uv, i)));
            }
        }
        Daily = days;
        if (days.Count > 0)
        {
            Max = days[0].Max; Min = days[0].Min;
            Sunrise = days[0].Sunrise; Sunset = days[0].Sunset;
        }
    }

    /// <summary>Glyphe et description courte d'un code WMO.</summary>
    public static (string Icon, string Text) Describe(int code) => Describe(code, true);

    public static (string Icon, string Text) Describe(int code, bool isDay) => (WeatherText.Icon(code, isDay), WeatherText.Text(code));
}

/// <summary>Lancement des applications et actions systeme.</summary>
public static class Launch
{
    /// <summary>Nom d'appli du menu Demarrer -> AppUserModelId (branche par le shell sur son index d'applis).</summary>
    public static Func<string, string?>? ResolveApp;

    public static void Run(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return;
        // « app:Discord » : lance l'appli comme le menu Demarrer (marche quel que soit l'endroit ou elle est installee)
        if (commandLine.StartsWith("app:", StringComparison.OrdinalIgnoreCase))
        {
            var name = commandLine[4..].Trim();
            if (ResolveApp?.Invoke(name) is { } id) { AppId(id); return; }
            Log.Error($"Lancement impossible : appli « {name} » introuvable dans le menu Démarrer");
            return;
        }
        try
        {
            var (file, args) = Split(Environment.ExpandEnvironmentVariables(commandLine.Trim()));
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) });
        }
        catch (Exception ex) { Log.Error($"Lancement impossible : {commandLine}", ex); }
    }

    private static (string File, string Args) Split(string cmd)
    {
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0) return (cmd[1..end], cmd[(end + 1)..].Trim());
        }
        if (File.Exists(cmd) || cmd.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || cmd.Contains("://")) return (cmd, "");
        int sp = cmd.IndexOf(' ');
        return sp < 0 ? (cmd, "") : (cmd[..sp], cmd[(sp + 1)..]);
    }

    public static void AppId(string appId)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{appId}") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error($"Lancement impossible : {appId}", ex); }
    }

    public static void Named(string which, AppsConfig apps)
    {
        switch (which)
        {
            case "terminal": Run(apps.Terminal); break;
            case "explorer": Run(apps.Explorer); break;
            case "browser": Run(string.IsNullOrWhiteSpace(apps.Browser) ? DefaultBrowser() ?? "https://www.google.com" : apps.Browser); break;
            case "editor":
                if (!string.IsNullOrWhiteSpace(apps.Editor)) Run(apps.Editor);
                else
                {
                    var code = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Microsoft VS Code\Code.exe");
                    Run(File.Exists(code) ? $"\"{code}\"" : "notepad.exe");
                }
                break;
        }
    }

    /// <summary>Chemin du navigateur par defaut, lu dans le registre.</summary>
    public static string? DefaultBrowser()
    {
        try
        {
            // Windows 11 recent : UserChoiceLatest ; avant : UserChoice
            const string Assoc = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\";
            var progId = Registry.CurrentUser.OpenSubKey(Assoc + @"UserChoiceLatest\ProgId")?.GetValue("ProgId") as string
                         ?? Registry.CurrentUser.OpenSubKey(Assoc + "UserChoiceLatest")?.GetValue("ProgId") as string
                         ?? Registry.CurrentUser.OpenSubKey(Assoc + "UserChoice")?.GetValue("ProgId") as string;
            if (progId == null) return null;
            var cmd = Registry.ClassesRoot.OpenSubKey($@"{progId}\shell\open\command")?.GetValue(null) as string;
            if (cmd == null) return null;
            if (cmd.StartsWith('"')) return "\"" + cmd[1..cmd.IndexOf('"', 1)] + "\"";
            int i = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return i > 0 ? "\"" + cmd[..(i + 4)] + "\"" : null;
        }
        catch { return null; }
    }

    public static void Power(string what)
    {
        switch (what)
        {
            case "lock": Native.LockWorkStation(); break;
            case "sleep": Native.SetSuspendState(false, false, false); break;
            case "logout": Native.ExitWindowsEx(0, 0); break;
            case "reboot": Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false }); break;
            case "shutdown": Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false }); break;
        }
    }

    public static void MediaKey(string what)
    {
        ushort vk = what switch { "next" => 0xB0, "prev" => 0xB1, "stop" => 0xB2, _ => 0xB3 };
        Native.TapKey(vk);
    }
}
