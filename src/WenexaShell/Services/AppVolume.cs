using System.Diagnostics;
using System.IO;
using NAudio.CoreAudioApi;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Volume propre a une appli (melangeur de volume de Windows), comme le curseur de volume
/// du lecteur de Caelestia : on retrouve les sessions audio de l'appli qui joue la musique
/// (identifiant SMTC : « Spotify.exe », « Chrome », « SpotifyAB.SpotifyMusic_… »).
/// </summary>
public static class AppVolume
{
    private static readonly object Gate = new();

    /// <summary>Nom de processus probable (sans .exe, minuscules) a partir de l'identifiant de la source.</summary>
    private static string Key(string source)
    {
        var s = source.Trim();
        int bang = s.IndexOf('!'); if (bang > 0) s = s[..bang];
        s = Path.GetFileNameWithoutExtension(s.Replace('/', '\\').Split('\\').Last());
        // applis du Store : « SpotifyAB.SpotifyMusic_zpdnekdrzrea0 » -> « spotify »
        int us = s.IndexOf('_'); if (us > 0 && s.Contains('.')) s = s[..us];
        if (s.Contains('.')) s = s.Split('.').Last().Replace("Music", "", StringComparison.OrdinalIgnoreCase);
        return s.ToLowerInvariant();
    }

    private static bool Matches(uint pid, string key)
    {
        if (pid == 0 || key.Length == 0) return false;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            var n = p.ProcessName.ToLowerInvariant();
            return n == key || n.StartsWith(key) || key.StartsWith(n) && n.Length >= 4;
        }
        catch { return false; }
    }

    private static List<SimpleAudioVolume> Sessions(string source)
    {
        var list = new List<SimpleAudioVolume>();
        var key = Key(source);
        if (key.Length == 0) return list;
        using var en = new MMDeviceEnumerator();
        using var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var mgr = dev.AudioSessionManager;
        mgr.RefreshSessions();
        var ss = mgr.Sessions;
        for (int i = 0; i < ss.Count; i++)
        {
            var s = ss[i];
            if (s.IsSystemSoundsSession) continue;
            if (Matches(s.GetProcessID, key)) list.Add(s.SimpleAudioVolume);
        }
        return list;
    }

    /// <summary>Volume (0..1) de l'appli, ou null si elle n'a pas de session audio.</summary>
    public static float? Get(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        lock (Gate)
        {
            try
            {
                var s = Sessions(source);
                return s.Count == 0 ? null : s.Max(v => v.Volume);
            }
            catch (Exception ex) { Log.Error("Volume de l'appli", ex); return null; }
        }
    }

    public static bool Muted(string source)
    {
        lock (Gate)
        {
            try { return Sessions(source) is { Count: > 0 } s && s.All(v => v.Mute); }
            catch { return false; }
        }
    }

    public static bool Set(string source, float volume)
    {
        lock (Gate)
        {
            try
            {
                var s = Sessions(source);
                foreach (var v in s) { v.Volume = Math.Clamp(volume, 0f, 1f); if (volume > 0.001f) v.Mute = false; }
                return s.Count > 0;
            }
            catch (Exception ex) { Log.Error("Volume de l'appli", ex); return false; }
        }
    }

    public static void ToggleMute(string source)
    {
        lock (Gate)
        {
            try
            {
                var s = Sessions(source);
                bool mute = !s.All(v => v.Mute);
                foreach (var v in s) v.Mute = mute;
            }
            catch (Exception ex) { Log.Error("Volume de l'appli", ex); }
        }
    }
}
