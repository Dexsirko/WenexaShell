using System.Diagnostics;
using System.IO;
using NAudio.CoreAudioApi;
using WenexaShell.Core;

namespace WenexaShell.Services;

/// <summary>
/// Volume propre a une appli (melangeur de volume de Windows), comme le curseur de volume
/// du lecteur de Caelestia : on retrouve les sessions audio de l'appli qui joue la musique
/// (identifiant SMTC : « Spotify.exe », « Chrome », « SpotifyAB.SpotifyMusic_… »).
/// Une appli n'a de session audio qu'apres avoir joue du son depuis son lancement.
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

    /// <summary>
    /// Travaille sur les sessions audio de l'appli, sur toutes les sorties actives (elle peut jouer
    /// sur un casque qui n'est pas la sortie par defaut). Les objets COM restent vivants pendant l'appel.
    /// </summary>
    private static T With<T>(string source, Func<List<SimpleAudioVolume>, T> work)
    {
        lock (Gate)
        {
            var key = Key(source);
            var list = new List<SimpleAudioVolume>();
            using var en = new MMDeviceEnumerator();
            var devices = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
            try
            {
                if (key.Length > 0)
                    foreach (var dev in devices)
                    {
                        var mgr = dev.AudioSessionManager;
                        mgr.RefreshSessions();
                        var ss = mgr.Sessions;
                        for (int i = 0; i < ss.Count; i++)
                        {
                            var s = ss[i];
                            if (!s.IsSystemSoundsSession && Matches(s.GetProcessID, key)) list.Add(s.SimpleAudioVolume);
                        }
                    }
                return work(list);
            }
            finally { foreach (var d in devices) d.Dispose(); }
        }
    }

    /// <summary>Volume (0..1) et sourdine de l'appli, ou null si elle n'a pas (encore) de session audio.</summary>
    public static (float Volume, bool Muted)? Get(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        try { return With<(float, bool)?>(source, s => s.Count == 0 ? null : (s.Max(v => v.Volume), s.All(v => v.Mute))); }
        catch (Exception ex) { Log.Error("Volume de l'appli", ex); return null; }
    }

    /// <summary>Regle le volume de l'appli. Faux si elle n'a pas de session audio.</summary>
    public static bool Set(string source, float volume)
    {
        if (string.IsNullOrWhiteSpace(source)) return false;
        try
        {
            return With(source, s =>
            {
                foreach (var v in s) { v.Volume = Math.Clamp(volume, 0f, 1f); if (volume > 0.001f) v.Mute = false; }
                return s.Count > 0;
            });
        }
        catch (Exception ex) { Log.Error("Volume de l'appli", ex); return false; }
    }

    /// <summary>Coupe / remet le son de l'appli. Faux si elle n'a pas de session audio.</summary>
    public static bool ToggleMute(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return false;
        try
        {
            return With(source, s =>
            {
                bool mute = !s.All(v => v.Mute);
                foreach (var v in s) v.Mute = mute;
                return s.Count > 0;
            });
        }
        catch (Exception ex) { Log.Error("Volume de l'appli", ex); return false; }
    }
}
