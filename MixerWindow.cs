using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MuroPlayer.Audio;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>
/// Немодальное окно микшера громкости в стиле аппаратного пульта:
/// вертикальные фейдеры, живые сегментные VU-метры, самодельные векторные кнопки Mute / Стоп / Сброс скорости,
/// а также управление системной громкостью Windows без прав администратора.
/// </summary>
public sealed class MixerWindow : Window
{
    public sealed class ChannelSpec
    {
        public required string Title { get; init; }
        public required string Tooltip { get; init; }
        public required Color Accent { get; init; }
        public required float DefaultVolume { get; init; }
        public required Func<float> GetVolume { get; init; }
        public required Action<float> SetVolume { get; init; }
        public required Func<bool> GetMuted { get; init; }
        public required Action<bool> SetMuted { get; init; }
        public required Func<float> GetPeak { get; init; }
        public Func<bool>? IsActive { get; init; }
        public Action? StopWithFade { get; init; }
        public string? StopTooltip { get; init; }
        public Func<double>? GetSpeed { get; init; }
        public Action? ResetSpeed { get; init; }
        public Func<bool>? GetNormalize { get; init; }
        public Action<bool>? SetNormalize { get; init; }
        public Func<double>? GetTargetLufs { get; init; }
        public Action? TestSound { get; init; }
        public string? TestTooltip { get; init; }
        public bool SeparatedLeft { get; init; }
    }

    private sealed class ChannelStrip
    {
        public required ChannelSpec Spec { get; init; }
        public required VerticalFader Fader { get; init; }
        public required VerticalVuMeter Vu { get; init; }
        public required TextBlock ValueText { get; init; }
        public required Button MuteBtn { get; init; }
        public required Path MuteIcon { get; init; }
        public Button? StopBtn { get; init; }
        public Path? StopIcon { get; init; }
        public Button? SpeedBtn { get; init; }
        public Path? SpeedIcon { get; init; }
        public Button? NormBtn { get; init; }
        public Path? NormIcon { get; init; }
        public bool LastMuted { get; set; }
        public bool LastActive { get; set; }
        public int LastSpeedPct { get; set; } = -1;
        public bool LastNorm { get; set; }
        public bool NormInitialized { get; set; }
    }

    // Самодельные угловатые векторные иконки в стиле MuroPlayer (14×14).
    private static readonly Geometry SpeakerOnGeom = Geometry.Parse("M 1,5 H 4 L 7.5,2 V 12 L 4,9 H 1 Z M 9.5,4.5 L 11,6 V 8 L 9.5,9.5 M 11.2,2.5 L 13.2,4.8 V 9.2 L 11.2,11.5");
    private static readonly Geometry SpeakerMuteGeom = Geometry.Parse("M 1,5 H 4 L 7.5,2 V 12 L 4,9 H 1 Z M 9.5,4.5 L 13.5,9.5 M 13.5,4.5 L 9.5,9.5");
    private static readonly Geometry StopSquareGeom = Geometry.Parse("M 3,3 H 11 V 11 H 3 Z");
    private static readonly Geometry SpeedResetGeom = Geometry.Parse("M 11.5,8.5 V 11.5 H 2.5 V 3 H 9.5 M 7.2,1 L 10,3 L 7.2,5");
    private static readonly Geometry NormalizeGeom = Geometry.Parse("M 1,3 H 13 M 2.5,12 V 6.5 M 7,12 V 5 M 11.5,12 V 7.5");
    private static readonly Geometry PlayTriangleGeom = Geometry.Parse("M 4,2.5 L 11.5,7 L 4,11.5 Z");

