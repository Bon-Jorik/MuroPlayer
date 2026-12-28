using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MuroPlayer.Audio;
using MuroPlayer.Model;
using MuroPlayer.Settings;

namespace MuroPlayer.Controls;

/// <summary>
/// Карта звуков: блоки-прямоугольники на поле с сеткой. Нулевая точка слева сверху, видна правая нижняя часть.
/// Левая кнопка: клик по блоку запускает звук. Правая кнопка: событие RightPressed (пауза).
/// Средняя кнопка с перетаскиванием двигает карту.
/// Ctrl + колесо: масштаб, колесо: прокрутка по вертикали, Shift + колесо: по горизонтали.
/// </summary>
public sealed partial class MapControl : FrameworkElement
{
    /// <summary>Размер одной клетки сетки в пикселях при масштабе 1.</summary>
    public const double Cell = 14;
    private const double MinZoom = 0.4;
    private const double MaxZoom = 2.5;

    private static readonly Typeface BlockTypeface = new("Segoe UI Semibold");
    private static readonly Typeface TimeTypeface = new("Consolas");

    private static SolidColorBrush MakeBrush(Color color) => ColorUtil.FrozenBrush(color);

    private static Pen MakePen(Color color, double thickness = 1)
    {
        var pen = new Pen(MakeBrush(color), thickness);
        pen.Freeze();
        return pen;
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static readonly Color DefaultFill = Color.FromRgb(0x23, 0x2A, 0x33);
    private static readonly Color DefaultZoneColor = Color.FromRgb(0x52, 0x67, 0x7E);
    private const double ZoneHeaderHeight = 18;
    private static SolidColorBrush BgBrush = MakeBrush(Color.FromRgb(0x10, 0x13, 0x18));
    private static readonly SolidColorBrush LightText = MakeBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));
    private static readonly SolidColorBrush DarkText = MakeBrush(Color.FromRgb(0x10, 0x13, 0x18));
    private static SolidColorBrush MainProgressBrush = MakeBrush(Color.FromArgb(0x78, 0x5F, 0xB3, 0x6A));
    private static SolidColorBrush ExtraProgressBrush = MakeBrush(Color.FromArgb(0x78, 0x4A, 0x90, 0xE2));
    private static SolidColorBrush LoopProgressBrush = MakeBrush(Color.FromArgb(0x78, 0x9B, 0x6B, 0xDF));
    private static readonly SolidColorBrush FadingBrush = MakeBrush(Color.FromArgb(0x60, 0xF0, 0x9A, 0x3E));
    private static readonly SolidColorBrush PlayedDimBrush = MakeBrush(Color.FromArgb(0x75, 0x0A, 0x0D, 0x12));
    private static readonly SolidColorBrush PlayedMarkBrush = MakeBrush(Color.FromArgb(0xCC, 0x9A, 0xA5, 0xB1));
    private static readonly SolidColorBrush TimeBgBrush = MakeBrush(Color.FromArgb(0xB8, 0x10, 0x13, 0x18));
    private static readonly SolidColorBrush DropTargetFill = MakeBrush(Color.FromArgb(0x40, 0x4A, 0x90, 0xE2));
    private static readonly Pen DropTargetPen = MakePen(Color.FromRgb(0x4A, 0x90, 0xE2), 2);
    private static readonly SolidColorBrush ErrorBadgeBrush = MakeBrush(Color.FromRgb(0xD6, 0x45, 0x45));
    private static readonly Pen ErrorPen = MakePen(Color.FromRgb(0xD6, 0x45, 0x45), 1.5);
    private static readonly Pen BorderPen = MakePen(Color.FromRgb(0x3A, 0x44, 0x52));
    private static Pen GridPen = MakePen(Color.FromRgb(0x1A, 0x20, 0x28));
    private static Pen PlayPen = MakePen(Color.FromRgb(0x5F, 0xB3, 0x6A), 2);
    private static Pen ExtraPen = MakePen(Color.FromRgb(0x4A, 0x90, 0xE2), 2);
    private static Pen LoopPen = MakePen(Color.FromRgb(0x9B, 0x6B, 0xDF), 2);
    private static readonly Pen FadingPen = MakePen(Color.FromRgb(0xF0, 0x9A, 0x3E), 2);
    private static readonly Pen PausedPen = MakePen(Color.FromRgb(0xE0, 0xD0, 0x40), 2);

    private static readonly Dictionary<Color, SolidColorBrush> BrushCache = new();
    private static readonly Dictionary<Color, Pen> ZonePenCache = new();

    private static SolidColorBrush BrushFor(Color color)
    {
        if (!BrushCache.TryGetValue(color, out var brush))
        {
            brush = MakeBrush(color);
            BrushCache[color] = brush;
        }
        return brush;
    }

    private static Pen ZonePenFor(Color color)
    {
        if (!ZonePenCache.TryGetValue(color, out var pen))
        {
            pen = MakePen(color, 1.5);
            ZonePenCache[color] = pen;
        }
        return pen;
    }

    private IReadOnlyList<SoundBlock> _blocks = Array.Empty<SoundBlock>();
    private IReadOnlyList<MapZone> _zones = Array.Empty<MapZone>();
    private readonly Dictionary<Guid, SoundBlock> _byId = new();
    private readonly Dictionary<Guid, long> _played = new();
    private readonly HashSet<Guid> _errorIds = new();
    private int _playedDimSeconds = 10;
    private DrawingGroup? _world;
    private SoundBlock? _dropTarget;
    private IReadOnlyList<PlayingInfo> _playing = Array.Empty<PlayingInfo>();
    private bool _showOrigin;
    private double _viewX;
    private double _viewY;
    private double _zoom = 1.0;

    private bool _leftActive;
    private bool _leftHandledOnPress;
    private Point _leftDown;
    private bool _panning;
    private Point _panStart;
    private double _panViewX;
    private double _panViewY;

    public MapControl()
    {
        ClipToBounds = true;
        Focusable = false;
    }

    public double ViewX => _viewX;
    public double ViewY => _viewY;
    public double Zoom => _zoom;
    public bool IsAtOrigin => Math.Abs(_viewX) < 0.5 && Math.Abs(_viewY) < 0.5;
    public bool HasPlayedMarks => _played.Count > 0;

    /// <summary>Подсветка целевого блока при перетаскивании кнопки «Репетиция».</summary>
    public SoundBlock? DropTarget
    {
        get => _dropTarget;
        set
        {
            if (ReferenceEquals(_dropTarget, value)) return;
            _dropTarget = value;
            InvalidateVisual();
        }
    }

    /// <summary>Возвращает блок в точке карты (координаты относительно MapControl) или null.</summary>
    public SoundBlock? BlockAtPoint(Point p) => BlockAt(p);

    /// <summary>Показывать перекрестие нулевой точки (режим редактирования). Сетка видна всегда.</summary>
    public bool ShowOrigin
    {
        get => _showOrigin;
        set
        {
            CancelDrag();
            _showOrigin = value;
            _selected.Clear();
            _selectedZone = null;
            Cursor = null;
            InvalidateVisual();
        }
    }

    /// <summary>Запускать звук сразу при нажатии кнопки мыши (режим плеера), а не при отпускании.</summary>
    public bool TriggerOnPress { get; set; }

    /// <summary>Клик по блоку.</summary>
    public event Action<SoundBlock>? BlockClicked;

    /// <summary>Клик по пустому месту.</summary>
    public event Action? EmptyClicked;

    /// <summary>Нажата правая кнопка мыши (блок под курсором или null).</summary>
    public event Action<SoundBlock?>? RightPressed;

    /// <summary>Сдвиг или масштаб карты изменились.</summary>
    public event Action? ViewChanged;

    public void MarkPlayed(Guid blockId)
    {
        bool added = !_played.ContainsKey(blockId);
        _played[blockId] = Stopwatch.GetTimestamp();
        if (added) InvalidateVisual();
    }

    public void ClearPlayed()
    {
        if (_played.Count == 0) return;
        _played.Clear();
        InvalidateVisual();
    }

    /// <summary>Снимает затемнение с блоков, для которых истёк таймер PlayedDimSeconds (если > 0).</summary>
    public void TickPlayed()
    {
        if (_played.Count == 0) return;
        long now = Stopwatch.GetTimestamp();

        // Пока блок продолжает играть, отсчёт затемнения не идёт.
        for (int i = 0; i < _playing.Count; i++)
        {
            Guid id = _playing[i].BlockId;
            if (_played.ContainsKey(id))
                _played[id] = now;
        }

        if (_playedDimSeconds <= 0) return;
        long ttlTicks = _playedDimSeconds * Stopwatch.Frequency;
        List<Guid>? expired = null;
        foreach (var (id, stamped) in _played)
        {
            if (now - stamped >= ttlTicks)
            {
                expired ??= new List<Guid>();
                expired.Add(id);
            }
        }
        if (expired == null) return;
        foreach (Guid id in expired) _played.Remove(id);
        InvalidateVisual();
    }

    public void SetErrorIds(HashSet<Guid> errorIds)
    {
        if (_errorIds.SetEquals(errorIds)) return;
        _errorIds.Clear();
        _errorIds.UnionWith(errorIds);
        InvalidateVisual();
    }

    public void SetBlocks(IReadOnlyList<SoundBlock>? blocks, double viewX, double viewY, double zoom, IReadOnlyList<MapZone>? zones = null)
    {
        CancelDrag();
        if (!ReferenceEquals(blocks, _blocks))
        {
            _selected.Clear();
            _selectedZone = null;
        }
        _blocks = blocks ?? Array.Empty<SoundBlock>();
        _zones = zones ?? Array.Empty<MapZone>();
        _viewX = viewX;
        _viewY = viewY;
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        ClampView();
        InvalidateBlocks();
    }

    /// <summary>Прокручивает карту так, чтобы указанный блок оказался в центре видимой области.</summary>
    public void CenterOn(SoundBlock block)
    {
        if (!_byId.ContainsKey(block.Id)) return;
        double cx = (block.X + block.Width * 0.5) * Cell * _zoom;
        double cy = (block.Y + block.Height * 0.5) * Cell * _zoom;
        double w = ActualWidth > 10 ? ActualWidth : 800;
        double h = ActualHeight > 10 ? ActualHeight : 500;
        _viewX = w * 0.5 - cx;
        _viewY = h * 0.5 - cy;
        ViewMoved();
    }

    /// <summary>Содержимое страницы изменилось (добавили, удалили, переименовали блоки или рамки).</summary>
    public void InvalidateBlocks()
    {
        _byId.Clear();
        foreach (var block in _blocks)
            _byId[block.Id] = block;
        _selected.RemoveWhere(b => !_byId.ContainsKey(b.Id));
        if (_selectedZone != null && !_zones.Contains(_selectedZone))
            _selectedZone = null;
        _world = null;
        InvalidateVisual();
    }

    /// <summary>Список играющих блоков для подсветки. Перерисовка только если что-то играет или только что перестало.</summary>
    public void SetPlaying(IReadOnlyList<PlayingInfo> playing)
    {
        bool had = _playing.Count > 0;
        _playing = playing;
        if (had || playing.Count > 0)
            InvalidateVisual();
    }

    // ---------- отрисовка ----------

    private DrawingGroup BuildWorld()
    {
        var group = new DrawingGroup();
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        using (DrawingContext dc = group.Open())
        {
            // Сначала рисуем фоновые рамки-зоны, чтобы звуковые блоки всегда оставались поверх них.
            for (int zi = 0; zi < _zones.Count; zi++)
            {
                var zone = _zones[zi];
                var zRect = new Rect(zone.X * Cell + 1, zone.Y * Cell + 1,
                    Math.Max(4 * Cell - 2, zone.Width * Cell - 2), Math.Max(3 * Cell - 2, zone.Height * Cell - 2));
                Color zColor = ColorUtil.TryParse(zone.Color) ?? DefaultZoneColor;

                dc.DrawRectangle(BrushFor(WithAlpha(zColor, 0x16)), ZonePenFor(zColor), zRect);

                double hdrH = Math.Min(ZoneHeaderHeight, zRect.Height);
                var hdrRect = new Rect(zRect.X, zRect.Y, zRect.Width, hdrH);
                dc.DrawRectangle(BrushFor(WithAlpha(zColor, 0x42)), null, hdrRect);
                dc.DrawRectangle(BrushFor(zColor), null, new Rect(zRect.X, zRect.Y, 3, hdrH));

                if (!string.IsNullOrWhiteSpace(zone.Title) && zRect.Width > 16)
                {
                    var label = new FormattedText(zone.Title, CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight, BlockTypeface, 11, LightText, ppd)
                    {
                        MaxTextWidth = Math.Max(1, zRect.Width - 12),
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis,
                    };
                    dc.DrawText(label, new Point(zRect.X + 7, zRect.Y + Math.Max(0, (hdrH - label.Height) / 2)));
                }
            }

            for (int index = 0; index < _blocks.Count; index++)
            {
                var block = _blocks[index];
                var rect = new Rect(block.X * Cell + 1, block.Y * Cell + 1,
                    Math.Max(2, block.Width * Cell - 2), Math.Max(2, block.Height * Cell - 2));

                Color fill = ColorUtil.TryParse(block.Color) ?? DefaultFill;
                dc.DrawRectangle(BrushFor(fill), IsCovered(index) ? OverlapPen : BorderPen, rect);

                double luminance = (0.299 * fill.R + 0.587 * fill.G + 0.114 * fill.B) / 255.0;
                var brush = luminance > 0.6 ? DarkText : LightText;
                double padX = Math.Max(12, rect.Width * 0.14);
                double padY = Math.Max(10, rect.Height * 0.24);
                double availW = Math.Max(1, rect.Width - padX);
                double availH = Math.Max(1, rect.Height - padY);
                var text = FitBlockText(block.Name ?? "", availW, availH, brush, ppd, _autoFitFont, _fontSize, _maxFontSize);
                dc.DrawText(text, new Point(rect.X + (rect.Width - availW) / 2, rect.Y + Math.Max(0, (rect.Height - text.Height) / 2)));
            }
        }

        group.Freeze();
        return group;
    }

    public static FormattedText FitBlockText(
        string label, double availW, double availH, Brush brush, double ppd,
        bool autoFit, double fixedSize, double maxAutoSize)
    {
        FormattedText Make(double size, bool bounded)
        {
            var ft = new FormattedText(label, CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, BlockTypeface, size, brush, ppd)
            {
                MaxTextWidth = availW,
                Trimming = bounded ? TextTrimming.CharacterEllipsis : TextTrimming.None,
                TextAlignment = TextAlignment.Center,
            };
            if (bounded) ft.MaxTextHeight = availH;
            return ft;
        }

        if (!autoFit || string.IsNullOrWhiteSpace(label))
            return Make(Math.Clamp(fixedSize, 7, 64), bounded: true);

        const double minSize = 7.0;
        double hi = Math.Min(Math.Clamp(maxAutoSize, minSize, 64), Math.Max(minSize, availH * 0.85));

        static bool FitsClean(FormattedText ft, double w, double h) =>
            ft.Height <= h + 0.5 && ft.MinWidth <= w + 0.5;

        // Быстрый путь: помещается на максимальном размере без разрыва слов.
        var atHi = Make(hi, bounded: false);
        if (FitsClean(atHi, availW, availH))
            return atHi;

        // Бинарный поиск максимального размера без разрыва слов.
        var atMin = Make(minSize, bounded: false);
        if (FitsClean(atMin, availW, availH))
        {
            double lo = minSize;
            FormattedText bestFt = atMin;
            for (int i = 0; i < 7; i++)
            {
                double mid = (lo + hi) * 0.5;
                var candidate = Make(mid, bounded: false);
                if (FitsClean(candidate, availW, availH))
                {
                    lo = mid;
                    bestFt = candidate;
                }
                else
                {
                    hi = mid;
                }
            }
            return bestFt;
        }

        // Запасной путь (длинное имя файла без пробелов): разрешаем перенос, но стараемся уместить целиком.
        if (atMin.Height <= availH + 0.5)
        {
            double lo = minSize;
            FormattedText bestFt = atMin;
            for (int i = 0; i < 7; i++)
            {
                double mid = (lo + hi) * 0.5;
                var candidate = Make(mid, bounded: false);
                if (candidate.Height <= availH + 0.5)
                {
                    lo = mid;
                    bestFt = candidate;
                }
                else
                {
                    hi = mid;
                }
            }
            return bestFt;
        }

        // Крайний случай: не влезает даже на 7 pt — аккуратно обрезаем с многоточием.
        return Make(minSize, bounded: true);
    }

    private void DrawGrid(DrawingContext dc, double w, double h, double ox, double oy)
    {
        double step = Cell * _zoom;
        double stride = step < 6 ? Math.Ceiling(6 / step) * step : step;

        double top = Math.Max(oy, 0), left = Math.Max(ox, 0);
        for (double x = ox; x < w; x += stride)
            if (x >= 0) dc.DrawLine(GridPen, new Point(x, top), new Point(x, h));
        for (double y = oy; y < h; y += stride)
            if (y >= 0) dc.DrawLine(GridPen, new Point(left, y), new Point(w, y));
    }

    private Rect ScreenRect(SoundBlock block, double ox, double oy) =>
        new(block.X * Cell * _zoom + ox + 1, block.Y * Cell * _zoom + oy + 1,
            Math.Max(2, block.Width * Cell * _zoom - 2), Math.Max(2, block.Height * Cell * _zoom - 2));

    private void DrawStatusOverlays(DrawingContext dc, double ox, double oy)
    {
        // Затемнение уже сыгранных блоков (не играющих прямо сейчас)
        if (_played.Count > 0)
        {
            foreach (Guid id in _played.Keys)
            {
                if (!_byId.TryGetValue(id, out var block)) continue;
                bool activeNow = false;
                for (int i = 0; i < _playing.Count; i++)
                {
                    if (_playing[i].BlockId == id) { activeNow = true; break; }
                }
                if (activeNow) continue;

                var rect = ScreenRect(block, ox, oy);
                dc.DrawRectangle(PlayedDimBrush, null, rect);
                if (rect.Width >= 20 && rect.Height >= 14)
                    dc.DrawEllipse(PlayedMarkBrush, null, new Point(rect.Left + 7, rect.Top + 7), 2.5, 2.5);
            }
        }

        // Индикация блоков с отсутствующим или повреждённым файлом
        if (_errorIds.Count > 0)
        {
            double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            foreach (Guid id in _errorIds)
            {
                if (!_byId.TryGetValue(id, out var block)) continue;
                var rect = ScreenRect(block, ox, oy);
                dc.DrawRectangle(null, ErrorPen, rect);
                if (rect.Width >= 24 && rect.Height >= 18)
                {
                    var badge = new Rect(rect.Right - 15, rect.Top + 3, 12, 12);
                    dc.DrawRectangle(ErrorBadgeBrush, null, badge);
                    var mark = new FormattedText("!", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        BlockTypeface, 10, LightText, ppd);
                    dc.DrawText(mark, new Point(badge.X + (badge.Width - mark.Width) / 2, badge.Y + (badge.Height - mark.Height) / 2));
                }
            }
        }
    }

    private static string FormatRemaining(double seconds)
    {
        int s = (int)Math.Ceiling(Math.Max(0, seconds));
        return $"{s / 60}:{s % 60:00}";
    }

    private static Brush ProgressBrushFor(PlayingInfo info) =>
        info.FadingOut ? FadingBrush
        : info.Kind == StreamKind.Extra ? ExtraProgressBrush
        : info.Kind == StreamKind.Loop ? LoopProgressBrush
        : MainProgressBrush;

    private static Pen FramePenFor(PlayingInfo info) =>
        info.Paused ? PausedPen
        : info.FadingOut ? FadingPen
        : info.Kind == StreamKind.Extra ? ExtraPen
        : info.Kind == StreamKind.Loop ? LoopPen
        : PlayPen;

    private void DrawPlaying(DrawingContext dc, double ox, double oy)
    {
        if (_playing.Count == 0) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        HashSet<Guid>? drawnTime = null;

        foreach (var info in _playing)
        {
            if (!_byId.TryGetValue(info.BlockId, out var block)) continue;

            var rect = ScreenRect(block, ox, oy);
            double fraction = info.Length > 0 ? Math.Clamp(info.Position / info.Length, 0, 1) : 0;
            dc.DrawRectangle(ProgressBrushFor(info), null,
                new Rect(rect.X, rect.Y, rect.Width * fraction, rect.Height));
            dc.DrawRectangle(null, FramePenFor(info), rect);

            if (rect.Width >= 56 && rect.Height >= 24)
            {
                drawnTime ??= new HashSet<Guid>();
                if (drawnTime.Add(info.BlockId))
                {
                    var time = new FormattedText(FormatRemaining(info.Length - info.Position),
                        CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TimeTypeface, 12, LightText, ppd);
                    var tx = rect.Right - time.Width - 5;
                    var ty = rect.Bottom - time.Height - 3;
                    dc.DrawRectangle(TimeBgBrush, null, new Rect(tx - 3, ty - 1, time.Width + 6, time.Height + 2));
                    dc.DrawText(time, new Point(tx, ty));
                }
            }
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h));
        if (w < 2 || h < 2) return;

        double ox = _viewX, oy = _viewY;

        DrawGrid(dc, w, h, ox, oy);

        _world ??= BuildWorld();
        dc.PushTransform(new MatrixTransform(_zoom, 0, 0, _zoom, ox, oy));
        dc.DrawDrawing(_world);
        dc.Pop();

        DrawStatusOverlays(dc, ox, oy);
        DrawPlaying(dc, ox, oy);
        DrawEditing(dc, ox, oy);
        if (_dropTarget != null && _byId.ContainsKey(_dropTarget.Id))
        {
            var r = ScreenRect(_dropTarget, ox, oy);
            dc.DrawRectangle(DropTargetFill, DropTargetPen, r);
        }
        DrawOffscreen(dc, w, h, ox, oy);
    }

    // ---------- координаты ----------

    private SoundBlock? BlockAt(Point p)
    {
        double gx = (p.X - _viewX) / (_zoom * Cell);
        double gy = (p.Y - _viewY) / (_zoom * Cell);

        for (int i = _blocks.Count - 1; i >= 0; i--)
        {
            var b = _blocks[i];
            if (gx >= b.X && gx < b.X + b.Width && gy >= b.Y && gy < b.Y + b.Height)
                return b;
        }
        return null;
    }

    private void ClampView()
    {
        double maxX = 0, maxY = 0;
        foreach (var b in _blocks)
        {
            maxX = Math.Max(maxX, (b.X + b.Width) * Cell * _zoom);
            maxY = Math.Max(maxY, (b.Y + b.Height) * Cell * _zoom);
        }
        foreach (var z in _zones)
        {
            maxX = Math.Max(maxX, (z.X + z.Width) * Cell * _zoom);
            maxY = Math.Max(maxY, (z.Y + z.Height) * Cell * _zoom);
        }
        _viewX = Math.Clamp(_viewX, -(maxX + 200), 0);
        _viewY = Math.Clamp(_viewY, -(maxY + 200), 0);
    }

    private void ViewMoved()
    {
        ClampView();
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    // ---------- мышь ----------

    private void CaptureIfNeeded()
    {
        if (!IsMouseCaptured) CaptureMouse();
    }

    private void ReleaseIfIdle()
    {
        if (!_leftActive && !_panning && IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _leftActive = true;
        _leftHandledOnPress = false;
        _leftDown = e.GetPosition(this);
        if (_showOrigin)
        {
            EditDown(_leftDown, e.ClickCount);
            return;
        }
        CaptureIfNeeded();

        if (TriggerOnPress)
        {
            _leftHandledOnPress = true;
            var block = BlockAt(_leftDown);
            if (block != null) BlockClicked?.Invoke(block);
            else EmptyClicked?.Invoke();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_leftActive) return;
        _leftActive = false;
        FinishDrag();
        ReleaseIfIdle();
        if (_showOrigin) return;

        if (_leftHandledOnPress) return;
        Point p = e.GetPosition(this);
        if ((p - _leftDown).Length > 4) return; // это было перетаскивание, не клик

        var block = BlockAt(p);
        if (block != null) BlockClicked?.Invoke(block);
        else EmptyClicked?.Invoke();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        RightPressed?.Invoke(BlockAt(e.GetPosition(this)));
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton != MouseButton.Middle) return;
        _panning = true;
        _panStart = e.GetPosition(this);
        _panViewX = _viewX;
        _panViewY = _viewY;
        Cursor = AppCursors.Pan;
        CaptureIfNeeded();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_showOrigin && !_panning) EditMove(e.GetPosition(this));
        if (!_panning) return;
        if (e.MiddleButton != MouseButtonState.Pressed)
        {
            // Отпускание потерялось (например, переключились в другое окно).
            _panning = false;
            Cursor = _brush == null ? null : AppCursors.Brush;
            ReleaseIfIdle();
            return;
        }

        Point p = e.GetPosition(this);
        _viewX = _panViewX + (p.X - _panStart.X);
        _viewY = _panViewY + (p.Y - _panStart.Y);
        ViewMoved();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton != MouseButton.Middle || !_panning) return;
        _panning = false;
        Cursor = _brush == null ? null : AppCursors.Brush;
        ReleaseIfIdle();
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var mods = Keyboard.Modifiers;

        if ((mods & ModifierKeys.Control) != 0)
        {
            Point p = e.GetPosition(this);
            double old = _zoom;
            double next = Math.Clamp(old * (e.Delta > 0 ? 1.1 : 1 / 1.1), MinZoom, MaxZoom);
            if (next == old) return;

            // Точка мира под курсором остаётся на месте. _world не перестраиваем: масштаб задаётся трансформом.
            double worldX = (p.X - _viewX) / old;
            double worldY = (p.Y - _viewY) / old;
            _zoom = next;
            _viewX = p.X - worldX * next;
            _viewY = p.Y - worldY * next;
        }
        else if ((mods & ModifierKeys.Shift) != 0)
        {
            _viewX += e.Delta / 2.0;
        }
        else
        {
            _viewY += e.Delta / 2.0;
        }

        ViewMoved();
        e.Handled = true;
    }
}
