using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Вертикальная вкладка слева, текст сверху вниз. Рисует себя сама: высота равна длине текста.</summary>
public sealed class VerticalTab : FrameworkElement
{
    private const double Thickness = 32, Pad = 10;
    private static readonly Brush Normal = ColorUtil.FrozenBrush(Color.FromRgb(0x9A, 0xA5, 0xB1));
    private static readonly Typeface TabTypeface =
        new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private string _text = "";
    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value ?? "";
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    public event RoutedEventHandler? Click;

    public VerticalTab() => SetResourceReference(CursorProperty, "HandCursor");

    private FormattedText Format() =>
        new(_text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            TabTypeface, 15, IsMouseOver ? Brushes.White : Normal, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override Size MeasureOverride(Size available) => new(Thickness, Math.Ceiling(Format().Width) + Pad * 2);

    protected override void OnRender(DrawingContext dc)
    {
        var text = Format();
        // Прозрачный фон, чтобы клик ловился по всей вкладке, а не только по буквам.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        dc.PushTransform(new TranslateTransform(Thickness, 0));
        dc.PushTransform(new RotateTransform(90));
        dc.DrawText(text, new Point(Pad, (Thickness - text.Height) / 2));
        dc.Pop();
        dc.Pop();
    }

    protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); InvalidateVisual(); }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseOver) Click?.Invoke(this, new RoutedEventArgs());
    }
}
