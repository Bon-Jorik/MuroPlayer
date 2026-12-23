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

    private void ShowMapMenu(SoundBlock? block, (int X, int Y) cell)
    {
        if (CurrentPage is not { } page) return;
        if (block != null && !Map.Selected.Contains(block)) Map.Select(new[] { block });

        var menu = new ContextMenu();
        MenuItem Item(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        void Line() => menu.Items.Add(new Separator());

        if (block != null)
        {
            Item("Редактировать…", () => EditBlock(page, block));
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
            Item("Выровнять столбиком", () => AlignSelectedColumn(page));
        }
        Line();
        Item("Добавить файлы…", () => AddAt(cell, () => AddFilesButton_Click(this, new RoutedEventArgs())));
        Item("Добавить папку…", () => AddAt(cell, () => AddFolderButton_Click(this, new RoutedEventArgs())));
        if (block == null)
        {
            Item("К началу карты", () =>
            {
                Map.SetBlocks(page.Blocks, 0, 0, 1);
                OnMapViewChanged();
            });
            if (Map.HasPlayedMarks)
                Item("Сбросить отметки сыгранных", ResetPlayed);
            Item("Удалить все блоки", () => { Map.SelectAll(); DeleteSelected(); }, page.Blocks.Count > 0);
        }
        menu.PlacementTarget = Map;
        menu.IsOpen = true;
    }

    private void AlignSelectedColumn(SoundPage page)
    {
        if (Map.Selected.Count == 0) return;
        int x = Map.Selected.Min(b => b.X), y = Map.Selected.Min(b => b.Y);
        Change(page, b => { b.X = x; b.Y = y; y += b.Height + 1; });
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
        if (CurrentPage is not { } page || Map.Selected.Count == 0) return;
        int count = Map.Selected.Count;
        _history.Delete(page, Map.Selected.ToList());
        MarkDirty();
        RefreshBlocks();
        SetStatus($"Удалено звуков: {count} (Ctrl+Z вернёт)");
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
