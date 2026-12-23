using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Выбор цвета: стандартные, палитра (насыщенность и яркость + тон), HEX, недавние.</summary>
public sealed class ColorWindow : Window
{
    private static readonly string[] Standard =
    {
        "#8E2F2F", "#D64545", "#B5651D", "#F08C2E", "#D4B93C", "#F4E285", "#2F7A45", "#4CB86B", "#1F7A7A", "#48C0C0",
        "#2F5A8E", "#4A90E2", "#5E3F8C", "#9B6BDF", "#8E2F6B", "#E066A6", "#6B4A32", "#6B7280", "#C9CED6", "#FFFFFF",
    };

    private readonly SolidColorBrush _hueBrush = new();
    private readonly SolidColorBrush _previewBrush = new();
    private readonly Rectangle _hueLayer = new();
    private readonly Canvas _square = new() { Width = 256, Height = 160, ClipToBounds = true };
    private readonly Canvas _bar = new() { Width = 256, Height = 18 };
    private readonly Ellipse _dot = new() { Width = 10, Height = 10, Stroke = Brushes.White, StrokeThickness = 2 };
    private readonly Rectangle _mark = new() { Width = 4, Height = 18, Stroke = Brushes.White };
    private readonly Border _preview = new() { Width = 60, Height = 26 };
    private readonly TextBox _hex = new() { Width = 90, Margin = new Thickness(8, 0, 0, 0), MaxLength = 7 };
    private double _h, _s, _v;
    private bool _updating;

    private string Value { get; set; } = "";

    private ColorWindow(string current)
    {
        Title = "Цвет";
        Icon = App.AppIcon;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ColorUtil.FrozenBrush(Color.FromRgb(0x1B, 0x20, 0x28));
        Foreground = Brushes.White;

        _hueLayer.Fill = _hueBrush;
        _preview.Background = _previewBrush;

        var root = new StackPanel { Margin = new Thickness(12), Width = 256 };
        root.Children.Add(Swatches(Standard));
        if (AppSettings.Current.RecentColors.Count > 0)
        {
            root.Children.Add(new TextBlock { Text = "Недавние", Foreground = Brushes.Gray });
            root.Children.Add(Swatches(AppSettings.Current.RecentColors));
        }

        foreach (Rectangle r in new[]
        {
            _hueLayer,
            new Rectangle { Fill = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0) },
            new Rectangle { Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) },
        })
        {
            (r.Width, r.Height) = (256, 160);
            _square.Children.Add(r);
        }
        _square.Children.Add(_dot);

        var hues = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int i = 0; i <= 6; i++) hues.GradientStops.Add(new GradientStop(FromHsv(i * 60, 1, 1), i / 6.0));
        _bar.Background = hues;
        _bar.Children.Add(_mark);

        Draggable(_square, p => { _s = p.X / 256; _v = 1 - p.Y / 160; Show(); });
        Draggable(_bar, p => { _h = p.X / 256 * 360; Show(); });
        _square.Margin = new Thickness(0, 8, 0, 6);
        root.Children.Add(_square);
        root.Children.Add(_bar);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
        row.Children.Add(_preview);
        row.Children.Add(_hex);
        root.Children.Add(row);
        _hex.TextChanged += (_, _) => { if (!_updating && _hex.Text.Length == 7) Set(_hex.Text, false); };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "Выбрать", IsDefault = true };
        ok.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(ok);
        buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true });
        root.Children.Add(buttons);
        Content = root;
        WindowChromeHelper.Apply(this, allowMinimize: false);

        Set(string.IsNullOrEmpty(current) ? Standard[0] : current, true);
    }

    /// <summary>Возвращает цвет "#RRGGBB" или null, если отменили.</summary>
    public static string? Ask(Window owner, string current)
    {
        var dialog = new ColorWindow(current) { Owner = owner };
        if (dialog.ShowDialog() != true) return null;
        var recent = AppSettings.Current.RecentColors;
        recent.Remove(dialog.Value);
        recent.Insert(0, dialog.Value);
        if (recent.Count > 10) recent.RemoveRange(10, recent.Count - 10);
        AppSettings.Current.Save();
        return dialog.Value;
    }

    private WrapPanel Swatches(IEnumerable<string> colors)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        foreach (string hex in colors)
        {
            if (ColorUtil.TryParse(hex) is not { } parsed) continue;
            var swatch = new Border
            {
                Width = 22, Height = 22, Margin = new Thickness(1.5),
                Background = ColorUtil.FrozenBrush(parsed),
            };
            swatch.SetResourceReference(CursorProperty, "HandCursor");
            string captured = hex;
            swatch.MouseLeftButtonDown += (_, _) => Set(captured, true);
            panel.Children.Add(swatch);
        }
        return panel;
    }

    private static void Draggable(Canvas canvas, Action<Point> apply)
    {
        void Take(MouseEventArgs e)
        {
            Point p = e.GetPosition(canvas);
            apply(new Point(Math.Clamp(p.X, 0, canvas.Width), Math.Clamp(p.Y, 0, canvas.Height)));
        }
        canvas.MouseLeftButtonDown += (_, e) => { canvas.CaptureMouse(); Take(e); };
        canvas.MouseMove += (_, e) => { if (canvas.IsMouseCaptured) Take(e); };
        canvas.MouseLeftButtonUp += (_, _) => canvas.ReleaseMouseCapture();
    }

    private void Set(string hex, bool updateText)
    {
        if (ColorUtil.TryParse(hex) is not { } c) return;
        double max = Math.Max(c.R, Math.Max(c.G, c.B)), d = max - Math.Min(c.R, Math.Min(c.G, c.B));
        _v = max / 255;
        _s = max == 0 ? 0 : d / max;
        _h = d == 0 ? 0 : max == c.R ? 60 * ((c.G - c.B) / d) : max == c.G ? 60 * ((c.B - c.R) / d + 2) : 60 * ((c.R - c.G) / d + 4);
        if (_h < 0) _h += 360;
        Show(updateText);
    }

    private void Show(bool updateText = true)
    {
        Color c = FromHsv(_h, _s, _v);
        Value = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        _hueBrush.Color = FromHsv(_h, 1, 1);
        _previewBrush.Color = c;
        Canvas.SetLeft(_dot, _s * 256 - 5);
        Canvas.SetTop(_dot, (1 - _v) * 160 - 5);
        Canvas.SetLeft(_mark, _h / 360 * 256 - 2);
        if (!updateText) return;
        _updating = true;
        _hex.Text = Value;
        _updating = false;
    }

    private static Color FromHsv(double h, double s, double v)
    {
        double F(int n)
        {
            double k = (n + h / 60) % 6;
            return v - v * s * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1));
        }
        return Color.FromRgb((byte)Math.Round(F(5) * 255), (byte)Math.Round(F(3) * 255), (byte)Math.Round(F(1) * 255));
    }
}
