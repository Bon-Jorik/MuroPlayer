using MuroPlayer.Model;

namespace MuroPlayer.Audio;

/// <summary>Дополнительный или цикличный поток: несколько звуков сразу, у каждого свой плеер.</summary>
public sealed class MultiStream
{
    private readonly List<(SoundBlock Block, IPlayable Player)> _items = new();

    public MultiStream(StreamKind kind) => Kind = kind;

    public StreamKind Kind { get; }
    public float Volume { get; private set; } = 0.5f;
    public bool IsMuted { get; private set; }
    public bool Normalize { get; private set; }
    public double TargetLufs { get; private set; } = LoudnessAnalyzer.DefaultTargetLufs;
    public double Speed { get; private set; } = 1.0;
    public int DefaultFadeInMs { get; set; }
    public int DefaultFadeOutMs { get; set; } = 500;
    public int Count => _items.Count;
    /// <summary>Настройка плеера перед запуском (эффекты потока).</summary>
    public Action<IPlayable>? Prepare { get; set; }
    public IEnumerable<IPlayable> Players => _items.Select(i => i.Player);

    private int FadeIn(SoundBlock b) => Math.Max(0, b.FadeInMs ?? DefaultFadeInMs);
    private int FadeOut(SoundBlock b) => Math.Max(0, b.FadeOutMs ?? DefaultFadeOutMs);

    public bool Contains(SoundBlock block) => _items.Any(i => i.Block.Id == block.Id);

    private float GainFor(SoundBlock block)
    {
        float manual = (float)Math.Clamp(block.Volume, 0.0, 2.0);
        float norm = Normalize ? LoudnessAnalyzer.ComputeGain(block.LoudnessLufs, block.PeakLevel, TargetLufs) : 1f;
        return Math.Clamp(manual * norm, 0f, 4f);
    }

    /// <summary>Уже играющий блок запускается сначала (open не вызывается).</summary>
    public void Play(SoundBlock block, Func<IPlayable> open)
    {
        int index = _items.FindIndex(i => i.Block.Id == block.Id);
        IPlayable player;
        if (index >= 0)
        {
            player = _items[index].Player;
            _items[index] = (block, player);
            player.HardStop();
        }
        else
        {
            player = open();
            _items.Add((block, player));
        }
        player.Loop = Kind == StreamKind.Loop;
        player.Gain = GainFor(block);
        player.Volume = IsMuted ? 0f : Volume;
        player.Speed = Speed;
        Prepare?.Invoke(player);
        player.Play(FadeIn(block));
    }

    /// <summary>Остановить один блок или весь поток (при block == null) с фейдом.</summary>
    public void Stop(SoundBlock? block = null)
    {
        foreach (var (b, player) in _items)
        {
            if (block != null && b.Id != block.Id) continue;
            if (!player.IsFadingOut) player.Stop(FadeOut(b));
        }
    }

    /// <summary>Пауза или продолжение: одного блока, а при block == null всего потока.</summary>
    public void TogglePause(SoundBlock? block, bool withFade)
    {
        var targets = _items.Where(i => block == null || i.Block.Id == block.Id).ToList();
        // Если хоть что-то звучит, ставим на паузу, иначе продолжаем.
        bool pause = targets.Any(i => i.Player.IsPlaying && !i.Player.IsPausing && !(withFade && i.Player.IsFadingOut));
        foreach (var (b, player) in targets)
        {
            bool paused = player.IsPaused || player.IsPausing;
            if (pause)
            {
                if (player.IsPlaying && !(withFade && (player.IsFadingOut || player.IsPausing)))
                    player.Pause(withFade ? FadeOut(b) : 0);
            }
            else if (paused)
                player.Play(withFade ? FadeIn(b) : 0);
        }
    }

    public void SetVolume(float volume)
    {
        Volume = (float)Math.Round(Math.Clamp(volume, 0f, 1f), 2);
        float eff = IsMuted ? 0f : Volume;
        foreach (var i in _items) i.Player.Volume = eff;
    }

    public void SetMuted(bool muted)
    {
        if (IsMuted == muted) return;
        IsMuted = muted;
        float eff = IsMuted ? 0f : Volume;
        foreach (var i in _items) i.Player.Volume = eff;
    }

    public void SetNormalization(bool enabled, double targetLufs)
    {
        Normalize = enabled;
        TargetLufs = Math.Clamp(targetLufs, LoudnessAnalyzer.MinTargetLufs, LoudnessAnalyzer.MaxTargetLufs);
        RefreshGains();
    }

    public void RefreshGains()
    {
        foreach (var (block, player) in _items)
            player.Gain = GainFor(block);
    }

    public void SetSpeed(double speed)
    {
        Speed = Math.Round(Math.Clamp(speed, 0.5, 1.5), 2);
        foreach (var i in _items) i.Player.Speed = Speed;
    }

    public void Update()
    {
        foreach (var i in _items) i.Player.Update();
        Remove(i => !i.Player.IsBusy && !i.Player.IsPaused);
    }

    public void HardStopAll()
    {
        foreach (var i in _items) i.Player.HardStop();
        Remove(_ => true);
    }

    private void Remove(Predicate<(SoundBlock Block, IPlayable Player)> match)
    {
        foreach (var i in _items.Where(i => match(i))) (i.Player as IDisposable)?.Dispose();
        _items.RemoveAll(match);
    }

    public IEnumerable<PlayingInfo> Snapshot() =>
        _items.Select(i => MainStream.Describe(i.Block, i.Player) with { Kind = Kind });
}
