using System.Windows;
using System.Windows.Threading;
using WenexaShell.Core;

namespace WenexaShell;

public partial class App : Application
{
    public static ShellConfig Config { get; set; } = new();
    private static ShellHost? _host;
    private static Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;

        // WenexaShell.exe --recover : rend toutes les fenetres meme si le shell a plante
        if (args.Contains("--recover", StringComparer.OrdinalIgnoreCase))
        {
            if (!ShellHost.SendToRunning("shell.quit"))
            {
                int n = SafetyState.RecoverFromFile();
                Services.Taskbar.Restore();
                Log.Info($"Recuperation : {n} fenetre(s) rendue(s)");
            }
            Shutdown();
            return;
        }

        // WenexaShell.exe --restore-integrations : remet Windows, Spotify et Discord d'origine (desinstallation)
        if (args.Contains("--restore-integrations", StringComparer.OrdinalIgnoreCase))
        {
            try { Services.NotificationFeed.SetWindowsBanners(true); } catch { }
            try { Services.AppSkins.RestoreSpotify(); } catch { }
            try { Services.AppSkins.RestoreDiscord(); } catch { }
            try { if (Services.FileManagerDefault.IsSet()) Services.FileManagerDefault.Set(false); } catch { }
            Shutdown();
            return;
        }

        // WenexaShell.exe msg <commande> : envoie une commande au shell qui tourne
        if (args.Length >= 2 && args[0].Equals("msg", StringComparison.OrdinalIgnoreCase))
        {
            string cmd = string.Join(' ', args.Skip(1));
            if (ShellHost.SendToRunning(cmd)) { Shutdown(); return; }
            // shell arrete : Fichiers peut s'ouvrir seul (dossiers ouverts par defaut avec Fichiers Wenexa)
            if (Ui.Files.FilesWindow.TryStandalone(cmd)) return;
            Environment.ExitCode = 1;
            Shutdown();
            return;
        }

        _mutex = new Mutex(true, @"Local\WenexaShell", out bool first);
        if (!first && args.Contains("--restart", StringComparer.OrdinalIgnoreCase))
            first = _mutex.WaitOne(TimeSpan.FromSeconds(8));
        if (!first)
        {
            ShellHost.SendToRunning("shell.hello");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUiError;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
        {
            Log.Error("Erreur fatale", ev.ExceptionObject as Exception);
            _host?.Dispose();
        };
        TaskScheduler.UnobservedTaskException += (_, ev) => { Log.Error("Tache", ev.Exception); ev.SetObserved(); };

        // Si la derniere session a plante, on rend d'abord les fenetres cachees.
        if (SafetyState.LoadFile() is { } leftover && (leftover.Hidden.Count > 0 || leftover.TaskbarHidden || leftover.TaskbarStateBefore != null))
        {
            int n = SafetyState.RecoverFromFile();
            Log.Info($"Session precedente mal terminee : {n} fenetre(s) rendue(s)");
        }

        Config = ShellConfig.Load();
        Theme.Apply(Config);
        _host = new ShellHost();
        _host.Start();
    }

    private void OnUiError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Erreur dans l'interface", e.Exception);
        e.Handled = true; // le shell continue de tourner
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _host?.Dispose();
        base.OnSessionEnding(e);
    }
}
