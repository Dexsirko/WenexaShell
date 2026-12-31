using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Spectre audio de ce qui joue sur le PC (capture de boucle WASAPI, rien n'est enregistre ni envoye).
/// Ne tourne que tant qu'un visualiseur est affiche.
/// </summary>
public static class AudioSpectrum
{
    public const int Bands = 24;
    private const int FftSize = 2048, FftLog = 11;
    private static WasapiLoopbackCapture? _capture;
    private static int _users;
    private static readonly float[] _ring = new float[FftSize];
    private static int _pos;
    private static readonly Complex[] _fft = new Complex[FftSize];
    private static readonly float[] _levels = new float[Bands];
    private static readonly object Gate = new();
    private static int _sampleRate = 48000;

    /// <summary>Niveaux lisses entre 0 et 1, du grave a l'aigu.</summary>
    public static float[] Levels { get { lock (Gate) return (float[])_levels.Clone(); } }

    public static void Acquire()
    {
        if (Interlocked.Increment(ref _users) != 1) return;
        try
        {
            _capture = new WasapiLoopbackCapture();
            _sampleRate = _capture.WaveFormat.SampleRate;
            int channels = _capture.WaveFormat.Channels;
            bool isFloat = _capture.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat;
            _capture.DataAvailable += (_, e) => OnData(e.Buffer, e.BytesRecorded, channels, isFloat);
            _capture.StartRecording();
        }
        catch (Exception ex) { Log.Error("Visualiseur audio", ex); _capture = null; }
    }

    public static void Release()
    {
        if (Interlocked.Decrement(ref _users) != 0) return;
        try { _capture?.StopRecording(); _capture?.Dispose(); } catch { }
        _capture = null;
        lock (Gate) Array.Clear(_levels);
    }

    private static void OnData(byte[] buf, int bytes, int channels, bool isFloat)
    {
        if (!isFloat || bytes == 0) return;
        int frames = bytes / 4 / channels;
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++) sum += BitConverter.ToSingle(buf, (f * channels + c) * 4);
            _ring[_pos] = sum / channels;
            _pos = (_pos + 1) % FftSize;
        }
        Analyse();
    }

    private static void Analyse()
    {
        for (int i = 0; i < FftSize; i++)
        {
            float s = _ring[(_pos + i) % FftSize];
            _fft[i].X = (float)(s * FastFourierTransform.HannWindow(i, FftSize));
            _fft[i].Y = 0;
        }
        FastFourierTransform.FFT(true, FftLog, _fft);
        // bandes logarithmiques de 40 Hz a 16 kHz
        double minF = 40, maxF = 16000;
        lock (Gate)
        {
            for (int b = 0; b < Bands; b++)
            {
                double f0 = minF * Math.Pow(maxF / minF, b / (double)Bands), f1 = minF * Math.Pow(maxF / minF, (b + 1) / (double)Bands);
                int i0 = Math.Max(1, (int)(f0 * FftSize / _sampleRate)), i1 = Math.Max(i0 + 1, (int)(f1 * FftSize / _sampleRate));
                double mag = 0;
                for (int i = i0; i < i1 && i < FftSize / 2; i++) mag = Math.Max(mag, Math.Sqrt(_fft[i].X * _fft[i].X + _fft[i].Y * _fft[i].Y));
                double db = 20 * Math.Log10(mag + 1e-9);
                float v = (float)Math.Clamp((db + 62) / 52, 0, 1);
                // montee rapide, descente douce (comme cava)
                _levels[b] = v > _levels[b] ? v * 0.7f + _levels[b] * 0.3f : _levels[b] * 0.86f + v * 0.14f;
            }
        }
    }
}

/// <summary>Sorties audio (haut-parleurs, casque...) et choix de la sortie par defaut.</summary>
public static class AudioDevices
{
    public sealed record Device(string Id, string Name, bool IsDefault);

    public static List<Device> Outputs()
    {
        var list = new List<Device>();
        try
        {
            using var en = new MMDeviceEnumerator();
            string def = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID;
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                list.Add(new Device(d.ID, d.FriendlyName, d.ID == def));
        }
        catch (Exception ex) { Log.Error("Sorties audio", ex); }
        return list;
    }

    public static bool SetDefault(string id)
    {
        try
        {
            var cfg = (IPolicyConfig)new PolicyConfigClient();
            for (int role = 0; role < 3; role++) cfg.SetDefaultEndpoint(id, role);
            return true;
        }
        catch (Exception ex) { Log.Error("Changement de sortie audio", ex); return false; }
    }

    // Interface COM non documentee mais stable (utilisee par le panneau Son de Windows).
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue();
        [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility();
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient { }
}

/// <summary>Garde le PC et l'ecran allumes (comme la tasse de Caelestia). S'arrete quand le shell se ferme.</summary>
public static class KeepAwake
{
    public static bool On { get; private set; }
    public static event Action? Changed;

    public static void Toggle() => Set(!On);

    public static void Set(bool on)
    {
        On = on;
        Native.SetThreadExecutionState(on ? Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED | Native.ES_DISPLAY_REQUIRED : Native.ES_CONTINUOUS);
        Changed?.Invoke();
    }
}

/// <summary>Micro par defaut : volume et sourdine.</summary>
public static class Microphone
{
    private static T With<T>(Func<AudioEndpointVolume, T> f, T fallback)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            if (!en.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)) return fallback;
            using var d = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            return f(d.AudioEndpointVolume);
        }
        catch { return fallback; }
    }

    public static bool Present => With(_ => true, false);
    public static float Volume { get => With(v => v.MasterVolumeLevelScalar, 0f); set => With(v => { v.MasterVolumeLevelScalar = Math.Clamp(value, 0, 1); return 0; }, 0); }
    public static bool Muted { get => With(v => v.Mute, false); set => With(v => { v.Mute = value; return 0; }, 0); }
}
