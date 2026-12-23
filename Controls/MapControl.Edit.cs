using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MuroPlayer.Model;
using MuroPlayer.Settings;

namespace MuroPlayer.Controls;

/// <summary>Редактирование мышью: выделение, рамка, перемещение, изменение размера.</summary>
public sealed partial class MapControl
{
    private enum Drag { None, Press, Move, Resize, Frame, Paint }

    private static readonly Pen SelectPen = MakePen(Colors.White, 2);
    private static readonly Pen OverlapPen = MakePen(Color.FromRgb(0xE0, 0x40, 0x40), 2);
    private static readonly SolidColorBrush FrameBrush = MakeBrush(Color.FromArgb(0x30, 0x80, 0xB0, 0xFF));

    private readonly HashSet<SoundBlock> _selected = new();
    private readonly List<(SoundBlock Block, BlockRect Old)> _origin = new();
    private Drag _drag;
    private SoundBlock? _pressed;
    private bool _pressedCorner;
    private ModifierKeys _pressMods;
    private Point _worldStart, _worldNow;
    private (int X, int Y) _delta;

    private string? _brush;
    private readonly List<(SoundBlock Block, string Color)> _painted = new();

    /// <summary>Цвет кисти; null означает обычный курсор.</summary>
    public string? BrushColor
    {
        get => _brush;
        set { CancelDrag(); _brush = value; Cursor = value == null ? null : AppCursors.Brush; }
    }

    /// <summary>Конец мазка: прежние цвета покрашенных блоков.</summary>
    public event Action<IReadOnlyList<(SoundBlock Block, string Color)>>? Painted;

    private void Paint(Point p)
    {
        if (BlockAt(p) is not { } block || block.Color == _brush) return;
        _painted.Add((block, block.Color));
        block.Color = _brush!;
        _world = null;
        InvalidateVisual();
    }

    public IReadOnlyCollection<SoundBlock> Selected => _selected;
    public bool IsDragging => _drag != Drag.None;

    /// <summary>Блоки передвинули или изменили размер (старые значения для отмены).</summary>
    public event Action<IReadOnlyList<(SoundBlock Block, BlockRect Old)>>? GeometryChanged;

    /// <summary>Правый клик в редакторе: блок под курсором (или null) и клетка.</summary>
    public event Action<SoundBlock?, (int X, int Y)>? MenuRequested;

    public void Select(IEnumerable<SoundBlock> blocks)
    {
        _selected.Clear();
        _selected.UnionWith(blocks);
        InvalidateVisual();
    }

    public void SelectAll() => Select(_blocks);

    public (int X, int Y) CellAt(Point p)
    {
        Point w = ToWorld(p);
        return (Math.Max(0, (int)Math.Floor(w.X / Cell)), Math.Max(0, (int)Math.Floor(w.Y / Cell)));
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (!_showOrigin || _drag != Drag.None) return;
        Point p = e.GetPosition(this);
        MenuRequested?.Invoke(BlockAt(p), CellAt(p));
        e.Handled = true;
    }

    /// <summary>Точки по краям: в той стороне есть блоки за пределами видимой части.</summary>
    private void DrawOffscreen(DrawingContext dc, double w, double h, double ox, double oy)
    {
        foreach (var b in _blocks)
        {
            double left = b.X * Cell * _zoom + ox, top = b.Y * Cell * _zoom + oy;
            double right = left + b.Width * Cell * _zoom, bottom = top + b.Height * Cell * _zoom;
            if (right > 0 && left < w && bottom > 0 && top < h) continue;
            var at = new Point(Math.Clamp((left + right) / 2, 5, w - 5), Math.Clamp((top + bottom) / 2, 5, h - 5));
            dc.DrawEllipse(BrushFor(ColorUtil.TryParse(b.Color) ?? Colors.LightSteelBlue), null, at, 4, 4);
        }
    }

    public void ClearSelection()
    {
        _selected.Clear();
        InvalidateVisual();
    }

    private Point ToWorld(Point p) => new((p.X - MapMargin - _viewX) / _zoom, (p.Y - MapMargin - _viewY) / _zoom);

    private bool OnCorner(SoundBlock b, Point world)
    {
        double dx = (b.X + b.Width) * Cell - world.X, dy = (b.Y + b.Height) * Cell - world.Y;
        double zone = 10 / _zoom;
        return dx >= 0 && dx <= zone && dy >= 0 && dy <= zone;
    }

    private void EditDown(Point p)
    {
        if (_brush != null)
        {
            _drag = Drag.Paint;
            _painted.Clear();
            CaptureIfNeeded();
            Paint(p);
            return;
        }
        _drag = Drag.Press;
        _pressMods = Keyboard.Modifiers;
        _worldStart = _worldNow = ToWorld(p);
        _pressed = BlockAt(p);
        _pressedCorner = _pressed != null && OnCorner(_pressed, _worldStart);
        _delta = (0, 0);
        CaptureIfNeeded();
    }

