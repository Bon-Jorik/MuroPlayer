using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace MuroPlayer.Controls;

/// <summary>
/// Волна звука с курсором позиции и метками повтора A-B.
/// Левая кнопка: клик и перетаскивание перематывают. Правая кнопка: выделение фрагмента A-B.
/// </summary>
public sealed class WaveformControl : FrameworkElement
{
    private static SolidColorBrush MakeBrush(byte r, byte g, byte b, byte a = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen MakePen(Brush brush, double thickness = 1)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    private static readonly SolidColorBrush BgBrush = MakeBrush(0x10, 0x13, 0x18);
    private static readonly SolidColorBrush WaveBrush = MakeBrush(0x5F, 0xB3, 0x6A);
    private static readonly SolidColorBrush LoopBrush = MakeBrush(0x3A, 0x8F, 0xD6, 0x40);
    private static readonly Pen CenterPen = MakePen(MakeBrush(0x2E, 0x36, 0x41));
    private static readonly Pen PositionPen = MakePen(MakeBrush(0xFF, 0xFF, 0xFF), 2);
    private static readonly Pen LoopAPen = MakePen(MakeBrush(0x4F, 0xD0, 0x6A), 2);
    private static readonly Pen LoopBPen = MakePen(MakeBrush(0xF0, 0x9A, 0x3E), 2);

    private float[]? _peaks;
    private double _duration;
    private double _position;
    private double _loopA = -1;
    private double _loopB = -1;

    // Кэш волны: строится один раз на размер и данные, дальше рисуется одним вызовом.
    private Geometry? _waveGeometry;
    private double _geometryWidth;
    private double _geometryHeight;

    private bool _seeking;
    private bool _selecting;
    private double _selectAnchorX;

    public float[]? Peaks
    {
        get => _peaks;
        set { _peaks = value; _waveGeometry = null; InvalidateVisual(); }
    }

    public double Duration
    {
        get => _duration;
        set { _duration = value; InvalidateVisual(); }
    }

    public double Position
    {
        get => _position;
        set
        {
            if (Math.Abs(value - _position) < 1e-6) return;
            _position = value;
            InvalidateVisual();
        }
    }

    public double LoopA { get => _loopA; set { _loopA = value; InvalidateVisual(); } }
    public double LoopB { get => _loopB; set { _loopB = value; InvalidateVisual(); } }

    /// <summary>Клик или перетаскивание левой кнопкой: запрошенная позиция в секундах.</summary>
    public event Action<double>? SeekRequested;

    /// <summary>Выделение правой кнопкой: границы фрагмента A и B в секундах (вызывается и во время перетаскивания).</summary>
    public event Action<double, double>? LoopSelected;

    private double TimeToX(double t) => _duration > 0 ? t / _duration * ActualWidth : 0;
    private double XToTime(double x) =>
        ActualWidth > 0 ? Math.Clamp(x / ActualWidth, 0, 1) * _duration : 0;

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        _waveGeometry = null;
    }

    private static Geometry BuildWaveGeometry(float[] peaks, double width, double height)
    {
        int iw = Math.Max(1, (int)width);
        int n = peaks.Length;
        double mid = height / 2;
        var amps = new double[iw];

        for (int x = 0; x < iw; x++)
        {
            int i0 = (int)((long)x * n / iw);
            int i1 = Math.Max(i0 + 1, (int)((long)(x + 1) * n / iw));
            float p = 0;
            for (int i = i0; i < i1 && i < n; i++)
                if (peaks[i] > p) p = peaks[i];
            amps[x] = Math.Min(1.0, p) * (mid - 2);
        }

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(0.5, mid - amps[0]), true, true);

            var top = new List<Point>(iw);
            for (int x = 0; x < iw; x++)
                top.Add(new Point(x + 0.5, mid - amps[x]));
            ctx.PolyLineTo(top, true, false);

            var bottom = new List<Point>(iw);
            for (int x = iw - 1; x >= 0; x--)
                bottom.Add(new Point(x + 0.5, mid + amps[x]));
            ctx.PolyLineTo(bottom, true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h));
        if (w < 2 || h < 2) return;

        double mid = h / 2;
        dc.DrawLine(CenterPen, new Point(0, mid), new Point(w, mid));

        // Область повтора A-B
        if (_loopA >= 0 && _loopB > _loopA && _duration > 0)
        {
            double xa = TimeToX(_loopA), xb = TimeToX(_loopB);
            dc.DrawRectangle(LoopBrush, null, new Rect(xa, 0, Math.Max(1, xb - xa), h));
        }

        // Волна (из кэша)
        var peaks = _peaks;
        if (peaks != null && peaks.Length > 0)
        {
            if (_waveGeometry == null || _geometryWidth != w || _geometryHeight != h)
            {
                _waveGeometry = BuildWaveGeometry(peaks, w, h);
                _geometryWidth = w;
                _geometryHeight = h;
            }
            dc.DrawGeometry(WaveBrush, null, _waveGeometry);
        }

        if (_duration > 0)
        {
            if (_loopA >= 0)
            {
                double x = TimeToX(_loopA);
                dc.DrawLine(LoopAPen, new Point(x, 0), new Point(x, h));
            }
            if (_loopB >= 0)
            {
                double x = TimeToX(_loopB);
                dc.DrawLine(LoopBPen, new Point(x, 0), new Point(x, h));
            }

            double px = TimeToX(_position);
            dc.DrawLine(PositionPen, new Point(px, 0), new Point(px, h));
        }
    }

    // ---------- мышь ----------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_duration <= 0 || _selecting) return;
        _seeking = true;
        CaptureMouse();
        SeekRequested?.Invoke(XToTime(e.GetPosition(this).X));
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (_duration <= 0 || _seeking) return;
        _selecting = true;
        _selectAnchorX = e.GetPosition(this).X;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        double x = e.GetPosition(this).X;

        if (_seeking)
        {
            SeekRequested?.Invoke(XToTime(x));
        }
        else if (_selecting && Math.Abs(x - _selectAnchorX) >= 3)
        {
            double t1 = XToTime(_selectAnchorX), t2 = XToTime(x);
            LoopSelected?.Invoke(Math.Min(t1, t2), Math.Max(t1, t2));
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_seeking)
        {
            _seeking = false;
            ReleaseMouseCapture();
        }
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (_selecting)
        {
            _selecting = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _seeking = false;
        _selecting = false;
    }
}
