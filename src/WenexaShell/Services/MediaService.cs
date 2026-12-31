using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>Lecture en cours (Spotify, navigateur, etc.) via les controles multimedias de Windows.</summary>
public sealed class MediaService
{
    private GlobalSystemMediaTransportControlsSessionManager? _mgr;
    private GlobalSystemMediaTransportControlsSession? _session;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private int _readVersion;       // une lecture plus recente annule les precedentes
    private string _coverKey = "";  // morceau auquel appartient la pochette affichee
    private ulong _coverHash;       // empreinte de la miniature affichee (Spotify envoie parfois d'abord l'ancienne)
    private ulong _prevHash;        // pochette du morceau precedent
    private int _coverRetries;
    private CancellationTokenSource? _retry;

    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public string Album { get; private set; } = "";
    public string Source { get; private set; } = "";
    /// <summary>Nom lisible de l'appli qui joue (Spotify, Chrome...).</summary>
    public string SourceName { get; private set; } = "";
    /// <summary>Icone de l'appli qui joue (pack d'icones actif sinon icone Windows), ou null.</summary>
    public ImageSource? SourceIcon { get; private set; }
    public bool Playing { get; private set; }
    public BitmapImage? Cover { get; private set; }
    public TimeSpan Position => _session?.GetTimelineProperties() is { } t ? t.Position + (Playing ? DateTimeOffset.Now - t.LastUpdatedTime : TimeSpan.Zero) : TimeSpan.Zero;
    public TimeSpan Length => _session?.GetTimelineProperties() is { } t ? t.EndTime - t.StartTime : TimeSpan.Zero;
    public bool HasMedia => _session != null && Title.Length > 0;

    public event Action? Changed;

    public async Task StartAsync()
    {
        try
        {
            _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _mgr.CurrentSessionChanged += (_, _) => Post(() => _ = BindAsync());
            await BindAsync();
        }
        catch (Exception ex) { Log.Error("Medias indisponibles", ex); }
    }

    private void Post(Action a)
    {
        if (_ui != null) _ui.Post(_ => a(), null); else a();
    }

    private async Task BindAsync()
    {
        if (_session != null)
        {
            _session.MediaPropertiesChanged -= OnProps;
            _session.PlaybackInfoChanged -= OnPlayback;
        }
        _session = _mgr?.GetCurrentSession();
        if (_session != null)
        {
            _session.MediaPropertiesChanged += OnProps;
            _session.PlaybackInfoChanged += OnPlayback;
        }
        await ReadAsync();
    }

    private void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => Post(() => _ = ReadAsync());
    private void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => Post(() => _ = ReadAsync());

    private async Task ReadAsync()
    {
        int version = ++_readVersion;
        try
        {
            var session = _session;
            if (session == null)
            {
                Title = Artist = Album = Source = SourceName = ""; Playing = false; Cover = null; SourceIcon = null;
                _coverKey = ""; _coverHash = 0;
                Changed?.Invoke();
                return;
            }
            var props = await session.TryGetMediaPropertiesAsync();
            if (version != _readVersion || session != _session) return; // une lecture plus recente est en cours
            var info = session.GetPlaybackInfo();
            Playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var source = session.SourceAppUserModelId ?? "";
            if (source != Source) { Source = source; (SourceName, SourceIcon) = DescribeSource(source); }
            Title = props?.Title ?? "";
            Album = props?.AlbumTitle ?? "";
            Artist = props?.Artist ?? "";

            string key = Source + "\n" + Title + "\n" + Artist;
            bool newTrack = key != _coverKey;
            if (newTrack) { _coverKey = key; _coverRetries = 0; _prevHash = _coverHash; Cover = null; _coverHash = 0; }

            // la miniature arrive souvent apres le premier evenement (ou c'est encore celle du morceau precedent) :
            // on la relit a chaque evenement et on ne garde que si elle a change
            var bytes = await ReadThumbnailAsync(props?.Thumbnail);
            if (version != _readVersion) { Changed?.Invoke(); return; }
            if (bytes != null)
            {
                ulong hash = Hash(bytes);
                if (hash != _coverHash && Decode(bytes) is { } img) { Cover = img; _coverHash = hash; }
            }
            Changed?.Invoke();

            // pas encore de pochette (ou peut-etre l'ancienne) : on reessaie un peu plus tard
            if (Title.Length > 0 && (Cover == null || _coverHash == _prevHash) && _coverRetries < 4) ScheduleRetry();
        }
        catch (Exception ex) { Log.Error("Lecture des medias", ex); }
    }

