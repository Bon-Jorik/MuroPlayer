using MuroPlayer.Model;

namespace MuroPlayer.Audio;

/// <summary>
/// Основной поток: одновременно играет один звук. Новый звук заменяет предыдущий:
/// сразу (по умолчанию) или с затуханием предыдущего (галочка «Кроссфейд»).
/// Ведёт громкость и скорость потока, паузу, остановку с фейдом.
/// </summary>
public sealed class MainStream
{
    private IPlayable? _current;
    private SoundBlock? _currentBlock;
    private readonly List<(SoundBlock Block, IPlayable Player)> _fading = new();

    /// <summary>Настройка плеера перед запуском (эффекты потока).</summary>
    public Action<IPlayable>? Prepare { get; set; }
    public IEnumerable<IPlayable> Players => _fading.Select(f => f.Player).Concat(_current == null ? [] : new[] { _current });
    public int ActiveCount => (_current != null ? 1 : 0) + _fading.Count;
    public float Volume { get; private set; } = 0.5f;
    public bool IsMuted { get; private set; }
    public bool Normalize { get; private set; }
    public double TargetLufs { get; private set; } = LoudnessAnalyzer.DefaultTargetLufs;
    public double Speed { get; private set; } = 1.0;
    public bool Crossfade { get; set; }
    public int DefaultFadeInMs { get; set; }
    public int DefaultFadeOutMs { get; set; } = 500;

    public SoundBlock? CurrentBlock => _current != null ? _currentBlock : null;
    public IPlayable? Current => _current;
    public bool IsPlaying => _current?.IsPlaying == true;
    /// <summary>На паузе или уже затухает перед ней.</summary>
    public bool IsPaused => _current != null && (_current.IsPaused || _current.IsPausing);

    public int FadeInFor(SoundBlock block) => Math.Max(0, block.FadeInMs ?? DefaultFadeInMs);
    public int FadeOutFor(SoundBlock block) => Math.Max(0, block.FadeOutMs ?? DefaultFadeOutMs);

    private float GainFor(SoundBlock block)
    {
        float manual = (float)Math.Clamp(block.Volume, 0.0, 2.0);
        float norm = Normalize ? LoudnessAnalyzer.ComputeGain(block.LoudnessLufs, block.PeakLevel, TargetLufs) : 1f;
        return Math.Clamp(manual * norm, 0f, 4f);
    }

    public void Play(SoundBlock block, IPlayable player)
    {
        // Звук, который сейчас затухает, снова запускают: убираем из затухающих и запускаем с начала.
        if (_fading.RemoveAll(f => ReferenceEquals(f.Player, player)) > 0)
            player.HardStop();

        if (_current != null)
        {
            if (ReferenceEquals(_current, player))
            {
                player.HardStop(); // повторный запуск того же звука: с начала
            }
            else if (Crossfade && _current.IsPlaying && _currentBlock != null)
            {
                _current.Stop(FadeOutFor(_currentBlock));
                if (_current.IsBusy)
                    _fading.Add((_currentBlock, _current));
            }
            else
            {
                _current.HardStop();
            }
        }

        _current = player;
        _currentBlock = block;
        player.Gain = GainFor(block);
        player.Volume = IsMuted ? 0f : Volume;
        player.Speed = Speed;
        Prepare?.Invoke(player);
        player.Play(FadeInFor(block));
    }

    /// <summary>Остановка текущего звука с его фейдом (или фейдом по умолчанию).</summary>
    public void Stop()
    {
        if (_current == null || _currentBlock == null) return;
        if (_current.IsFadingOut) return;
        _current.Stop(FadeOutFor(_currentBlock));
    }

    /// <summary>Мгновенно остановить всё в основном потоке, без фейда.</summary>
    public void HardStopAll()
    {
        _current?.HardStop();
        foreach (var f in _fading)
            f.Player.HardStop();
        _fading.Clear();
        _current = null;
        _currentBlock = null;
    }

    /// <summary>
    /// Пауза или продолжение. withFade: с фейдами блока (Пробел), иначе мгновенно (правая кнопка мыши).
    /// Пока идёт затухание на паузу: с фейдом возвращает звук, мгновенно ставит паузу сразу.
    /// Затухание перед остановкой пауза с фейдом не прерывает.
    /// </summary>
    public void TogglePause(bool withFade)
    {
        if (_current == null || _currentBlock == null) return;

        if (_current.IsPaused || (_current.IsPausing && withFade))
            _current.Play(withFade ? FadeInFor(_currentBlock) : 0);
        else if (_current.IsPlaying && !(withFade && _current.IsFadingOut))
            _current.Pause(withFade ? FadeOutFor(_currentBlock) : 0);
    }

    public void SetVolume(float volume)
    {
        Volume = Math.Clamp(volume, 0f, 1f);
        if (_current != null) _current.Volume = IsMuted ? 0f : Volume;
        if (!IsMuted && Volume <= 0f)
        {
            foreach (var f in _fading)
                f.Player.HardStop();
            _fading.Clear();
        }
    }

    public void SetMuted(bool muted)
    {
        if (IsMuted == muted) return;
        IsMuted = muted;
        float eff = IsMuted ? 0f : Volume;
        if (_current != null) _current.Volume = eff;
        if (IsMuted)
        {
            foreach (var f in _fading)
                f.Player.Volume = 0f;
        }
    }

    public void AdjustVolume(float delta) => SetVolume((float)Math.Round(Volume + delta, 2));

    public void SetNormalization(bool enabled, double targetLufs)
    {
        Normalize = enabled;
        TargetLufs = Math.Clamp(targetLufs, LoudnessAnalyzer.MinTargetLufs, LoudnessAnalyzer.MaxTargetLufs);
        RefreshGains();
    }

    public void RefreshGains()
    {
        if (_current != null && _currentBlock != null)
            _current.Gain = GainFor(_currentBlock);
    }

    public void SetSpeed(double speed)
    {
        Speed = Math.Round(Math.Clamp(speed, 0.5, 1.5), 2);
        if (_current != null) _current.Speed = Speed;
    }

    public void AdjustSpeed(double delta) => SetSpeed(Speed + delta);

    /// <summary>Вызывать часто (каждые 10 мс): завершение фейдов, конец звука.</summary>
    public void Update()
    {
        _current?.Update();
        foreach (var f in _fading)
            f.Player.Update();
        _fading.RemoveAll(f => !f.Player.IsBusy);

        if (_current != null && !_current.IsBusy && !_current.IsPaused)
        {
            _current = null;
            _currentBlock = null;
        }
    }

    public IReadOnlyList<PlayingInfo> Snapshot()
    {
        if (_current == null && _fading.Count == 0)
            return Array.Empty<PlayingInfo>();

        var list = new List<PlayingInfo>(1 + _fading.Count);
        if (_current != null && _currentBlock != null)
            list.Add(Describe(_currentBlock, _current));
        foreach (var f in _fading)
            list.Add(Describe(f.Block, f.Player));
        return list;
    }

    internal static PlayingInfo Describe(SoundBlock block, IPlayable player)
    {
        double start = player.StartPosition;
        double end = player.EndPosition > 0
            ? (player.Length > 0 ? Math.Min(player.EndPosition, player.Length) : player.EndPosition)
            : player.Length;
        double length = Math.Max(0, end - start);
        double position = Math.Clamp(player.Position - start, 0, length);
        return new PlayingInfo(block.Id, position, length, player.IsFadingOut, player.IsPaused || player.IsPausing);
    }
}
