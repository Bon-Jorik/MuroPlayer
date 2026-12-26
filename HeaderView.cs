using System.Globalization;
using System.Windows;
using System.Windows.Media;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Рисованная часть верхней строки: название, надпись, шкала громкости, спектр.</summary>
public sealed class HeaderView : FrameworkElement
{
    private const int Ticks = 46, Bars = 48;
    private static readonly Brush Dim = Make(0x1F, 0x4A, 0x6E), Lit = Make(0xC0, 0x20, 0xC8),
        Blue = Make(0x2A, 0x1C, 0xF0), Grey = Make(0x8A, 0x90, 0x99), Glow = Make(0x30, 0x40, 0xE0);
    private static readonly Pen GlowPen = MakePen(Glow, 3);
    private static readonly Typeface HeaderTypeface =
        new(new FontFamily("Segoe UI"), FontStyles.Italic, FontWeights.Black, FontStretches.Normal);

    private readonly float[] _bars = new float[Bars];
    private float _level;

    /// <summary>Отступы слева (иконка) и справа (таймер и кнопки окна) для центрирования по всей ширине окна.</summary>
    public double LeftInset { get; set; }
    public double RightInset { get; set; }

    /// <summary>Прямоугольник левой шкалы громкости в координатах HeaderView (для клика по микшеру).</summary>
    public Rect MeterBounds { get; private set; }
    public event Action<Rect>? MeterBoundsChanged;

    // Кэш текста и контура, чтобы не пересоздавать FormattedText 30 раз в секунду.
    private double _cachedPpd;
    private FormattedText? _cachedTitle;
    private string? _cachedLogoText;
    private FormattedText? _cachedLogo;

    private static Brush Make(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen MakePen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    /// <summary>Новые данные около 30 раз в секунду; спад плавный. В тишине не перерисовывает.</summary>
    public void Push(float left, float right, float[] spectrum)
    {
        static float Scale(float v, float floorDb) =>
            v <= 0 ? 0 : Math.Clamp(1 - 20 * MathF.Log10(v) / floorDb, 0, 1);

        float peakLr = Math.Max(left, right);
        float nextLevel = Math.Max(Scale(peakLr, -48), Math.Max(0f, _level - 0.06f));
        bool changed = Math.Abs(nextLevel - _level) > 1e-4f;
        _level = nextLevel;

        int maxBin = spectrum.Length - 1;
        for (int i = 0; i < Bars; i++)
        {
            // Логарифмическая шкала частот с линейной интерполяцией на нижних полосах (без дублирования бинов).
            double f0 = Math.Pow(maxBin, i / (double)Bars);
            double f1 = Math.Pow(maxBin, (i + 1) / (double)Bars);
            float peak;
            int b0 = (int)f0;
            int b1 = (int)f1;
            if (b1 > b0)
            {
                peak = 0;
                for (int k = b0; k <= b1 && k < spectrum.Length; k++)
                    peak = Math.Max(peak, spectrum[k]);
            }
            else
            {
                double center = 0.5 * (f0 + f1);
                int lo = Math.Clamp((int)center, 0, maxBin);
                int hi = Math.Min(lo + 1, maxBin);
                float frac = (float)(center - lo);
                peak = spectrum[lo] + (spectrum[hi] - spectrum[lo]) * frac;
            }

            float nextBar = Math.Max(Scale(peak, -60), Math.Max(0f, _bars[i] - 0.07f));
            if (Math.Abs(nextBar - _bars[i]) > 1e-4f) changed = true;
            _bars[i] = nextBar;
        }

        if (changed) InvalidateVisual();
    }

    private void EnsureTextCache(double ppd, string logoText)
    {
        if (Math.Abs(ppd - _cachedPpd) > 1e-4)
        {
            _cachedPpd = ppd;
            _cachedTitle = new FormattedText("MuroPlayer", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                HeaderTypeface, 14, Grey, ppd);
            _cachedLogo = null;
            _cachedLogoText = null;
        }
        if (_cachedLogoText != logoText)
        {
            _cachedLogoText = logoText;
            _cachedLogo = logoText.Length > 0
                ? new FormattedText(logoText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    HeaderTypeface, 17, Lit, ppd)
                : null;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var s = AppSettings.Current;
        double w = ActualWidth, h = ActualHeight, center = w / 2;
        if (w < 2 || h < 2) return;

        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        EnsureTextCache(ppd, s.HeaderText ?? "");

        double titleEnd = LeftInset + 12;
        if (s.ShowTitle && _cachedTitle != null)
        {
            dc.DrawText(_cachedTitle, new Point(LeftInset + 12, (h - _cachedTitle.Height) / 2));
            titleEnd += _cachedTitle.Width + 16;
        }

        double half = 6;
        if (s.ShowLogo && _cachedLogo != null)
        {
            var at = new Point(center - _cachedLogo.Width / 2, (h - _cachedLogo.Height) / 2);
            dc.DrawGeometry(null, GlowPen, _cachedLogo.BuildGeometry(at));
            dc.DrawText(_cachedLogo, at);
            half = _cachedLogo.Width / 2 + 12;
        }

        // Симметричная ширина для левой шкалы громкости и правого анализатора спектра.
        const double maxWing = Ticks * 5.0; // 230 px
        double leftAvail = Math.Max(0, center - half - titleEnd);
        double rightAvail = Math.Max(0, (w - RightInset) - (center + half));
        bool canSpectrum = s.ShowSpectrum && rightAvail / Bars >= 2.2;
        double wing = s.ShowMeters && canSpectrum
            ? Math.Min(maxWing, Math.Min(leftAvail, rightAvail))
            : Math.Min(maxWing, leftAvail);

        // Левая шкала громкости (общий максимум L/R).
        double step = wing / Ticks;
        Rect nextMeterBounds = Rect.Empty;
        if (s.ShowMeters && step >= 2)
        {
            nextMeterBounds = new Rect(Math.Max(0, center - half - wing - 4), 2, wing + 8, Math.Max(0, h - 4));
            for (int row = 0; row < 3; row++)
            {
                int count = Ticks - row * 9;
                double y = h / 2 - 9.5 + row * 7;
                for (int i = 0; i < count; i++)
                {
                    dc.DrawRectangle(i < _level * count ? Lit : Dim, null,
                        new Rect(center - half - (i + 1) * step, y, step * 0.5, 5));
                }
            }
        }
        if (MeterBounds != nextMeterBounds)
        {
            MeterBounds = nextMeterBounds;
            MeterBoundsChanged?.Invoke(nextMeterBounds);
        }

        // Правый анализатор спектра: та же ширина, что и у индикатора громкости, симметрично от «МУР».
        if (!canSpectrum) return;
        double specWing = s.ShowMeters ? wing : Math.Min(maxWing, rightAvail);
        double bar = specWing / Bars;
        if (bar < 2.2) return;
        double start = center + half;
        double barW = Math.Max(1.5, bar - 1.5);
        for (int i = 0; i < Bars; i++)
        {
            double height = Math.Max(2, _bars[i] * (h - 8));
            dc.DrawRectangle(Blue, null, new Rect(start + i * bar, h - 4 - height, barW, height));
        }
    }
}
