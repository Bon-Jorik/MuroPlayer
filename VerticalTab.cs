using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MuroPlayer.Audio;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Вертикальная вкладка слева, текст сверху вниз. Рисует себя сама: высота равна длине текста.</summary>
public sealed class VerticalTab : FrameworkElement
{
    private const double Thickness = 24, Pad = 9;
    private static readonly Brush Normal = ColorUtil.FrozenBrush(Color.FromRgb(0x9A, 0xA5, 0xB1));
    private static readonly Brush HoverBg = ColorUtil.FrozenBrush(Color.FromRgb(0x1E, 0x24, 0x2D));
    private static readonly Brush ActiveBg = ColorUtil.FrozenBrush(Color.FromRgb(0x23, 0x2A, 0x33));
    private static readonly Brush ActiveAccent = ColorUtil.FrozenBrush(Color.FromRgb(0xC0, 0x60, 0x1A));
    private static readonly Brush ActiveAccentHover = ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x9A, 0x3E));
    private static readonly Pen ActiveBorderPen = MakePen(Color.FromRgb(0x3A, 0x44, 0x52));
    private static readonly Typeface TabTypeface =
        new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private static Pen MakePen(Color color)
    {
        var pen = new Pen(ColorUtil.FrozenBrush(color), 1);
        pen.Freeze();
        return pen;
    }

    private string _text = "";
    private bool _isActive;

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

    /// <summary>Открыто ли окно или панель этой вкладки.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            InvalidateVisual();
        }
    }

    public event RoutedEventHandler? Click;

    public VerticalTab()
    {
        SnapsToDevicePixels = true;
        SetResourceReference(CursorProperty, "HandCursor");
    }

    private FormattedText Format() =>
        new(_text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            TabTypeface, 12, (_isActive || IsMouseOver) ? Brushes.White : Normal,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override Size MeasureOverride(Size available) => new(Thickness, Math.Ceiling(Format().Width) + Pad * 2);

    protected override void OnRender(DrawingContext dc)
    {
        var rect = new Rect(RenderSize);
        if (_isActive)
        {
            dc.DrawRectangle(ActiveBg, ActiveBorderPen, rect);
            dc.DrawRectangle(IsMouseOver ? ActiveAccentHover : ActiveAccent, null, new Rect(0, 0, 3, rect.Height));
        }
        else if (IsMouseOver)
        {
            dc.DrawRectangle(HoverBg, null, rect);
        }
        else
        {
            // Прозрачный фон, чтобы клик ловился по всей вкладке, а не только по буквам.
            dc.DrawRectangle(Brushes.Transparent, null, rect);
        }

        var text = Format();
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
        if (!IsMouseOver) return;
        UiSounds.Play(UiSoundKind.Tab);
        Click?.Invoke(this, new RoutedEventArgs());
    }
}
