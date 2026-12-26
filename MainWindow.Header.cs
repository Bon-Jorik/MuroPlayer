using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using MuroPlayer.Audio;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Своя верхняя строка окна, шкалы, таймер и уведомление о режиме.</summary>
public partial class MainWindow
{
    private const double HeaderHeight = 30;
    private readonly HeaderView _header = new();
    private readonly TextBlock _uptimeText = new()
    {
        Text = "0:00:00", Opacity = 0.55,
        FontSize = 16, FontStyle = FontStyles.Italic, FontWeight = FontWeights.Bold, Margin = new Thickness(12, 0, 12, 0),
        Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xC0, 0x20, 0xC8)), VerticalAlignment = VerticalAlignment.Center,
        Background = Brushes.Transparent, ToolTip = "Таймер. ЛКМ — старт/пауза, ПКМ — сброс.",
    };
    private readonly Stopwatch _uptime = new(), _meterClock = Stopwatch.StartNew();
    private readonly float[] _fft = new float[512], _spectrum = new float[512];
    private Button? _maxButton;

    private void SetupHeader()
    {
        Title = "MuroPlayer";
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = HeaderHeight, ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false,
        });

        var bar = new Grid { Height = HeaderHeight, Background = ColorUtil.FrozenBrush(Color.FromRgb(0x14, 0x17, 0x1C)) };
        var captionStyle = TryFindResource("CaptionButton") as Style;
        var closeStyle = TryFindResource("CloseCaptionButton") as Style;

        _header.IsHitTestVisible = false;
        _header.LeftInset = 26;
        bar.Children.Add(_header);

        // Кликабельная зона поверх левой шкалы громкости: открывает/закрывает микшер.
        var meterHoverBg = ColorUtil.FrozenBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        var meterHoverBorder = ColorUtil.FrozenBrush(Color.FromRgb(0x3A, 0x44, 0x52));
        var meterHit = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = "Микшер громкости",
            Visibility = Visibility.Collapsed,
            SnapsToDevicePixels = true,
        };
        WindowChrome.SetIsHitTestVisibleInChrome(meterHit, true);
        meterHit.SetResourceReference(CursorProperty, "HandCursor");
        meterHit.MouseEnter += (_, _) => { meterHit.Background = meterHoverBg; meterHit.BorderBrush = meterHoverBorder; };
        meterHit.MouseLeave += (_, _) => { meterHit.Background = Brushes.Transparent; meterHit.BorderBrush = Brushes.Transparent; };
        meterHit.MouseLeftButtonDown += (_, e) =>
        {
            UiSounds.Play(UiSoundKind.Click);
            ToggleMixerWindow();
            e.Handled = true;
        };
        meterHit.MouseLeftButtonUp += (_, e) => e.Handled = true;
        _header.MeterBoundsChanged += rect => Dispatcher.BeginInvoke(() =>
        {
            if (rect.IsEmpty || rect.Width < 10)
            {
                meterHit.Visibility = Visibility.Collapsed;
                return;
            }
            meterHit.Margin = new Thickness(rect.X, rect.Y, 0, 0);
            meterHit.Width = rect.Width;
            meterHit.Height = rect.Height;
            meterHit.Visibility = Visibility.Visible;
        });
        bar.Children.Add(meterHit);

        var appIcon = new Image
        {
            Source = App.AppIcon,
            Width = 18,
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(appIcon, BitmapScalingMode.HighQuality);

        var iconHover = ColorUtil.FrozenBrush(Color.FromRgb(0x23, 0x2A, 0x33));
        var appIconBtn = new Border
        {
            Child = appIcon,
            Background = Brushes.Transparent,
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(2, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "О нас",
        };
        WindowChrome.SetIsHitTestVisibleInChrome(appIconBtn, true);
        appIconBtn.SetResourceReference(CursorProperty, "HandCursor");
        appIconBtn.MouseEnter += (_, _) => appIconBtn.Background = iconHover;
        appIconBtn.MouseLeave += (_, _) => appIconBtn.Background = Brushes.Transparent;
        appIconBtn.MouseLeftButtonDown += (_, e) =>
        {
            UiSounds.Play(UiSoundKind.Click);
            OpenAboutWindow();
            e.Handled = true;
        };
        appIconBtn.MouseLeftButtonUp += (_, e) => e.Handled = true;
        bar.Children.Add(appIconBtn);

        var rightPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        WindowChrome.SetIsHitTestVisibleInChrome(_uptimeText, true);
        _uptimeText.SetResourceReference(CursorProperty, "HandCursor");
        _uptimeText.MouseLeftButtonDown += (_, e) =>
        {
            if (_uptime.IsRunning) _uptime.Stop();
            else _uptime.Start();
            SyncUptimeVisual();
            e.Handled = true;
        };
        _uptimeText.MouseLeftButtonUp += (_, e) => e.Handled = true;
        _uptimeText.MouseRightButtonDown += (_, e) =>
        {
            _uptime.Reset();
            SyncUptimeVisual();
            e.Handled = true;
        };
        _uptimeText.MouseRightButtonUp += (_, e) => e.Handled = true;
        rightPanel.Children.Add(_uptimeText);

        Button WindowButton(string glyph, string tip, Action action, Style? style)
        {
            var button = new Button
            {
                Content = glyph,
                ToolTip = tip,
                Style = style,
            };
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            button.Click += (_, _) => action();
            rightPanel.Children.Add(button);
            return button;
        }
        // Слева направо: свернуть, развернуть, закрыть.
        WindowButton("\uE921", "Свернуть", () => WindowState = WindowState.Minimized, captionStyle);
        _maxButton = WindowButton("\uE922", "Развернуть",
            () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, captionStyle);
        WindowButton("\uE8BB", "Закрыть", Close, closeStyle);

        rightPanel.SizeChanged += (_, _) =>
        {
            _header.RightInset = rightPanel.ActualWidth + 8;
            _header.InvalidateVisual();
        };
        bar.Children.Add(rightPanel);

        var headerBorder = new Border
        {
            BorderBrush = ColorUtil.FrozenBrush(Color.FromRgb(0x2E, 0x36, 0x41)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            SnapsToDevicePixels = true,
            Child = bar,
        };

        Grid.SetRow(headerBorder, 0);
        RootGrid.Children.Add(headerBorder);

        void SyncWindowChromeState()
        {
            bool max = WindowState == WindowState.Maximized;
            OuterFrame.Margin = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
            var border = max ? new Thickness(0) : new Thickness(1);
            OuterFrame.BorderThickness = border;
            MidFrame.BorderThickness = border;
            InnerFrame.BorderThickness = border;
            if (_maxButton != null)
            {
                _maxButton.Content = max ? "\uE923" : "\uE922";
                _maxButton.ToolTip = max ? "Восстановить" : "Развернуть";
            }
        }
        StateChanged += (_, _) => SyncWindowChromeState();
        Loaded += (_, _) => SyncWindowChromeState();

        // Полный текст нижней строки по наведению.
        foreach (var text in new[] { StatusText, NowPlayingText, HintText, ProjectTitle, PageHeader })
        {
            text.SetBinding(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = text });
            text.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        NowPlayingText.MaxWidth = 620;
    }

    private void SyncUptimeVisual()
    {
        var up = _uptime.Elapsed;
        string time = $"{(int)up.TotalHours}:{up.Minutes:00}:{up.Seconds:00}";
        if (_uptimeText.Text != time) _uptimeText.Text = time;
        _uptimeText.Opacity = _uptime.IsRunning ? 1.0 : 0.55;
    }

    private void UpdateHeader()
    {
        if (_meterClock.ElapsedMilliseconds < 33) return;
        _meterClock.Restart();

        SyncUptimeVisual();

        var s = AppSettings.Current;
        if (!s.ShowMeters && !s.ShowSpectrum) return;

        float leftSq = 0, rightSq = 0;
        Array.Clear(_spectrum);
        bool any = false;
        foreach (var player in _main.Players.Concat(_extra.Players).Concat(_loop.Players).OfType<FilePlayer>())
        {
            player.Meter(_fft, _spectrum, ref leftSq, ref rightSq);
            any = true;
        }
        if (any)
        {
            for (int i = 0; i < _spectrum.Length; i++)
                if (_spectrum[i] > 0) _spectrum[i] = MathF.Sqrt(_spectrum[i]);
        }
        _header.Push(MathF.Sqrt(leftSq), MathF.Sqrt(rightSq), _spectrum);
    }

    private void ApplyHeader()
    {
        _uptimeText.Visibility = AppSettings.Current.ShowTimer ? Visibility.Visible : Visibility.Collapsed;
        _header.InvalidateVisual();
    }

    private Border? _toast;
    private DispatcherTimer? _toastTimer;
    private int _toastNumber;

    private void ShowModePopup(string message)
    {
        if (_toast == null)
        {
            _toast = new Border
            {
                Background = Brushes.Black, BorderBrush = ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x8A, 0x3A)),
                BorderThickness = new Thickness(2), Padding = new Thickness(24, 10, 24, 10), Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Child = new TextBlock { Foreground = Brushes.White, FontSize = 18, FontWeight = FontWeights.Bold },
            };
            ((Grid)Map.Parent).Children.Add(_toast);
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer.Stop();
                var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
                int shown = _toastNumber;
                fade.Completed += (_, _) => { if (shown == _toastNumber) _toast.Visibility = Visibility.Collapsed; };
                _toast.BeginAnimation(OpacityProperty, fade);
            };
        }
        ((TextBlock)_toast.Child).Text = message;
        _toast.Visibility = Visibility.Visible;
        _toastNumber++;
        FadeIn(_toast);
        _toastTimer!.Stop();
        _toastTimer.Start();
    }

    private Border? _volToast;
    private DispatcherTimer? _volToastTimer;
    private int _volToastNumber;

    private void ShowVolumePopup(string streamLabel, float volume, Color accentColor) =>
        ShowStreamPopup($"{streamLabel}: {Math.Clamp(volume, 0f, 1f) * 100:0}%", accentColor);

    private void ShowSpeedPopup(string streamLabel, double speed, Color accentColor) =>
        ShowStreamPopup($"{streamLabel} · скорость: {speed * 100:0}%", accentColor);

    private void ShowStreamPopup(string text, Color accentColor)
    {
        if (_volToast == null)
        {
            _volToast = new Border
            {
                Background = ColorUtil.FrozenBrush(Color.FromArgb(0xEB, 0x10, 0x13, 0x18)),
                BorderThickness = new Thickness(1.5),
                Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(0, 0, 0, 6),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true,
                Child = new TextBlock
                {
                    Foreground = Brushes.White,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                },
            };
            ((Grid)Map.Parent).Children.Add(_volToast);
            _volToastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _volToastTimer.Tick += (_, _) =>
            {
                _volToastTimer.Stop();
                var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
                int shown = _volToastNumber;
                fade.Completed += (_, _) => { if (shown == _volToastNumber) _volToast.Visibility = Visibility.Collapsed; };
                _volToast.BeginAnimation(OpacityProperty, fade);
            };
        }

        _volToast.BorderBrush = ColorUtil.FrozenBrush(accentColor);
        ((TextBlock)_volToast.Child).Text = text;

        bool wasHidden = _volToast.Visibility != Visibility.Visible;
        _volToast.Visibility = Visibility.Visible;
        _volToastNumber++;
        if (wasHidden)
        {
            FadeIn(_volToast);
        }
        else
        {
            _volToast.BeginAnimation(OpacityProperty, null); // без мерцания при удержании ↑/↓
            _volToast.Opacity = 1;
        }
        _volToastTimer!.Stop();
        _volToastTimer.Start();
    }
}