    private void ScheduleRetry()
    {
        _retry?.Cancel();
        var cts = _retry = new CancellationTokenSource();
        int delay = 400 * (1 << _coverRetries++); // 0,4 s, 0,8 s, 1,6 s, 3,2 s
        _ = Task.Delay(delay, cts.Token).ContinueWith(t => { if (!t.IsCanceled) Post(() => _ = ReadAsync()); }, TaskScheduler.Default);
    }

    private static async Task<byte[]?> ReadThumbnailAsync(Windows.Storage.Streams.IRandomAccessStreamReference? thumb)
    {
        if (thumb == null) return null;
        try
        {
            using var ras = await thumb.OpenReadAsync();
            if (ras.Size == 0) return null;
            using var s = ras.AsStreamForRead();
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            return ms.Length > 0 ? ms.ToArray() : null;
        }
        catch { return null; }
    }

    private static BitmapImage? Decode(byte[] bytes)
    {
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            img.DecodePixelWidth = 320;
            img.StreamSource = new MemoryStream(bytes);
            img.EndInit();
            img.Freeze();
            return img.PixelWidth > 1 ? img : null;
        }
        catch { return null; }
    }

    private static ulong Hash(byte[] b)
    {
        ulong h = 14695981039346656037;
        foreach (var x in b) { h ^= x; h *= 1099511628211; }
        return h ^ (ulong)b.Length;
    }

    /// <summary>Nom et icone de l'appli source : AppUserModelId (appli du Store) ou nom d'exe (Spotify.exe, chrome.exe...).</summary>
    private static (string Name, ImageSource? Icon) DescribeSource(string aumid)
    {
        if (aumid.Length == 0) return ("", null);
        try
        {
            string lower = aumid.ToLowerInvariant();
            string name = lower switch
            {
                _ when lower.Contains("spotify") => "Spotify",
                _ when lower.Contains("chrome") => "Chrome",
                _ when lower.Contains("msedge") || lower.Contains("microsoftedge") => "Edge",
                _ when lower.Contains("firefox") => "Firefox",
                _ when lower.Contains("opera") => "Opera",
                _ when lower.Contains("brave") => "Brave",
                _ when lower.Contains("zunemusic") || lower.Contains("media.player") => "Lecteur multimédia",
                _ when lower.Contains("vlc") => "VLC",
                _ when lower.Contains("deezer") => "Deezer",
                _ when lower.Contains("applemusic") || lower.Contains("itunes") => "Apple Music",
                _ when lower.Contains("tidal") => "Tidal",
                _ when lower.Contains("discord") => "Discord",
                _ => "",
            };

            string? exePath = null, procName = null;
            if (!aumid.Contains('!'))
            {
                procName = Path.GetFileNameWithoutExtension(aumid);
                foreach (var p in Process.GetProcessesByName(procName))
                {
                    try { exePath ??= p.MainModule?.FileName; } catch { }
                    p.Dispose();
                    if (exePath != null) break;
                }
                if (name.Length == 0 && exePath != null)
                {
                    try { var d = FileVersionInfo.GetVersionInfo(exePath).FileDescription; if (!string.IsNullOrWhiteSpace(d)) name = d.Trim(); } catch { }
                }
            }
            if (name.Length == 0)
            {
                var raw = aumid.Split('!')[^1];
                raw = Path.GetFileNameWithoutExtension(raw.Split('_')[0]);
                name = raw.Length > 0 ? char.ToUpperInvariant(raw[0]) + raw[1..] : aumid;
            }

            ImageSource? icon = IconPacks.Find(name, procName, aumid.Contains('!') ? aumid : null, exePath);
            icon ??= aumid.Contains('!') ? ShellIcons.ForApp(aumid, 64) : exePath != null ? ShellIcons.ForFile(exePath, 64) : null;
            return (name, icon);
        }
        catch { return (aumid, null); }
    }

    /// <summary>Aller a une position du morceau (si le lecteur le permet).</summary>
    public async void Seek(TimeSpan pos)
    {
        try { if (_session != null) await _session.TryChangePlaybackPositionAsync(pos.Ticks); } catch { }
    }

    public async void PlayPause() { if (_session != null) await _session.TryTogglePlayPauseAsync(); else Launch.MediaKey("playpause"); }
    public async void Next() { if (_session != null) await _session.TrySkipNextAsync(); else Launch.MediaKey("next"); }
    public async void Previous() { if (_session != null) await _session.TrySkipPreviousAsync(); else Launch.MediaKey("prev"); }
}
