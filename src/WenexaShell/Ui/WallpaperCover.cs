using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WenexaShell.Core;

namespace WenexaShell.Ui;

/// <summary>Image de l'ancien fond, posee juste au-dessus du bureau le temps du fondu enchaine.</summary>
public sealed class WallpaperCover : Window
{
    private IntPtr _h;

    public WallpaperCover(ImageSource img)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Background = Brushes.Black;
        IsHitTestVisible = false;
        Title = "WenexaShell fondu";
        Content = new Image { Source = img, Stretch = Stretch.UniformToFill };
        SourceInitialized += (_, _) =>
        {
            _h = new WindowInteropHelper(this).Handle;
            long ex = Native.ExStyle(_h);
            Native.SetWindowLongPtr(_h, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT));
        };
    }

    public void ShowAt(Native.RECT r)
    {
        Show();
        // tout en bas : au-dessus du bureau, sous toutes les fenetres
        Native.SetWindowPos(_h, Native.HWND_BOTTOM, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOACTIVATE);
    }

    public void FadeAndClose()
    {
        var a = new DoubleAnimation(1, 0, Motion.Ms(700)) { EasingFunction = Motion.Standard };
        a.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, a);
    }
}
