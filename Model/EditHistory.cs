namespace MuroPlayer.Model;

public readonly record struct BlockRect(int X, int Y, int Width, int Height)
{
    public static BlockRect Of(SoundBlock b) => new(b.X, b.Y, b.Width, b.Height);
    public static BlockRect Of(MapZone z) => new(z.X, z.Y, z.Width, z.Height);
    public void ApplyTo(SoundBlock b) => (b.X, b.Y, b.Width, b.Height) = (X, Y, Width, Height);
    public void ApplyTo(MapZone z) => (z.X, z.Y, z.Width, z.Height) = (X, Y, Width, Height);
}

/// <summary>Отмена и повтор (Undo/Redo) правок блоков, отдельно по страницам, с ограничением глубины.</summary>
public sealed class EditHistory
{
    public const int DefaultMaxDepth = 100;

    private readonly record struct Entry(Action Undo, Action Redo);

    private readonly int _maxDepth;
    private readonly Dictionary<SoundPage, LinkedList<Entry>> _undo = new();
    private readonly Dictionary<SoundPage, Stack<Entry>> _redo = new();

    public EditHistory(int maxDepth = DefaultMaxDepth)
    {
        _maxDepth = Math.Max(1, maxDepth);
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }

    public void RemovePage(SoundPage page)
    {
        _undo.Remove(page);
        _redo.Remove(page);
    }

    public bool CanUndo(SoundPage page) => _undo.TryGetValue(page, out var list) && list.Count > 0;
    public bool CanRedo(SoundPage page) => _redo.TryGetValue(page, out var stack) && stack.Count > 0;

    private void Push(SoundPage page, Action undo, Action redo)
    {
        if (!_undo.TryGetValue(page, out var list))
            _undo[page] = list = new LinkedList<Entry>();
        list.AddLast(new Entry(undo, redo));
        while (list.Count > _maxDepth)
            list.RemoveFirst();
        if (_redo.TryGetValue(page, out var redoStack))
            redoStack.Clear();
    }

    public void Geometry(SoundPage page, IReadOnlyList<(SoundBlock Block, BlockRect Old)> changed)
    {
        var oldOrder = page.Blocks.ToList();
        var items = changed.Select(c => (c.Block, c.Old, New: BlockRect.Of(c.Block))).ToList();
        Raise(page, items.Select(c => c.Block));
        var newOrder = page.Blocks.ToList();
        Push(page,
            undo: () =>
            {
                foreach (var (block, old, _) in items) old.ApplyTo(block);
                Restore(page, oldOrder);
            },
            redo: () =>
            {
                foreach (var (block, _, next) in items) next.ApplyTo(block);
                Restore(page, newOrder);
            });
    }

    /// <summary>Изменённые блоки поднимаются наверх (конец списка), сохраняя порядок между собой.</summary>
    public static void Raise(SoundPage page, IEnumerable<SoundBlock> blocks)
    {
        var set = blocks.ToHashSet();
        var top = page.Blocks.Where(set.Contains).ToList();
        page.Blocks.RemoveAll(set.Contains);
        page.Blocks.AddRange(top);
    }

    private static void Restore(SoundPage page, List<SoundBlock> order)
    {
        var sorted = page.Blocks.OrderBy(b => order.IndexOf(b) is var i && i < 0 ? int.MaxValue : i).ToList();
        page.Blocks.Clear();
        page.Blocks.AddRange(sorted);
    }

    public void Colors(SoundPage page, IReadOnlyList<(SoundBlock Block, string Color)> old)
    {
        var items = old.Select(c => (c.Block, Old: c.Color, New: c.Block.Color)).ToList();
        Push(page,
            undo: () => { foreach (var (block, color, _) in items) block.Color = color; },
            redo: () => { foreach (var (block, _, color) in items) block.Color = color; });
    }

    /// <summary>Удаляет блоки и запоминает их места в списке (порядок = кто сверху).</summary>
    public void Delete(SoundPage page, IEnumerable<SoundBlock> blocks)
    {
        var removed = blocks.Select(b => (Index: page.Blocks.IndexOf(b), Block: b))
            .Where(r => r.Index >= 0).OrderBy(r => r.Index).ToList();
        if (removed.Count == 0) return;
        foreach (var r in removed) page.Blocks.Remove(r.Block);
        Push(page,
            undo: () =>
            {
                foreach (var r in removed) page.Blocks.Insert(Math.Min(r.Index, page.Blocks.Count), r.Block);
            },
            redo: () =>
            {
                foreach (var r in removed) page.Blocks.Remove(r.Block);
            });
    }

    /// <summary>Блоки добавлены: отмена убирает их, повтор возвращает.</summary>
    public void Add(SoundPage page, IReadOnlyList<SoundBlock> added)
    {
        var copy = added.ToList();
        if (copy.Count == 0) return;
        Push(page,
            undo: () => { foreach (var block in copy) page.Blocks.Remove(block); },
            redo: () => { foreach (var block in copy) if (!page.Blocks.Contains(block)) page.Blocks.Add(block); });
    }

