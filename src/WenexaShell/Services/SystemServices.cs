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

/// <summary>Meteo via open-meteo.com (gratuit, sans cle). Utilise seulement si une ville est configuree.</summary>
public sealed class WeatherService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private DateTime _last = DateTime.MinValue;
    private string _city = "";
    private (double Lat, double Lon, string Name)? _place;

    public double? Temperature { get; private set; }
    public double? Feels { get; private set; }
    public double? Max { get; private set; }
    public double? Min { get; private set; }
    public int Humidity { get; private set; }
    public int Code { get; private set; }
    public string Place => _place?.Name ?? _city;

    public async Task<bool> RefreshAsync(string city, bool force = false)
    {
        if (string.IsNullOrWhiteSpace(city)) return false;
        if (!force && city == _city && DateTime.UtcNow - _last < TimeSpan.FromMinutes(30)) return Temperature != null;
        try
        {
            if ((city != _city || _place == null) && city.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                // position approximative d'apres l'adresse IP (comme Caelestia)
                var ip = await Http.GetStringAsync("https://ipwho.is/?fields=success,latitude,longitude,city");
                using var id = JsonDocument.Parse(ip);
                var root = id.RootElement;
                if (!root.TryGetProperty("success", out var ok) || !ok.GetBoolean()) return false;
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
                "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=1");
            using var d = JsonDocument.Parse(json);
            var cur = d.RootElement.GetProperty("current");
            Temperature = cur.GetProperty("temperature_2m").GetDouble();
            Feels = cur.GetProperty("apparent_temperature").GetDouble();
            Humidity = (int)cur.GetProperty("relative_humidity_2m").GetDouble();
            Code = cur.GetProperty("weather_code").GetInt32();
            var daily = d.RootElement.GetProperty("daily");
            Max = daily.GetProperty("temperature_2m_max")[0].GetDouble();
            Min = daily.GetProperty("temperature_2m_min")[0].GetDouble();
            _last = DateTime.UtcNow;
            return true;
        }
        catch (Exception ex) { Log.Error("Meteo", ex); return Temperature != null; }
    }

    public static (string Icon, string Text) Describe(int code) => code switch
    {
        0 => (Icons.Sunny, "Ciel dégagé"),
        1 or 2 => (Icons.PartlyCloudy, "Peu nuageux"),
        3 => (Icons.Cloud, "Couvert"),
        45 or 48 => (Icons.Fog, "Brouillard"),
        >= 51 and <= 67 => (Icons.Rain, "Pluie"),
        >= 71 and <= 77 => (Icons.Snow, "Neige"),
        >= 80 and <= 82 => (Icons.Rain, "Averses"),
        85 or 86 => (Icons.Snow, "Averses de neige"),
        >= 95 => (Icons.Storm, "Orage"),
        _ => (Icons.Cloud, "Météo"),
    };
}

/// <summary>Lancement des applications et actions systeme.</summary>
public static class Launch
{
    public static void Run(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return;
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
            case "browser": Run(string.IsNullOrWhiteSpace(apps.Browser) ? DefaultBrowser() ?? "msedge.exe" : apps.Browser); break;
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
            var progId = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice")?.GetValue("ProgId") as string;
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
