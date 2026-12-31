using System.Windows;
using System.Windows.Media;
using WenexaShell.Services;

namespace WenexaShell.Ui;

/// <summary>Visualiseur facon cava : des barres arrondies qui suivent la musique.</summary>
public sealed class Visualizer : FrameworkElement
{
    private readonly int _bars;
    private readonly bool _vertical;
    private readonly float[] _shown;
    private bool _running;
    private Brush? _brush;

    /// <param name="bars">Nombre de barres.</param>
    /// <param name="vertical">Barres empilees de haut en bas (barre laterale) au lieu de cote a cote.</param>
    public Visualizer(int bars, bool vertical = false)
    {
        _bars = bars;
        _vertical = vertical;
        _shown = new float[bars];
        IsHitTestVisible = false;
        Unloaded += (_, _) => Stop();
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        AudioSpectrum.Acquire();
        CompositionTarget.Rendering += OnFrame;
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
        AudioSpectrum.Release();
        Array.Clear(_shown);
        InvalidateVisual();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var lv = AudioSpectrum.Levels;
        int per = Math.Max(1, AudioSpectrum.Bands / _bars);
        bool changed = false;
        for (int i = 0; i < _bars; i++)
        {
            float v = 0;
            for (int j = 0; j < per && i * per + j < lv.Length; j++) v = Math.Max(v, lv[i * per + j]);
            if (Math.Abs(v - _shown[i]) > 0.005f) { _shown[i] = v; changed = true; }
        }
        if (changed) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        _brush = TryFindResource("Primary") as Brush ?? Brushes.White;
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double gap = 2;
        if (!_vertical)
        {
            double bw = (w - gap * (_bars - 1)) / _bars;
            for (int i = 0; i < _bars; i++)
            {
                double bh = Math.Max(bw, h * _shown[i]);
                double r = bw / 2;
                dc.DrawRoundedRectangle(_brush, null, new Rect(i * (bw + gap), (h - bh) / 2, bw, bh), r, r);
            }
        }
        else
        {
            double bh = (h - gap * (_bars - 1)) / _bars;
            for (int i = 0; i < _bars; i++)
            {
                double bw = Math.Max(bh, w * _shown[i]);
                double r = bh / 2;
                dc.DrawRoundedRectangle(_brush, null, new Rect((w - bw) / 2, i * (bh + gap), bw, bh), r, r);
            }
        }
    }
}