    /// <summary>Выполняет изменение свойств набора блоков и записывает действие в историю.</summary>
    public void ChangeProperties(SoundPage page, IReadOnlyList<SoundBlock> blocks, Action apply)
    {
        var oldOrder = page.Blocks.ToList();
        var old = blocks.Select(b => (Block: b, Rect: BlockRect.Of(b), b.Color, b.Name)).ToList();
        apply();
        var after = blocks.Select(b => (Block: b, Rect: BlockRect.Of(b), b.Color, b.Name)).ToList();
        if (!old.Select(o => o.Rect).SequenceEqual(after.Select(a => a.Rect)))
            Raise(page, blocks);
        var newOrder = page.Blocks.ToList();

        Push(page,
            undo: () =>
            {
                foreach (var o in old)
                {
                    o.Rect.ApplyTo(o.Block);
                    (o.Block.Color, o.Block.Name) = (o.Color, o.Name);
                }
                Restore(page, oldOrder);
            },
            redo: () =>
            {
                foreach (var a in after)
                {
                    a.Rect.ApplyTo(a.Block);
                    (a.Block.Color, a.Block.Name) = (a.Color, a.Name);
                }
                Restore(page, newOrder);
            });
    }

    /// <summary>Выполняет изменение параметров одного блока (окно блока, метки из репетиции).</summary>
    public void ChangeBlock(SoundPage page, SoundBlock b, Action apply)
    {
        var old = (b.Name, b.FilePath, b.Volume, b.StartMs, b.EndMs, b.FadeInMs, b.FadeOutMs);
        apply();
        var next = (b.Name, b.FilePath, b.Volume, b.StartMs, b.EndMs, b.FadeInMs, b.FadeOutMs);
        Push(page,
            undo: () => (b.Name, b.FilePath, b.Volume, b.StartMs, b.EndMs, b.FadeInMs, b.FadeOutMs) = old,
            redo: () => (b.Name, b.FilePath, b.Volume, b.StartMs, b.EndMs, b.FadeInMs, b.FadeOutMs) = next);
    }

    /// <summary>Атомарно обновляет StartMs у набора блоков (например, при удалении тишины в начале).</summary>
    public void ChangeStartMs(SoundPage page, IReadOnlyList<(SoundBlock Block, int NewStartMs)> updates)
    {
        var items = updates.Select(u => (u.Block, Old: u.Block.StartMs, Next: u.NewStartMs)).ToList();
        if (items.Count == 0) return;
        foreach (var (block, _, next) in items)
        {
            block.StartMs = next;
            block.InvalidateLoudness();
        }
        Push(page,
            undo: () =>
            {
                foreach (var (block, old, _) in items)
                {
                    block.StartMs = old;
                    block.InvalidateLoudness();
                }
            },
            redo: () =>
            {
                foreach (var (block, _, next) in items)
                {
                    block.StartMs = next;
                    block.InvalidateLoudness();
                }
            });
    }

    // ---------- рамки-зоны (MapZone) ----------

    public void AddZone(SoundPage page, MapZone zone, IReadOnlyList<(SoundBlock Block, BlockRect Old)>? movedBlocks = null)
    {
        if (!page.Zones.Contains(zone)) page.Zones.Add(zone);
        var items = movedBlocks is { Count: > 0 }
            ? movedBlocks.Select(m => (m.Block, m.Old, Next: BlockRect.Of(m.Block))).ToList()
            : null;
        Push(page,
            undo: () =>
            {
                page.Zones.Remove(zone);
                if (items != null)
                    foreach (var (block, old, _) in items) old.ApplyTo(block);
            },
            redo: () =>
            {
                if (!page.Zones.Contains(zone)) page.Zones.Add(zone);
                if (items != null)
                    foreach (var (block, _, next) in items) next.ApplyTo(block);
            });
    }

    public void DeleteZone(SoundPage page, MapZone zone)
    {
        int index = page.Zones.IndexOf(zone);
        if (index < 0) return;
        page.Zones.RemoveAt(index);
        Push(page,
            undo: () => page.Zones.Insert(Math.Min(index, page.Zones.Count), zone),
            redo: () => page.Zones.Remove(zone));
    }

    public void ChangeZone(SoundPage page, MapZone zone, Action apply)
    {
        var old = (zone.Title, zone.Color, Rect: BlockRect.Of(zone));
        apply();
        var next = (zone.Title, zone.Color, Rect: BlockRect.Of(zone));
        Push(page,
            undo: () => { zone.Title = old.Title; zone.Color = old.Color; old.Rect.ApplyTo(zone); },
            redo: () => { zone.Title = next.Title; zone.Color = next.Color; next.Rect.ApplyTo(zone); });
    }

    public void ZoneGeometry(SoundPage page, MapZone zone, BlockRect oldZone, IReadOnlyList<(SoundBlock Block, BlockRect Old)> movedBlocks)
    {
        var nextZone = BlockRect.Of(zone);
        var items = movedBlocks.Select(m => (m.Block, m.Old, Next: BlockRect.Of(m.Block))).ToList();
        Push(page,
            undo: () =>
            {
                oldZone.ApplyTo(zone);
                foreach (var (block, old, _) in items) old.ApplyTo(block);
            },
            redo: () =>
            {
                nextZone.ApplyTo(zone);
                foreach (var (block, _, next) in items) next.ApplyTo(block);
            });
    }

    public bool Undo(SoundPage page)
    {
        if (!_undo.TryGetValue(page, out var list) || list.Count == 0) return false;
        var entry = list.Last!.Value;
        list.RemoveLast();
        entry.Undo();
        if (!_redo.TryGetValue(page, out var redoStack))
            _redo[page] = redoStack = new Stack<Entry>();
        redoStack.Push(entry);
        return true;
    }

    public bool Redo(SoundPage page)
    {
        if (!_redo.TryGetValue(page, out var stack) || stack.Count == 0) return false;
        var entry = stack.Pop();
        entry.Redo();
        if (!_undo.TryGetValue(page, out var list))
            _undo[page] = list = new LinkedList<Entry>();
        list.AddLast(entry);
        while (list.Count > _maxDepth)
            list.RemoveFirst();
        return true;
    }
}
