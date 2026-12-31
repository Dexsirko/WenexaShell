using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WenexaShell.Core;

namespace WenexaShell.Wm;

/// <summary>Voile sombre derriere un bureau special (dim_special de Hyprland). Un clic dessus range le bureau special.</summary>
public sealed class SpecialDim : Window
{
    public IntPtr Handle { get; private set; }
    public event Action? Clicked;

    public SpecialDim()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        Background = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0));
        Opacity = 0;
        Title = "WenexaShell voile";
        MouseLeftButtonDown += (_, _) => Clicked?.Invoke();
        SourceInitialized += (_, _) =>
        {
            Handle = new WindowInteropHelper(this).Handle;
            long ex = Native.ExStyle(Handle);
            Native.SetWindowLongPtr(Handle, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        };
    }

    /// <summary>Affiche le voile sur l'ecran (pixels physiques), juste sous les fenetres du bureau special.</summary>
    public void ShowOn(Native.RECT bounds, IEnumerable<IntPtr> above)
    {
        if (!IsVisible) Show();
        Native.SetWindowPos(Handle, Native.HWND_TOP, bounds.Left, bounds.Top, bounds.Width, bounds.Height, Native.SWP_NOACTIVATE);
        foreach (var h in above)
            Native.SetWindowPos(h, Native.HWND_TOP, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, Motion.Ms(300)) { EasingFunction = Motion.EmphasizedDecel });
    }

    public void HideDim()
    {
        if (!IsVisible) return;
        var a = new DoubleAnimation(0, Motion.Ms(200)) { EasingFunction = Motion.EmphasizedAccel };
        a.Completed += (_, _) => { if (Opacity < 0.05) Hide(); };
        BeginAnimation(OpacityProperty, a);
    }
}