    private static readonly Brush CardBg = ColorUtil.FrozenBrush(Color.FromRgb(0x1B, 0x20, 0x28));
    private static readonly Brush CardBorder = ColorUtil.FrozenBrush(Color.FromRgb(0x2E, 0x36, 0x41));
    private static readonly Brush DimIcon = ColorUtil.FrozenBrush(Color.FromRgb(0x63, 0x6F, 0x7E));
    private static readonly Brush LightIcon = ColorUtil.FrozenBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));
    private static readonly Brush MutedBg = ColorUtil.FrozenBrush(Color.FromRgb(0x3B, 0x1A, 0x1A));
    private static readonly Brush MutedBorder = ColorUtil.FrozenBrush(Color.FromRgb(0xD6, 0x45, 0x45));
    private static readonly Brush MutedIcon = ColorUtil.FrozenBrush(Color.FromRgb(0xFF, 0x7A, 0x7A));

    private readonly List<ChannelStrip> _strips = new();
    private readonly DispatcherTimer _timer;

    public MixerWindow(IEnumerable<ChannelSpec> channels)
    {
        Title = "Микшер";
        Icon = App.AppIcon;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ColorUtil.FrozenBrush(Color.FromRgb(0x14, 0x17, 0x1C));
        Foreground = LightIcon;

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(10),
        };

        foreach (var spec in channels)
        {
            if (spec.SeparatedLeft && row.Children.Count > 0)
            {
                row.Children.Add(new Border
                {
                    Width = 1,
                    Background = CardBorder,
                    Margin = new Thickness(4, 6, 8, 6),
                    SnapsToDevicePixels = true,
                });
            }
            row.Children.Add(BuildStrip(spec));
        }

        Content = row;
        WindowChromeHelper.Apply(this, allowMinimize: true, closeOnEscape: true);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => SyncAll();
        _timer.Start();
        SyncAll();

        Closed += (_, _) =>
        {
            _timer.Stop();
            AppSettings.Current.Save();
        };
    }

    private UIElement BuildStrip(ChannelSpec spec)
    {
        var accentBrush = ColorUtil.FrozenBrush(spec.Accent);
        var card = new Border
        {
            Width = 104,
            Background = CardBg,
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(3, 0, 3, 0),
            SnapsToDevicePixels = true,
            ToolTip = spec.Tooltip,
        };

        var stack = new StackPanel();

        // Верхняя цветовая полоска канала
        stack.Children.Add(new Border
        {
            Height = 3,
            Background = accentBrush,
            SnapsToDevicePixels = true,
        });

        // Название канала
        stack.Children.Add(new TextBlock
        {
            Text = spec.Title,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LightIcon,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(4, 7, 4, 6),
        });

        // Центр: вертикальный фейдер + живой сегментный VU-метр
        var fader = new VerticalFader(spec.Accent, spec.DefaultVolume)
        {
            Width = 38,
            Height = 172,
            Value = spec.GetVolume(),
            ToolTip = $"{spec.Tooltip}\nТянуть ЛКМ, колесо ±2%, двойной клик — сброс ({spec.DefaultVolume * 100:0}%)",
        };
        var vu = new VerticalVuMeter(spec.Accent)
        {
            Width = 10,
            Height = 172,
            Margin = new Thickness(6, 0, 0, 0),
        };

        var metersRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 4),
        };
        metersRow.Children.Add(fader);
        metersRow.Children.Add(vu);
        stack.Children.Add(metersRow);

        // Числовое значение процентов
        var valueText = new TextBlock
        {
            Text = $"{fader.Value * 100:0}%",
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Foreground = LightIcon,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 6),
        };
        stack.Children.Add(valueText);

        fader.ValueChanged += v =>
        {
            spec.SetVolume(v);
            valueText.Text = $"{v * 100:0}%";
        };

        // Нижний ряд компактных векторных кнопок (Mute, Стоп, Сброс скорости)
        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 8),
        };

        (Button Btn, Path Icon) MakeIconButton(Geometry geom, bool fill, string tip, Action onClick)
        {
            var path = new Path
            {
                Data = geom,
                Width = 14,
                Height = 14,
                Stretch = Stretch.None,
                Stroke = fill ? null : LightIcon,
                StrokeThickness = fill ? 0 : 1.5,
                Fill = fill ? LightIcon : null,
                SnapsToDevicePixels = true,
            };
            var btn = new Button
            {
                Content = path,
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                Margin = new Thickness(1.5, 0, 1.5, 0),
                ToolTip = tip,
                Focusable = false,
            };
            btn.Click += (_, _) => onClick();
            btnRow.Children.Add(btn);
            return (btn, path);
        }

        // Mute (у всех каналов)
        var (muteBtn, muteIcon) = MakeIconButton(SpeakerOnGeom, fill: false, "Заглушить канал (Mute)", () =>
        {
            spec.SetMuted(!spec.GetMuted());
            SyncAll();
        });
        muteIcon.StrokeThickness = 1.4;

        Button? stopBtn = null;
        Path? stopIcon = null;
        if (spec.StopWithFade != null)
        {
            (stopBtn, stopIcon) = MakeIconButton(StopSquareGeom, fill: true,
                spec.StopTooltip ?? "Остановить поток с плавным затуханием",
                () => spec.StopWithFade());
        }

        Button? speedBtn = null;
        Path? speedIcon = null;
        if (spec.ResetSpeed != null)
        {
            (speedBtn, speedIcon) = MakeIconButton(SpeedResetGeom, fill: false,
                "Сбросить скорость потока в 100%",
                () => { spec.ResetSpeed(); SyncAll(); });
        }

        Button? normBtn = null;
        Path? normIcon = null;
        if (spec.GetNormalize != null && spec.SetNormalize != null)
        {
            (normBtn, normIcon) = MakeIconButton(NormalizeGeom, fill: false,
                "Нормализация громкости потока (LUFS)",
                () => { spec.SetNormalize(!spec.GetNormalize()); SyncAll(); });
        }

        if (spec.TestSound != null)
        {
            var (testBtn, _) = MakeIconButton(PlayTriangleGeom, fill: true,
                spec.TestTooltip ?? "Проверить громкость",
                () => spec.TestSound());
            testBtn.Tag = "SilentUi";
        }

        stack.Children.Add(btnRow);
        card.Child = stack;

        _strips.Add(new ChannelStrip
        {
            Spec = spec,
            Fader = fader,
            Vu = vu,
            ValueText = valueText,
            MuteBtn = muteBtn,
            MuteIcon = muteIcon,
            StopBtn = stopBtn,
            StopIcon = stopIcon,
            SpeedBtn = speedBtn,
            SpeedIcon = speedIcon,
            NormBtn = normBtn,
            NormIcon = normIcon,
            LastMuted = !spec.GetMuted(), // форсируем первичную отрисовку состояния
        });

        return card;
    }

    private void SyncAll()
    {
        for (int i = 0; i < _strips.Count; i++)
        {
            var st = _strips[i];
            var spec = st.Spec;

            if (!st.Fader.IsDragging)
            {
                float vol = spec.GetVolume();
                if (Math.Abs(st.Fader.Value - vol) > 0.004f)
                    st.Fader.Value = vol;
                string txt = $"{vol * 100:0}%";
                if (st.ValueText.Text != txt)
                    st.ValueText.Text = txt;
            }

            bool muted = spec.GetMuted();
            if (st.LastMuted != muted)
            {
                st.LastMuted = muted;
                st.Fader.IsMuted = muted;
                st.ValueText.Opacity = muted ? 0.45 : 1.0;
                st.MuteIcon.Data = muted ? SpeakerMuteGeom : SpeakerOnGeom;
                st.MuteIcon.Stroke = muted ? MutedIcon : LightIcon;
                st.MuteBtn.ToolTip = muted ? "Включить звук канала" : "Заглушить канал (Mute)";
                if (muted)
                {
                    st.MuteBtn.Background = MutedBg;
                    st.MuteBtn.BorderBrush = MutedBorder;
                }
                else
                {
                    st.MuteBtn.ClearValue(BackgroundProperty);
                    st.MuteBtn.ClearValue(BorderBrushProperty);
                }
            }

            if (st.StopBtn != null && st.StopIcon != null && spec.IsActive != null)
            {
                bool active = spec.IsActive();
                if (st.LastActive != active)
                {
                    st.LastActive = active;
                    st.StopIcon.Fill = active ? LightIcon : DimIcon;
                    st.StopBtn.Opacity = active ? 1.0 : 0.65;
                }
            }

            if (st.SpeedBtn != null && st.SpeedIcon != null && spec.GetSpeed != null)
            {
                int pct = (int)Math.Round(spec.GetSpeed() * 100);
                if (st.LastSpeedPct != pct)
                {
                    st.LastSpeedPct = pct;
                    bool changed = pct != 100;
                    st.SpeedIcon.Stroke = changed ? ColorUtil.FrozenBrush(spec.Accent) : DimIcon;
                    st.SpeedBtn.Opacity = changed ? 1.0 : 0.65;
                    st.SpeedBtn.ToolTip = changed
                        ? $"Сбросить скорость в 100% (сейчас {pct}%)"
                        : "Скорость: 100% (клик — сброс)";
                }
            }

            if (st.NormBtn != null && st.NormIcon != null && spec.GetNormalize != null)
            {
                bool on = spec.GetNormalize();
                if (!st.NormInitialized || st.LastNorm != on)
                {
                    st.NormInitialized = true;
                    st.LastNorm = on;
                    var accent = ColorUtil.FrozenBrush(spec.Accent);
                    st.NormIcon.Stroke = on ? accent : DimIcon;
                    st.NormBtn.Opacity = on ? 1.0 : 0.7;
                    if (on)
                    {
                        st.NormBtn.BorderBrush = accent;
                        st.NormBtn.Background = ColorUtil.FrozenBrush(Color.FromArgb(0x28, spec.Accent.R, spec.Accent.G, spec.Accent.B));
                    }
                    else
                    {
                        st.NormBtn.ClearValue(BackgroundProperty);
                        st.NormBtn.ClearValue(BorderBrushProperty);
                    }
                }
                double target = spec.GetTargetLufs?.Invoke() ?? LoudnessAnalyzer.DefaultTargetLufs;
                st.NormBtn.ToolTip = on
                    ? $"Нормализация громкости: ВКЛ (цель {target:0.#} LUFS)"
                    : $"Нормализация громкости: выкл. (цель {target:0.#} LUFS)";
            }

            st.Vu.Push(muted ? 0f : spec.GetPeak());
        }
    }

    // =====================================================================
    // Вертикальный аппаратный фейдер (жёсткая геометрия, шкала делений)
    // =====================================================================

    private sealed class VerticalFader : FrameworkElement
    {
        private const double CapH = 12, CapW = 24, TrackW = 4, PadY = 8;

        private static readonly Brush TrackBg = ColorUtil.FrozenBrush(Color.FromRgb(0x0E, 0x11, 0x16));
        private static readonly Pen TrackPen = MakePen(Color.FromRgb(0x2E, 0x36, 0x41), 1);
        private static readonly Pen TickPen = MakePen(Color.FromRgb(0x3A, 0x44, 0x52), 1);
        private static readonly Brush CapBg = ColorUtil.FrozenBrush(Color.FromRgb(0x2C, 0x34, 0x40));
        private static readonly Brush CapHoverBg = ColorUtil.FrozenBrush(Color.FromRgb(0x38, 0x42, 0x52));
        private static readonly Pen CapBorder = MakePen(Color.FromRgb(0x52, 0x60, 0x72), 1);
        private static readonly Brush MutedFill = ColorUtil.FrozenBrush(Color.FromRgb(0x45, 0x4E, 0x5B));

        private readonly Brush _accent;
        private readonly Pen _accentPen;
        private readonly float _defaultValue;
        private float _value = 0.5f;
        private bool _muted;
        private bool _dragging;

        public VerticalFader(Color accent, float defaultValue)
        {
            _accent = ColorUtil.FrozenBrush(accent);
            _accentPen = MakePen(accent, 1.5);
            _defaultValue = defaultValue;
            SnapsToDevicePixels = true;
            SetResourceReference(CursorProperty, "HandCursor");
        }

        public bool IsDragging => _dragging;

        public float Value
        {
            get => _value;
            set
            {
                float clamped = Math.Clamp(value, 0f, 1f);
                if (Math.Abs(_value - clamped) < 1e-4f) return;
                _value = clamped;
                InvalidateVisual();
            }
        }

        public bool IsMuted
        {
            get => _muted;
            set
            {
                if (_muted == value) return;
                _muted = value;
                InvalidateVisual();
            }
        }

        public event Action<float>? ValueChanged;

        private static Pen MakePen(Color color, double thickness)
        {
            var pen = new Pen(ColorUtil.FrozenBrush(color), thickness);
            pen.Freeze();
            return pen;
        }

        private float ValueAt(double y)
        {
            double top = PadY;
            double bottom = Math.Max(top + 1, ActualHeight - PadY);
            double frac = 1.0 - (y - top) / (bottom - top);
            return (float)Math.Round(Math.Clamp(frac, 0.0, 1.0), 2);
        }

        private void SetFromUser(float next)
        {
            next = (float)Math.Round(Math.Clamp(next, 0f, 1f), 2);
            if (Math.Abs(_value - next) < 1e-4f) return;
            _value = next;
            InvalidateVisual();
            ValueChanged?.Invoke(_value);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 4 || h < 24) return;

            // Прозрачная подложка для надёжного попадания клика
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

            double cx = Math.Round(w / 2);
            double top = PadY, bottom = h - PadY, span = bottom - top;

            // Риски шкалы (0, 25, 50, 75, 100%)
            for (int i = 0; i <= 4; i++)
            {
                double ty = Math.Round(top + span * i / 4.0) + 0.5;
                double len = i == 2 ? 6 : 4;
                dc.DrawLine(TickPen, new Point(cx - TrackW / 2 - 2 - len, ty), new Point(cx - TrackW / 2 - 2, ty));
                dc.DrawLine(TickPen, new Point(cx + TrackW / 2 + 2, ty), new Point(cx + TrackW / 2 + 2 + len, ty));
            }

            // Желоб фейдера
            var trackRect = new Rect(cx - TrackW / 2, top, TrackW, span);
            dc.DrawRectangle(TrackBg, TrackPen, trackRect);

            // Заполнение от низа до бегунка
            double knobY = top + (1.0 - _value) * span;
            if (bottom - knobY > 1)
                dc.DrawRectangle(_muted ? MutedFill : _accent, null, new Rect(cx - TrackW / 2 + 0.5, knobY, TrackW - 1, bottom - knobY));

            // Прямоугольный колпачок фейдера с цветной центральной риской
            var capRect = new Rect(cx - CapW / 2, Math.Round(knobY - CapH / 2), CapW, CapH);
            dc.DrawRectangle(_dragging || IsMouseOver ? CapHoverBg : CapBg, _dragging ? _accentPen : CapBorder, capRect);
            double lineY = Math.Round(capRect.Y + CapH / 2) + 0.5;
            dc.DrawLine(_muted ? TrackPen : _accentPen, new Point(capRect.Left + 3, lineY), new Point(capRect.Right - 3, lineY));
        }

        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); InvalidateVisual(); }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (e.ClickCount == 2)
            {
                SetFromUser(_defaultValue);
                e.Handled = true;
                return;
            }
            _dragging = true;
            CaptureMouse();
            SetFromUser(ValueAt(e.GetPosition(this).Y));
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndDrag();
                return;
            }
            SetFromUser(ValueAt(e.GetPosition(this).Y));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!_dragging) return;
            EndDrag();
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            EndDrag();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            SetFromUser(_value + (e.Delta > 0 ? 0.02f : -0.02f));
            e.Handled = true;
        }

        private void EndDrag()
        {
            if (!_dragging) return;
            _dragging = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            InvalidateVisual();
        }
    }

    // =====================================================================
    // Вертикальный сегментный LED VU-метр
    // =====================================================================

    private sealed class VerticalVuMeter : FrameworkElement
    {
        private const int Segments = 22;
        private static readonly Brush OffBrush = ColorUtil.FrozenBrush(Color.FromRgb(0x16, 0x1B, 0x22));
        private static readonly Brush AmberBrush = ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x9A, 0x3E));
        private static readonly Brush PeakBrush = ColorUtil.FrozenBrush(Color.FromRgb(0xE0, 0x52, 0x52));
        private readonly Brush _normalBrush;
        private float _level;

        public VerticalVuMeter(Color accent)
        {
            _normalBrush = ColorUtil.FrozenBrush(accent);
            SnapsToDevicePixels = true;
            IsHitTestVisible = false;
        }

        public void Push(float linear)
        {
            float scaled = linear <= 0f ? 0f : Math.Clamp(1f - 20f * MathF.Log10(linear) / -48f, 0f, 1f);
            float next = Math.Max(scaled, Math.Max(0f, _level - 0.07f));
            if (Math.Abs(next - _level) < 1e-4f) return;
            _level = next;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 2 || h < 20) return;

            const double padY = 8;
            double span = h - padY * 2;
            double slot = span / Segments;
            double segH = Math.Max(2, Math.Floor(slot) - 2);
            int lit = (int)Math.Round(_level * Segments);

            for (int i = 0; i < Segments; i++)
            {
                double y = padY + span - (i + 1) * slot + 1;
                Brush b = i < lit
                    ? (i >= Segments - 2 ? PeakBrush : i >= Segments - 6 ? AmberBrush : _normalBrush)
                    : OffBrush;
                dc.DrawRectangle(b, null, new Rect(0, Math.Round(y), w, segH));
            }
        }
    }
}
