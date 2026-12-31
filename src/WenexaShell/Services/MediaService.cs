using System.IO;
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

    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public string Album { get; private set; } = "";
    public string Source { get; private set; } = "";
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
        try
        {
            if (_session == null)
            {
                Title = Artist = Source = ""; Playing = false; Cover = null;
                Changed?.Invoke();
                return;
            }
            var props = await _session.TryGetMediaPropertiesAsync();
            var info = _session.GetPlaybackInfo();
            Playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            Source = _session.SourceAppUserModelId ?? "";
            bool newTrack = props?.Title != Title || props?.Artist != Artist;
            Title = props?.Title ?? "";
            Album = props?.AlbumTitle ?? "";
            Artist = props?.Artist ?? "";
            if (newTrack)
            {
                Cover = null;
                if (props?.Thumbnail != null)
                {
                    using var ras = await props.Thumbnail.OpenReadAsync();
                    using var s = ras.AsStreamForRead();
                    var ms = new MemoryStream();
                    await s.CopyToAsync(ms);
                    ms.Position = 0;
                    var img = new BitmapImage();
                    img.BeginInit();
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.DecodePixelWidth = 256;
                    img.StreamSource = ms;
                    img.EndInit();
                    img.Freeze();
                    Cover = img;
                }
            }
            Changed?.Invoke();
        }
        catch (Exception ex) { Log.Error("Lecture des medias", ex); }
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
