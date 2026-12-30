using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MuroPlayer.Audio;
using MuroPlayer.Model;

namespace MuroPlayer;

/// <summary>Меню карты и блока, буфер обмена, цвет и выравнивание.</summary>
public partial class MainWindow
{
    private static readonly (string Name, string Value)[] Palette =
    {
        ("По умолчанию", ""), ("Красный", "#8E2F2F"), ("Оранжевый", "#B5651D"), ("Жёлтый", "#D4B93C"),
        ("Зелёный", "#2F7A45"), ("Синий", "#2F5A8E"), ("Фиолетовый", "#5E3F8C"), ("Серый", "#6B7280"),
    };

    private List<SoundBlock> _clipboard = new(); // только внутри программы
    private string? _takenColor;
    private (int X, int Y)? _addAt;
    private bool _trimmingSilence;

    private void ShowMapMenu(SoundBlock? block, MapZone? zone, (int X, int Y) cell)
    {
        if (CurrentPage is not { } page) return;
        if (block != null && !Map.Selected.Contains(block)) Map.Select(new[] { block });
        else if (block == null && zone != null) Map.SelectZone(zone);

        var menu = new ContextMenu();
        MenuItem Item(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        void Line() => menu.Items.Add(new Separator());

        if (block == null && zone != null)
        {
            Item("Переименовать рамку…", () => RenameZone(page, zone));
            var zColors = new MenuItem { Header = "Цвет рамки" };
            foreach (var (name, value) in Palette)
            {
                var sub = new MenuItem { Header = name };
                sub.Click += (_, _) => ChangeZone(page, zone, () => zone.Color = value);
                zColors.Items.Add(sub);
            }
            menu.Items.Add(zColors);
            Item("Другой цвет рамки…", () =>
            {
                if (ColorWindow.Ask(this, zone.Color) is { } color) ChangeZone(page, zone, () => zone.Color = color);
            });
            Line();
            Item("Удалить рамку", () => DeleteZone(page, zone));
            menu.PlacementTarget = Map;
            menu.IsOpen = true;
            return;
        }

        if (block != null)
        {
            Item("Редактировать…", () => EditBlock(page, block));
            Item("Убрать тишину", () => TrimLeadingSilenceSelected(page));
            Item("Открыть в репетиции", () => OpenInRehearsal(block));
            Item("Показать файл", () => ShowFile(block));
            Line();
            Item("Копировать", CopySelected);
            Item("Вырезать", CutSelected);
        }
        Item("Вставить", () => Paste(cell), _clipboard.Count > 0);
        Item("Выделить всё", Map.SelectAll, page.Blocks.Count > 0);
        if (block != null)
        {
            Item("Удалить выделенные", DeleteSelected);
            Line();
            var colors = new MenuItem { Header = "Цвет" };
            foreach (var (name, value) in Palette)
            {
                var sub = new MenuItem { Header = name };
                sub.Click += (_, _) => Change(page, b => b.Color = value);
                colors.Items.Add(sub);
            }
            menu.Items.Add(colors);
            Item("Другой цвет…", () =>
            {
                if (ColorWindow.Ask(this, block.Color) is { } color) Change(page, b => b.Color = color);
            });
            Item("Взять цвет", () => _takenColor = block.Color);
            Item("Применить цвет", () => Change(page, b => b.Color = _takenColor!), _takenColor != null);
            Item("Единый размер", () =>
            {
                var (w, h) = (block.Width, block.Height);
                Change(page, b => (b.Width, b.Height) = (w, h));
            });
            var alignMenu = new MenuItem { Header = "Выровнять" };
            void AddAlign(string title, Action act)
            {
                var sub = new MenuItem { Header = title };
                sub.Click += (_, _) => act();
                alignMenu.Items.Add(sub);
            }
            AddAlign("Столбиком по левому краю", () => AlignSelectedColumnLeft(page));
            AddAlign("Столбиком по центру", () => AlignSelectedColumnCenter(page));
            AddAlign("Столбиком по правому краю", () => AlignSelectedColumnRight(page));
            alignMenu.Items.Add(new Separator());
            AddAlign("По ширине самого широкого", () => MatchSelectedMaxWidth(page));
            menu.Items.Add(alignMenu);
            Item("Поместить в рамку…", () => AddZoneWrappingSelection(page));
        }
        Line();
        Item("Добавить файлы…", () => AddAt(cell, () => AddFilesButton_Click(this, new RoutedEventArgs())));
        Item("Добавить папку…", () => AddAt(cell, () => AddFolderButton_Click(this, new RoutedEventArgs())));
        if (block == null)
        {
            Item("Добавить рамку…", () => AddZoneAt(page, cell));
            Item("К началу карты", () =>
            {
                Map.SetBlocks(page.Blocks, 0, 0, 1, page.Zones);
                OnMapViewChanged();
            });
            if (Map.HasPlayedMarks)
                Item("Сбросить отметки сыгранных", ResetPlayed);
            Item("Удалить все блоки", () => { Map.SelectAll(); DeleteSelected(); }, page.Blocks.Count > 0);
        }
        menu.PlacementTarget = Map;
        menu.IsOpen = true;
    }

    private void AddZoneAt(SoundPage page, (int X, int Y) cell)
    {
        string? title = InputDialog.Ask(this, "Новая рамка-зона", "Подпись рамки:", "Секция");
        if (title == null) return;
        var zone = new MapZone
        {
            Title = title.Trim(),
            X = Math.Max(0, cell.X),
            Y = Math.Max(0, cell.Y),
            Width = 20,
            Height = 12,
        };
        _history.AddZone(page, zone);
        MarkDirty();
        RefreshMapOnly();
        Map.SelectZone(zone);
        SetStatus($"Добавлена рамка «{zone.Title}» (Shift + тянуть заголовок двигает вместе с блоками)");
    }

    private void AddZoneWrappingSelection(SoundPage page)
    {
        if (Map.Selected.Count == 0)
        {
            AddZoneAt(page, (1, 1));
            return;
        }
        string? title = InputDialog.Ask(this, "Новая рамка-зона", "Подпись рамки:", "Секция");
        if (title == null) return;

        var selected = Map.Selected.ToList();
        int minX = selected.Min(b => b.X);
        int minY = selected.Min(b => b.Y);
        int maxX = selected.Max(b => b.X + b.Width);
        int maxY = selected.Max(b => b.Y + b.Height);

        // Сдвигаем выделенные блоки на 1 клетку вниз, чтобы верхний блок не был впритык к заголовку группы
        // (если блоки у самого верхнего края карты Y=0, сдвигаем на 2 клетки, чтобы заголовок не перекрыл блок).
        int shiftY = Math.Max(1, 2 - minY);
        var moved = new List<(SoundBlock Block, BlockRect Old)>(selected.Count);
        foreach (var b in selected)
        {
            moved.Add((b, BlockRect.Of(b)));
            b.Y += shiftY;
        }

        int zx = Math.Max(0, minX - 1);
        int zy = Math.Max(0, minY - 2);
        int zw = Math.Max(4, (maxX + 1) - zx);
        int zh = Math.Max(3, (maxY + shiftY + 1) - zy);

        var zone = new MapZone
        {
            Title = title.Trim(),
            X = zx,
            Y = zy,
            Width = zw,
            Height = zh,
        };
        _history.AddZone(page, zone, moved);
        MarkDirty();
        RefreshMapOnly();
        Map.SelectZone(zone);
        SetStatus($"Добавлена рамка «{zone.Title}» (Shift + тянуть заголовок двигает вместе с блоками)");
    }

    private void RenameZone(SoundPage page, MapZone zone)
    {
        string? title = InputDialog.Ask(this, "Подпись рамки", "Название секции:", zone.Title);
        if (title == null) return;
        ChangeZone(page, zone, () => zone.Title = title.Trim());
    }

    private void ChangeZone(SoundPage page, MapZone zone, Action apply)
    {
        _history.ChangeZone(page, zone, apply);
        MarkDirty();
        RefreshMapOnly();
    }

    private void DeleteZone(SoundPage page, MapZone zone)
    {
        _history.DeleteZone(page, zone);
        Map.SelectZone(null);
        MarkDirty();
        RefreshMapOnly();
        SetStatus($"Рамка «{zone.Title}» удалена (Ctrl+Z вернёт)");
    }

    private void AlignSelectedColumnLeft(SoundPage page)
    {
        if (Map.Selected.Count == 0) return;
        int x = Map.Selected.Min(b => b.X), y = Map.Selected.Min(b => b.Y);
        Change(page, b => { b.X = x; b.Y = y; y += b.Height + 1; });
    }

    private void AlignSelectedColumnCenter(SoundPage page)
    {
        if (Map.Selected.Count == 0) return;
        double center = (Map.Selected.Min(b => b.X) + Map.Selected.Max(b => b.X + b.Width)) * 0.5;
        int y = Map.Selected.Min(b => b.Y);
        Change(page, b => { b.X = Math.Max(0, (int)Math.Round(center - b.Width * 0.5)); b.Y = y; y += b.Height + 1; });
    }

    private void AlignSelectedColumnRight(SoundPage page)
    {
        if (Map.Selected.Count == 0) return;
        int right = Map.Selected.Max(b => b.X + b.Width), y = Map.Selected.Min(b => b.Y);
        Change(page, b => { b.X = Math.Max(0, right - b.Width); b.Y = y; y += b.Height + 1; });
    }

    private void MatchSelectedMaxWidth(SoundPage page)
    {
        if (Map.Selected.Count == 0) return;
        int maxW = Map.Selected.Max(b => b.Width);
        Change(page, b => b.Width = maxW);
    }

    private void AddAt((int X, int Y) cell, Action add)
    {
        _addAt = cell;
        try { add(); }
        finally { _addAt = null; }
    }

    /// <summary>Изменение выделенных блоков (сверху вниз) с возможностью отмены и повтора.</summary>
    private void Change(SoundPage page, Action<SoundBlock> change)
    {
        var blocks = Map.Selected.OrderBy(b => b.Y).ThenBy(b => b.X).ToList();
        if (blocks.Count == 0) return;
        _history.ChangeProperties(page, blocks, () => blocks.ForEach(change));
        MarkDirty();
        RefreshMapOnly();
    }

    private void CopySelected()
    {
        if (CurrentPage is not { } page || Map.Selected.Count == 0) return;
        // Порядок как на странице, чтобы перекрытия сохранились.
        _clipboard = page.Blocks.Where(b => Map.Selected.Contains(b)).Select(b => b.Clone()).ToList();
        SetStatus($"Скопировано звуков: {_clipboard.Count}");
    }

    private void CutSelected()
    {
        CopySelected();
        DeleteSelected();
    }

    private void Paste((int X, int Y) cell)
    {
        if (CurrentPage is not { } page || _clipboard.Count == 0) return;
        int left = _clipboard.Min(b => b.X), top = _clipboard.Min(b => b.Y);
        var copies = _clipboard.Select(b =>
        {
            var copy = b.Clone();
            copy.X += cell.X - left;
            copy.Y += cell.Y - top;
            return copy;
        }).ToList();
        page.Blocks.AddRange(copies);
        _history.Add(page, copies);
        MarkDirty();
        RefreshBlocks();
        Map.Select(copies);
    }

    private void DeleteSelected()
    {
        if (CurrentPage is not { } page) return;
        if (Map.Selected.Count == 0)
        {
            if (Map.SelectedZone is { } zone) DeleteZone(page, zone);
            return;
        }
        int count = Map.Selected.Count;
        _history.Delete(page, Map.Selected.ToList());
        MarkDirty();
        RefreshBlocks();
        SetStatus($"Удалено звуков: {count} (Ctrl+Z вернёт)");
    }

    private async void TrimLeadingSilenceSelected(SoundPage page)
    {
        if (_trimmingSilence) return;
        var blocks = Map.Selected.ToList();
        if (blocks.Count == 0) return;

        _trimmingSilence = true;
        SetStatus(blocks.Count == 1
            ? $"Поиск тишины: «{blocks[0].Name}»…"
            : $"Поиск тишины ({blocks.Count} блоков)…");
        try
        {
            var results = await Task.Run(() =>
                blocks.Select(b => (Block: b, Result: LoudnessAnalyzer.DetectLeadingSilence(b.FilePath))).ToList());

            var updates = new List<(SoundBlock Block, int NewStartMs)>();
            int skipped = 0;
            foreach (var (b, res) in results)
            {
                if (!page.Blocks.Contains(b)) continue;
                if (!res.Opened || res.IsAllSilent || (b.EndMs > 0 && res.SilenceMs >= b.EndMs))
                {
                    skipped++;
                    continue;
                }
                if (b.StartMs != res.SilenceMs)
                    updates.Add((b, res.SilenceMs));
            }

            if (updates.Count > 0)
            {
                _history.ChangeStartMs(page, updates);
                MarkDirty();
                if (CurrentPage == page) RefreshBlocks();
            }

            if (results.Count == 1)
            {
                var (b, res) = results[0];
                if (!res.Opened)
                    SetStatus($"«{b.Name}»: {res.Error ?? "не удалось проанализировать"}");
                else if (res.IsAllSilent)
                    SetStatus($"«{b.Name}»: весь файл тише −45 dBFS");
                else if (b.EndMs > 0 && res.SilenceMs >= b.EndMs)
                    SetStatus($"«{b.Name}»: тишина {res.SilenceMs} мс ≥ конца ({b.EndMs} мс)");
                else if (res.SilenceMs > 0)
                    SetStatus($"«{b.Name}»: начало {res.SilenceMs} мс (Ctrl+Z вернёт)");
                else
                    SetStatus($"«{b.Name}»: тишины в начале нет");
            }
            else
            {
                SetStatus($"Убрана тишина: обновлено {updates.Count} из {blocks.Count}"
                    + (skipped > 0 ? $", пропущено {skipped}" : "")
                    + (updates.Count > 0 ? " (Ctrl+Z вернёт)" : ""));
            }
        }
        finally
        {
            _trimmingSilence = false;
        }
    }

    private bool OpenInRehearsal(SoundBlock block)
    {
        if (!File.Exists(block.FilePath))
        {
            UiSounds.Play(UiSoundKind.Error);
            SetStatus("Файл не найден: " + block.FilePath);
            return false;
        }
        RehearsalButton_Click(this, new RoutedEventArgs());
        _rehearsal?.OpenBlock(block.FilePath, block.StartMs, block.EndMs);
        SetStatus($"Открыт в репетиции: «{block.Name}»");
        return true;
    }

    private void ShowFile(SoundBlock block)
    {
        try
        {
            if (File.Exists(block.FilePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{block.FilePath}\"") { UseShellExecute = true });
            else
                SetStatus("Файл не найден: " + block.FilePath);
        }
        catch (Exception ex)
        {
            ShowError("Не удалось открыть папку", ex);
        }
    }

    /// <summary>Ctrl+A, C, X, V в редакторе.</summary>
    private bool EditShortcut(Key key)
    {
        if (Map.IsDragging) return false;
        switch (key)
        {
            case Key.A: Map.SelectAll(); return true;
            case Key.C: CopySelected(); return true;
            case Key.X: CutSelected(); return true;
            case Key.V: Paste(Map.CellAt(Map.IsMouseOver ? Mouse.GetPosition(Map) : new Point(40, 40))); return true;
            default: return false;
        }
    }
}
