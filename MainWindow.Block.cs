using System.Windows;
using MuroPlayer.Model;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Окно блока, прослушивание в редакторе, метки из репетиции.</summary>
public partial class MainWindow
{
    private readonly EditorPreview _preview = new();

    private void EditBlock(SoundPage page, SoundBlock block)
    {
        _preview.Stop();
        if (!BlockWindow.Ask(this, block, _preview, AppSettings.Current.MainFadeInMs, out var apply)) return;
        string oldPath = block.FilePath;
        int oldStart = block.StartMs, oldEnd = block.EndMs;
        _history.ChangeBlock(page, block, apply);
        if (!SamePath(oldPath, block.FilePath) || oldStart != block.StartMs || oldEnd != block.EndMs)
            block.InvalidateLoudness();
        MarkDirty();
        RefreshBlocks();
    }

    private bool HasAnyPlayback =>
        _main.ActiveCount > 0 || _extra.Count > 0 || _loop.Count > 0 || _preview.IsPlaying;

    private void PreviewBlock(SoundBlock block)
    {
        // При запуске превью в редакторе останавливаем потоки плеера, чтобы звуки не накладывались.
        _main.HardStopAll();
        _extra.HardStopAll();
        _loop.HardStopAll();
        string? error = _preview.Play(block.FilePath, block.StartMs, block.EndMs,
            block.FadeInMs ?? AppSettings.Current.MainFadeInMs, blockVolume: block.Volume);
        if (error != null) SetStatus($"Не удалось запустить «{block.Name}»: {error}");
    }

    internal void TakeFromRehearsal(string? path, double seconds, bool isStart)
    {
        void Refuse(string text) => AppDialog.Show(_rehearsal ?? (Window)this, text, "Метка блока", MessageBoxButton.OK, MessageBoxImage.Information);

        if (!_editMode || CurrentPage is not { } page || Map.Selected.Count != 1)
        {
            Refuse("Включите режим редактирования и выделите на карте один блок.");
            return;
        }
        var block = Map.Selected.First();
        if (!string.Equals(block.FilePath, path, StringComparison.OrdinalIgnoreCase))
        {
            Refuse($"В репетиции открыт другой файл, не тот, что у блока «{block.Name}».");
            return;
        }
        int ms = (int)Math.Round(seconds * 1000);
        if (isStart ? block.EndMs > 0 && ms >= block.EndMs : ms <= block.StartMs)
        {
            Refuse("Конец должен быть позже начала.");
            return;
        }
        _history.ChangeBlock(page, block, () =>
        {
            if (isStart) block.StartMs = ms;
            else block.EndMs = ms;
            block.InvalidateLoudness();
        });
        MarkDirty();
        RefreshBlocks();
        SetStatus($"«{block.Name}»: {(isStart ? "начало" : "конец")} {ms} мс");
    }
}