    private void EditMove(Point p)
    {
        _worldNow = ToWorld(p);
        if (_brush != null)
        {
            if (_drag == Drag.Paint) Paint(p);
            return;
        }
        if (_drag == Drag.None)
        {
            var under = BlockAt(p);
            Cursor = under != null && OnCorner(under, _worldNow) ? AppCursors.ResizeNWSE : null;
            return;
        }

        if (_drag == Drag.Press)
        {
            if ((p - _leftDown).Length <= 4) return;
            if (_pressed == null) _drag = Drag.Frame;
            else
            {
                if (!_selected.Contains(_pressed))
                {
                    if (_pressMods == ModifierKeys.None) _selected.Clear();
                    _selected.Add(_pressed);
                }
                // Размер: только этот блок, с Shift все выделенные. Перемещение: все выделенные.
                bool resize = _pressedCorner;
                var targets = resize && (_pressMods & ModifierKeys.Shift) == 0
                    ? new[] { _pressed } : _selected.ToArray();
                _origin.Clear();
                foreach (var b in targets) _origin.Add((b, BlockRect.Of(b)));
                _drag = resize ? Drag.Resize : Drag.Move;
            }
        }

        if (_drag is Drag.Move or Drag.Resize)
        {
            int dx = (int)Math.Round((_worldNow.X - _worldStart.X) / Cell);
            int dy = (int)Math.Round((_worldNow.Y - _worldStart.Y) / Cell);
            if (_drag == Drag.Move)
            {
                // Группа не уходит левее и выше нуля и не разъезжается.
                dx = Math.Max(dx, -_origin.Min(o => o.Old.X));
                dy = Math.Max(dy, -_origin.Min(o => o.Old.Y));
            }
            if ((dx, dy) == _delta) return;
            _delta = (dx, dy);
            foreach (var (b, old) in _origin)
            {
                var next = _drag == Drag.Move
                    ? old with { X = old.X + dx, Y = old.Y + dy }
                    : old with { Width = Math.Max(2, old.Width + dx), Height = Math.Max(1, old.Height + dy) };
                next.ApplyTo(b);
            }
            _world = null;
        }
        InvalidateVisual();
    }

    /// <summary>Отменяет незавершённое действие при потере захвата мыши или смене режима, не вызывая клик.</summary>
    private void CancelDrag()
    {
        var drag = _drag;
        _drag = Drag.None;
        _leftActive = false;
        _panning = false;
        _pressed = null;
        Cursor = _brush == null ? null : AppCursors.Brush;
        if (drag == Drag.None) return;

        if (drag is Drag.Move or Drag.Resize)
        {
            foreach (var (b, old) in _origin) old.ApplyTo(b);
            _origin.Clear();
            _world = null;
        }
        else if (drag == Drag.Paint && _painted.Count > 0)
        {
            // Завершённый мазок кисти фиксируем в истории, чтобы не потерять уже перекрашенные блоки.
            Painted?.Invoke(_painted.ToList());
            _painted.Clear();
        }
        ReleaseIfIdle();
        InvalidateVisual();
    }

    private void FinishDrag()
    {
        var drag = _drag;
        _drag = Drag.None;
        if (drag == Drag.None) return;

        if (drag == Drag.Paint)
        {
            if (_painted.Count > 0) Painted?.Invoke(_painted.ToList());
            _painted.Clear();
        }
        else if (drag == Drag.Press)
        {
            // Клик без движения: Ctrl переключает, Shift добавляет, иначе выделяется только этот блок.
            if (_pressMods == ModifierKeys.None) _selected.Clear();
            if (_pressed != null)
            {
                if ((_pressMods & ModifierKeys.Control) != 0 && _selected.Contains(_pressed))
                    _selected.Remove(_pressed);
                else
                    _selected.Add(_pressed);
            }
            // Простой клик по пустому месту в редакторе останавливает превью (запуск превью — по Пробелу).
            if (_pressMods == ModifierKeys.None && _pressed == null)
                EmptyClicked?.Invoke();
        }
        else if (drag == Drag.Frame)
        {
            var world = new Rect(_worldStart, _worldNow);
            if (_pressMods == ModifierKeys.None) _selected.Clear();
            foreach (var b in _blocks)
            {
                if (!world.IntersectsWith(new Rect(b.X * Cell, b.Y * Cell, b.Width * Cell, b.Height * Cell))) continue;
                if ((_pressMods & ModifierKeys.Control) != 0 && _selected.Contains(b)) _selected.Remove(b);
                else _selected.Add(b);
            }
        }
        else if (_origin.Any(o => BlockRect.Of(o.Block) != o.Old))
        {
            GeometryChanged?.Invoke(_origin.ToList());
        }
        _origin.Clear();
        InvalidateVisual();
    }

    private void DrawEditing(DrawingContext dc, double ox, double oy)
    {
        foreach (var b in _selected)
            dc.DrawRectangle(null, SelectPen, ScreenRect(b, ox, oy));

        if (_drag == Drag.Frame)
            dc.DrawRectangle(FrameBrush, SelectPen, new Rect(
                new Point(_worldStart.X * _zoom + ox, _worldStart.Y * _zoom + oy),
                new Point(_worldNow.X * _zoom + ox, _worldNow.Y * _zoom + oy)));
    }

    private bool IsCovered(int index)
    {
        var a = _blocks[index];
        int aRight = a.X + a.Width, aBottom = a.Y + a.Height;
        for (int i = index + 1; i < _blocks.Count; i++)
        {
            var b = _blocks[i];
            if (a.X < b.X + b.Width && b.X < aRight && a.Y < b.Y + b.Height && b.Y < aBottom)
                return true;
        }
        return false;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        CancelDrag();
    }
}
