using System.Windows.Threading;
using MuroPlayer.Audio;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Прослушивание в редакторе: один звук на устройстве редактора и репетиции.</summary>
public sealed class EditorPreview
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(20) };
    private FilePlayer? _player;
    private float _volume = (float)Math.Clamp(AppSettings.Current.EditorVolume, 0.0, 1.0);
    private bool _muted;

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp((float)Math.Round(value, 2), 0f, 1f);
            AppSettings.Current.EditorVolume = _volume;
            if (_player != null) _player.Volume = _muted ? 0f : _volume;
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            if (_muted == value) return;
            _muted = value;
            if (_player != null) _player.Volume = _muted ? 0f : _volume;
        }
    }

    public float PeakLevel() => _player?.PeakLevel() ?? 0f;

    public bool IsPlaying => _player?.IsPlaying == true;

    public EditorPreview() => _timer.Tick += (_, _) => _player?.Update();

    public void AdjustVolume(float delta) => Volume = _volume + delta;

    /// <summary>fromEndSeconds больше 0: играть только столько секунд перед концом. Возвращает ошибку или null.</summary>
    public string? Play(string path, int startMs, int endMs, int fadeInMs, double fromEndSeconds = 0, double blockVolume = 1.0)
    {
        Stop();
        string saved = AppSettings.Current.RehearsalDevice;
        if (saved == AppSettings.NoDevice)
            return "Устройство вывода редактора отключено (выбрано «Не используется»).";

        var devices = AudioEngine.GetOutputDevices();
        var device = devices.FirstOrDefault(d => d.Name == saved)
                     ?? devices.FirstOrDefault(d => d.IsDefault);
        if (device == null) return "Не найдено устройство вывода редактора.";
        try
        {
            _player = FilePlayer.Open(path, device.Index, false, 1.0, _muted ? 0f : _volume);
            _player.Gain = (float)Math.Clamp(blockVolume, 0.0, 2.0);
            double start = startMs / 1000.0, end = endMs / 1000.0;
            if (fromEndSeconds > 0) start = Math.Max(start, (end > 0 ? end : _player.Length) - fromEndSeconds);
            _player.ConfigureRange(start, end);
            _player.Position = _player.StartPosition;
            _player.Play(fadeInMs);
            _timer.Start();
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public void Stop()
    {
        _timer.Stop();
        _player?.Dispose();
        _player = null;
    }
}
