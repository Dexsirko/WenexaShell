using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WenexaShell.Core;
using WenexaShell.Services;

namespace WenexaShell.Ui;

/// <summary>Petit menu qui s'ouvre a cote de la barre et se ferme en cliquant ailleurs.</summary>
public abstract class PopupWindow : ShellWindow
{
    protected readonly Border Body = new() { Padding = new Thickness(16), CornerRadius = new CornerRadius(20) };
    public bool IsOpen { get; private set; }

    protected PopupWindow()
    {
        NoActivate = false;
        Body.SetResourceReference(Border.BackgroundProperty, "Surface");
        Content = Body;
        SizeToContent = SizeToContent.WidthAndHeight;
        Deactivated += (_, _) => Close2();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close2(); };
    }

    /// <summary>Ouvre le menu pres du point donne (pixels d'ecran), du cote interieur de la barre.</summary>
    public void OpenNear(Native.RECT bar, Point anchor, string barPosition, double scale)
    {
        Fill();
        SizeToContent = SizeToContent.WidthAndHeight;
        Show();
        UpdateLayout();
        int w = (int)(ActualWidth * scale), h = (int)(ActualHeight * scale), gap = (int)(10 * scale);
        int x, y;
        switch (barPosition)
        {
            case "right": x = bar.Left - w - gap; y = (int)anchor.Y - h / 2; break;
            case "top": x = (int)anchor.X - w / 2; y = bar.Bottom + gap; break;
            case "bottom": x = (int)anchor.X - w / 2; y = bar.Top - h - gap; break;
            default: x = bar.Right + gap; y = (int)anchor.Y - h / 2; break;
        }
        var mon = Native.Monitors().FirstOrDefault(m => m.Bounds.Contains((int)anchor.X, (int)anchor.Y)).Bounds;
        if (mon.Width > 0)
        {
            x = Math.Clamp(x, mon.Left + gap, mon.Right - w - gap);
            y = Math.Clamp(y, mon.Top + gap, mon.Bottom - h - gap);
        }
        PlacePx(new Native.RECT(x, y, x + w, y + h));
        IsOpen = true;
        Native.ForceForeground(Handle);
        Activate();
        Body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Kit.Ms(140)));
    }

    public void Close2()
    {
        if (!IsOpen) return;
        IsOpen = false;
        Hide();
    }

    protected abstract void Fill();
}

/// <summary>Son : volume, sourdine et choix de la sortie (haut-parleurs, casque...).</summary>
public sealed class AudioPopup : PopupWindow
{
    private readonly ShellHost _host;

    public AudioPopup(ShellHost host) { _host = host; Title = "WenexaShell son"; }

    protected override void Fill()
    {
        var audio = _host.Audio;
        var stack = new StackPanel { Width = 300 };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var mute = Kit.Ghost(Kit.Icon(audio?.Muted == true ? Icons.VolumeOff : Icons.VolumeUp, 20, "Primary"), () => { audio?.ToggleMute(); Fill(); }, "Couper / remettre le son", 6);
        DockPanel.SetDock(mute, Dock.Right);
        head.Children.Add(mute);
        head.Children.Add(Kit.Text("Son", 17, "OnSurface", FontWeights.Medium));
        stack.Children.Add(head);

        var track = new Track { Value = audio?.Volume ?? 0, Margin = new Thickness(0, 0, 0, 14) };
        track.ValueChanged += v => audio?.Change((float)v - audio.Volume);
        stack.Children.Add(track);

        stack.Children.Add(Kit.Text("Sortie", 12, "OnSurfaceVariant", FontWeights.Medium));
        foreach (var d in AudioDevices.Outputs())
        {
            var row = new DockPanel();
            var ic = Kit.Icon(d.Name.Contains("casque", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("head", StringComparison.OrdinalIgnoreCase) ? Icons.Headphones : Icons.Speaker, 20, d.IsDefault ? "OnPrimaryContainer" : "OnSurfaceVariant");
            ic.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(ic, Dock.Left);
            row.Children.Add(ic);
            if (d.IsDefault) { var ck = Kit.Icon(Icons.Check, 18, "OnPrimaryContainer"); DockPanel.SetDock(ck, Dock.Right); row.Children.Add(ck); }
            row.Children.Add(Kit.Text(d.Name, 13, d.IsDefault ? "OnPrimaryContainer" : "OnSurface"));
            var box = new Border { Child = row, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 4, 0, 0), Cursor = Cursors.Hand };
            if (d.IsDefault) box.SetResourceReference(Border.BackgroundProperty, "PrimaryContainer");
            else
            {
                box.Background = Brushes.Transparent;
                box.MouseEnter += (_, _) => box.SetResourceReference(Border.BackgroundProperty, "SurfaceHigh");
                box.MouseLeave += (_, _) => box.Background = Brushes.Transparent;
            }
            string id = d.Id;
            box.MouseLeftButtonUp += (_, _) => { AudioDevices.SetDefault(id); Dispatcher.BeginInvoke(Fill, System.Windows.Threading.DispatcherPriority.Background); };
            stack.Children.Add(box);
        }

        var more = Buttons.Filled(Icons.Settings, "Paramètres du son", () => { Close2(); Launch.Run("ms-settings:sound"); }, primary: false);
        more.Margin = new Thickness(0, 14, 0, 0);
        more.HorizontalAlignment = HorizontalAlignment.Left;
        stack.Children.Add(more);
        Body.Child = stack;
    }
}
