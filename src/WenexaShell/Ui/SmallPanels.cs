using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WenexaShell.Core;

namespace WenexaShell.Ui;

/// <summary>Menu d'alimentation (Win+Échap) : verrouiller, veille, déconnexion, redémarrer, éteindre.</summary>
public sealed class SessionWindow : PanelWindow
{
    private readonly ShellHost _host;
    private readonly List<Button> _buttons = new();

    protected override Size PanelSize => new(104, 630);

    public SessionWindow(ShellHost host) : base("right")
    {
        _host = host;
        Title = "WenexaShell alimentation";
        var stack = new StackPanel { Margin = new Thickness(2, 6, 2, 6) };
        void Add(string glyph, string tip, string cmd, string brush)
        {
            var b = new Button { Style = (Style)Application.Current.FindResource("SessionButton"), Content = Kit.Icon(glyph, 30, brush), ToolTip = tip };
            ((TextBlock)b.Content).SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { Source = b });
            b.Click += (_, _) => { Close(animated: false); _host.Command(cmd); };
            _buttons.Add(b);
            stack.Children.Add(b);
        }
        Add(Icons.Coffee, "Rester éveillé (activer / arrêter)", "awake.toggle", "Tertiary");
        Add(Icons.Tune, "Paramètres de WenexaShell", "settings.open", "Primary");
        Add(Icons.Lock, "Verrouiller", "power lock", "OnSurface");
        Add(Icons.Sleep, "Mettre en veille", "power sleep", "OnSurface");
        Add(Icons.Logout, "Se déconnecter", "power logout", "OnSurface");
        Add(Icons.Restart, "Redémarrer", "power reboot", "OnSurface");
        Add(Icons.Power, "Éteindre", "power shutdown", "OnSurface");
        Body.Child = stack;
        Body.Padding = new Thickness(10, 8, 10, 8);
        PreviewKeyDown += OnKey;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        int i = _buttons.FindIndex(b => b.IsKeyboardFocused);
        if (e.Key is Key.Down or Key.Tab) { _buttons[(i + 1 + _buttons.Count) % _buttons.Count].Focus(); e.Handled = true; }
        else if (e.Key == Key.Up) { _buttons[(i - 1 + _buttons.Count) % _buttons.Count].Focus(); e.Handled = true; }
    }

    protected override void OnOpened() => _buttons[2].Focus();
}

/// <summary>Indicateur de volume sur le bord droit (s'affiche puis disparaît seul).</summary>
public sealed class OsdWindow : PanelWindow
{
    private readonly TextBlock _icon = Kit.Icon(Icons.VolumeUp, 22, "OnSurface");
    private readonly Border _fill = new() { CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock _value = Kit.Text("", 12, "OnSurfaceVariant", FontWeights.Medium);
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private const double TrackHeight = 170;

    protected override Size PanelSize => new(70, 270);

    public OsdWindow() : base("right", activatable: false)
    {
        Title = "WenexaShell volume";
        ClickThrough = true;
        _fill.SetResourceReference(Border.BackgroundProperty, "Primary");
        var track = new Border { Width = 20, Height = TrackHeight, CornerRadius = new CornerRadius(10), Child = _fill, Margin = new Thickness(0, 10, 0, 10) };
        track.SetResourceReference(Border.BackgroundProperty, "SurfaceHighest");
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        _value.HorizontalAlignment = HorizontalAlignment.Center;
        _value.TextTrimming = TextTrimming.None;
        stack.Children.Add(_value);
        stack.Children.Add(track);
        stack.Children.Add(_icon);
        Body.Child = stack;
        Body.Padding = new Thickness(10, 12, 10, 12);
        IsHitTestVisible = false;
        _hide.Tick += (_, _) => { _hide.Stop(); Close(animated: true); };
    }

    public void ShowVolume(Wm.MonitorState mon, float volume, bool muted)
    {
        _icon.Text = muted || volume <= 0.001 ? Icons.VolumeOff : volume < 0.5 ? Icons.VolumeDown : Icons.VolumeUp;
        _value.Text = muted ? "muet" : $"{Math.Round(volume * 100)}";
        double target = TrackHeight * (muted ? 0 : volume);
        if (!IsOpen) { _fill.BeginAnimation(HeightProperty, null); _fill.Height = target; Open(mon); }
        else _fill.BeginAnimation(HeightProperty, new DoubleAnimation(target, Kit.Ms(120)) { EasingFunction = Kit.EaseOut });
        _hide.Stop();
        _hide.Start();
    }
}
