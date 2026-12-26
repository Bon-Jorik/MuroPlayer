using System.Windows.Input;
using MuroPlayer.Audio;
using MuroPlayer.Model;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Дополнительный (Shift) и цикличный (Ctrl) потоки.</summary>
public partial class MainWindow
{
    private readonly MultiStream _extra = new(StreamKind.Extra);
    private readonly MultiStream _loop = new(StreamKind.Loop);
    private bool _extraPitch, _loopPitch;

    private MultiStream? StreamFor(ModifierKeys mods) =>
        mods == ModifierKeys.Shift ? _extra : mods == ModifierKeys.Control ? _loop : null;

    private void ApplyStreamSettings()
    {
        var s = AppSettings.Current;
        (_extra.DefaultFadeInMs, _extra.DefaultFadeOutMs, _extraPitch) = (s.ExtraFadeInMs, s.ExtraFadeOutMs, s.ExtraPreservePitch);
        (_loop.DefaultFadeInMs, _loop.DefaultFadeOutMs, _loopPitch) = (s.LoopFadeInMs, s.LoopFadeOutMs, s.LoopPreservePitch);
        _extra.SetVolume((float)s.ExtraVolume);
        _loop.SetVolume((float)s.LoopVolume);
        _extra.SetNormalization(s.ExtraNormalize, s.NormalizeTargetLufs);
        _loop.SetNormalization(s.LoopNormalize, s.NormalizeTargetLufs);
    }

    private void PlayIn(MultiStream stream, SoundBlock block)
    {
        int busy = _extra.Count + _loop.Count + _main.ActiveCount;
        if (!stream.Contains(block) && busy >= AppSettings.Current.MaxStreams)
        {
            SetStatus($"Достигнут лимит одновременных звуков: {AppSettings.Current.MaxStreams}");
            return;
        }
        try
        {
            bool prescan = block.StartMs > 0 || block.EndMs > 0;
            stream.Play(block, () =>
            {
                bool pitch = stream == _extra ? _extraPitch : _loopPitch;
                var player = FilePlayer.Open(block.FilePath, _cache.Device, pitch, stream.Speed, stream.Volume, prescan: prescan);
                player.ConfigureRange(block.StartMs / 1000.0, block.EndMs / 1000.0);
                player.Position = player.StartPosition;
                return player;
            });
            RecordStreamStart(block.Id, stream == _extra ? StreamKind.Extra : StreamKind.Loop);
            Map.MarkPlayed(block.Id);
        }
        catch (Exception ex)
        {
            UiSounds.Play(UiSoundKind.Error);
            SetStatus($"Не удалось запустить «{block.Name}»: {ex.Message}");
        }
    }

    /// <summary>Пробел, Esc и стрелки для трёх потоков.</summary>
    private bool PlayerKey(Key key, ModifierKeys mods, bool repeat)
    {
        if (mods == ModifierKeys.None && key == Key.Escape)
        {
            StopEverything();
            SetStatus("Остановлено мгновенно");
            return true;
        }
        var stream = StreamFor(mods);
        if (mods != ModifierKeys.None && stream == null) return false;
        var s = AppSettings.Current;
        switch (key)
        {
            case Key.Space:
                if (repeat) return true;
                if (stream == null) _main.TogglePause(withFade: true);
                else stream.TogglePause(null, withFade: true);
                return true;
            case Key.Up:
            case Key.Down:
                float dv = key == Key.Up ? 0.05f : -0.05f;
                if (stream == null)
                {
                    _main.AdjustVolume(dv);
                    s.MainVolume = _main.Volume;
                    ShowVolumePopup("Основной", _main.Volume, ColorUtil.ParseOr(s.MainFrameColor, "#5FB36A"));
                    return true;
                }
                stream.SetVolume(stream.Volume + dv);
                if (stream == _extra)
                {
                    s.ExtraVolume = stream.Volume;
                    ShowVolumePopup("Доп.", stream.Volume, ColorUtil.ParseOr(s.ExtraFrameColor, "#4A90E2"));
                }
                else
                {
                    s.LoopVolume = stream.Volume;
                    ShowVolumePopup("Цикл", stream.Volume, ColorUtil.ParseOr(s.LoopFrameColor, "#9B6BDF"));
                }
                return true;
            case Key.Left:
            case Key.Right:
                double ds = key == Key.Right ? 0.01 : -0.01;
                if (stream == null)
                {
                    _main.AdjustSpeed(ds);
                    ShowSpeedPopup("Основной", _main.Speed, ColorUtil.ParseOr(s.MainFrameColor, "#5FB36A"));
                }
                else
                {
                    stream.SetSpeed(stream.Speed + ds);
                    if (stream == _extra)
                        ShowSpeedPopup("Доп.", stream.Speed, ColorUtil.ParseOr(s.ExtraFrameColor, "#4A90E2"));
                    else
                        ShowSpeedPopup("Цикл", stream.Speed, ColorUtil.ParseOr(s.LoopFrameColor, "#9B6BDF"));
                }
                return true;
            default:
                return false;
        }
    }

    private void StopEverything()
    {
        _main.HardStopAll();
        _extra.HardStopAll();
        _loop.HardStopAll();
        _preview.Stop();
    }
}
