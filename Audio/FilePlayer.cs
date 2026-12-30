namespace MuroPlayer.Audio;

/// <summary>
/// Один открытый звуковой файл: воспроизведение, перемотка, громкость, скорость,
/// плавное нарастание и затухание, повтор отрезка A-B.
/// Все вызовы делаются из потока интерфейса.
/// </summary>
public sealed partial class FilePlayer : IPlayable, IDisposable
{
    private uint _stream;
    private uint _endSync;
    private readonly SyncProc _endSyncProc;
    private ulong _loopStartBytes;
    private readonly bool _preservePitch;
    private float _origFreq;
    private float _volume;
    private float _gain = 1f;
    private double _speed = 1.0;
    private bool _wantPlay;
    private bool _fadingOut;
    private bool _pausing;
    private bool _loop;

    public string FilePath { get; }
    public bool PreservePitch => _preservePitch;
    public double Length { get; private set; }

    /// <summary>Начало и конец воспроизведения (обрезка), секунды. EndPosition = 0 означает до конца файла.</summary>
    public double StartPosition { get; private set; }
    public double EndPosition { get; private set; }

    private float EffectiveVolume => Math.Clamp(_volume * _gain, 0f, 4f);

    public bool Loop
    {
        get => _loop;
        set
        {
            _loop = value;
            SyncLoopMode();
        }
    }

    public double LoopStart { get; set; } = -1;
    public double LoopEnd { get; set; } = -1;
    public bool LoopEnabled { get; set; }

    /// <summary>Звук дошёл до конца сам (не по команде Стоп).</summary>
    public event Action? Ended;

    private FilePlayer(string path, bool preservePitch)
    {
        FilePath = path;
        _preservePitch = preservePitch;
        _endSyncProc = OnEndSync;
    }

    private void OnEndSync(uint handle, uint channel, uint data, IntPtr user)
    {
        // Вызывается на микс-потоке BASS в момент достижения EndPosition для бесшовного цикла.
        if (_loop && _stream != 0)
            Bass.BASS_ChannelSetPosition(channel, Volatile.Read(ref _loopStartBytes), 0);
    }

    private void SyncLoopMode()
    {
        if (_stream == 0) return;

        if (_endSync != 0)
        {
            Bass.BASS_ChannelRemoveSync(_stream, _endSync);
            _endSync = 0;
        }

        // Весь файл без «сохранять тон» повторяет сам BASS, без паузы на стыке.
        bool seamlessFull = _loop && !_preservePitch && StartPosition == 0 && EndPosition == 0;
        Bass.BASS_ChannelFlags(_stream, seamlessFull ? Bass.SAMPLE_LOOP : 0, Bass.SAMPLE_LOOP);

        // Для зацикленного обрезанного фрагмента вешаем MIXTIME-синхронизацию на EndPosition.
        if (_loop && EndPosition > StartPosition)
        {
            double clampedEnd = Length > 0 ? Math.Min(EndPosition, Length) : EndPosition;
            ulong startBytes = Bass.BASS_ChannelSeconds2Bytes(_stream, StartPosition);
            ulong endBytes = Bass.BASS_ChannelSeconds2Bytes(_stream, clampedEnd);
            Volatile.Write(ref _loopStartBytes, startBytes);
            if (endBytes > startBytes)
                _endSync = Bass.BASS_ChannelSetSync(_stream, Bass.SYNC_POS | Bass.SYNC_MIXTIME, endBytes, _endSyncProc, IntPtr.Zero);
        }
    }

    public static FilePlayer Open(string path, int device, bool preservePitch, double speed, float volume, bool prescan = true)
    {
        if (!AudioEngine.EnsureInit(device, out string error))
            throw new AudioException(error);

        var player = new FilePlayer(path, preservePitch);
        uint flags = Bass.UNICODE | Bass.SAMPLE_FLOAT | (prescan ? Bass.STREAM_PRESCAN : 0);

        if (preservePitch)
        {
            uint source = Bass.BASS_StreamCreateFile(false, path, 0, 0, flags | Bass.STREAM_DECODE);
            if (source == 0)
                throw Fail("Не удалось открыть файл");

            uint tempo = Bass.BASS_FX_TempoCreate(source, Bass.SAMPLE_FLOAT | Bass.FX_FREESOURCE);
            if (tempo == 0)
            {
                int code = Bass.BASS_ErrorGetCode();
                Bass.BASS_StreamFree(source);
                throw new AudioException("Не удалось включить сохранение тона: " + Bass.ErrorText(code));
            }
            player._stream = tempo;
        }
        else
        {
            uint stream = Bass.BASS_StreamCreateFile(false, path, 0, 0, flags);
            if (stream == 0)
                throw Fail("Не удалось открыть файл");
            player._stream = stream;
            Bass.BASS_ChannelGetAttribute(stream, Bass.ATTRIB_FREQ, out player._origFreq);
        }

        ulong len = Bass.BASS_ChannelGetLength(player._stream, 0);
        player.Length = len == ulong.MaxValue ? 0 : Bass.BASS_ChannelBytes2Seconds(player._stream, len);

        player._volume = Math.Clamp(volume, 0f, 1f);
        Bass.BASS_ChannelSetAttribute(player._stream, Bass.ATTRIB_VOL, player.EffectiveVolume);
        player.Speed = speed;
        return player;
    }

    private static AudioException Fail(string what) =>
        new($"{what}: {Bass.ErrorText(Bass.BASS_ErrorGetCode())}.");

    public bool IsPlaying => _stream != 0 && Bass.BASS_ChannelIsActive(_stream) == Bass.ACTIVE_PLAYING;
    public bool IsPaused => _stream != 0 && Bass.BASS_ChannelIsActive(_stream) == Bass.ACTIVE_PAUSED;
    public bool IsFadingOut => _fadingOut;

    /// <summary>Затухает перед паузой (ещё играет).</summary>
    public bool IsPausing => _pausing;
    public bool IsBusy => _stream != 0 && (IsPlaying || _fadingOut);

    /// <summary>Задаёт начало и конец воспроизведения. Если звук сейчас не играет, встаёт на начало.</summary>
    public void ConfigureRange(double startSeconds, double endSeconds)
    {
        double nextStart = Math.Max(0, startSeconds);
        double nextEnd = endSeconds > nextStart ? endSeconds : 0;
        bool changed = Math.Abs(nextStart - StartPosition) > 1e-6 || Math.Abs(nextEnd - EndPosition) > 1e-6;
        StartPosition = nextStart;
        EndPosition = nextEnd;
        if (changed) SyncLoopMode();
        if (_stream != 0 && !IsPlaying && !IsPaused && !_fadingOut)
            Position = StartPosition;
    }

    public double Position
    {
        get
        {
            if (_stream == 0) return 0;
            ulong pos = Bass.BASS_ChannelGetPosition(_stream, 0);
            return pos == ulong.MaxValue ? 0 : Bass.BASS_ChannelBytes2Seconds(_stream, pos);
        }
        set
        {
            if (_stream == 0) return;
            double max = Math.Max(0, Length - 0.005);
            ulong bytes = Bass.BASS_ChannelSeconds2Bytes(_stream, Math.Clamp(value, 0, max));
            Bass.BASS_ChannelSetPosition(_stream, bytes, 0);
        }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            float next = Math.Clamp(value, 0f, 1f);
            if (MathF.Abs(next - _volume) < 1e-6f) return;
            _volume = next;
            if (_stream != 0 && !_fadingOut && !_pausing)
                RestoreVolume();
        }
    }

    public float Gain
    {
        get => _gain;
        set
        {
            float next = Math.Clamp(value, 0f, 4f);
            if (MathF.Abs(next - _gain) < 1e-6f) return;
            _gain = next;
            if (_stream != 0 && !_fadingOut && !_pausing)
                RestoreVolume();
        }
    }

    /// <summary>Скорость: 1.0 = нормальная. Допустимо 0.5 .. 1.5.</summary>
    public double Speed
    {
        get => _speed;
        set
        {
            _speed = Math.Clamp(value, 0.5, 1.5);
            if (_stream == 0) return;
            if (_preservePitch)
                Bass.BASS_ChannelSetAttribute(_stream, Bass.ATTRIB_TEMPO, (float)((_speed - 1.0) * 100.0));
            else
                Bass.BASS_ChannelSetAttribute(_stream, Bass.ATTRIB_FREQ, (float)(_origFreq * _speed));
        }
    }

    /// <summary>Запуск. fadeInMs больше 0 даёт плавное нарастание громкости.</summary>
    public void Play(int fadeInMs = 0)
    {
        if (_stream == 0) return;
        bool interruptedPause = _pausing;
        _pausing = false;
        _fadingOut = false;
        _wantPlay = true;

        float target = EffectiveVolume;
        if (interruptedPause && fadeInMs > 0)
        {
            // Передумали во время затухания на паузу: поднимаем с текущей громкости, без провала в ноль.
            Bass.BASS_ChannelSlideAttribute(_stream, Bass.ATTRIB_VOL, target, (uint)fadeInMs);
        }
        else if (fadeInMs > 0)
        {
            Bass.BASS_ChannelSetAttribute(_stream, Bass.ATTRIB_VOL, 0f);
            Bass.BASS_ChannelPlay(_stream, false);
            Bass.BASS_ChannelSlideAttribute(_stream, Bass.ATTRIB_VOL, target, (uint)fadeInMs);
        }
        else
        {
            RestoreVolume();
            Bass.BASS_ChannelPlay(_stream, false);
        }
    }

    /// <summary>Пауза. fadeOutMs больше 0: сначала затухание, сама пауза наступает в Update.</summary>
    public void Pause(int fadeOutMs = 0)
    {
        if (_stream == 0) return;
        if (fadeOutMs > 0 && IsPlaying)
        {
            if (_pausing) return;
            _pausing = true;
            _fadingOut = false;
            Bass.BASS_ChannelSlideAttribute(_stream, Bass.ATTRIB_VOL, 0f, (uint)fadeOutMs);
            return;
        }
        PauseNow();
    }

    private void PauseNow()
    {
        _wantPlay = false;
        _pausing = false;
        _fadingOut = false;
        Bass.BASS_ChannelPause(_stream);
        RestoreVolume();
    }

    /// <summary>Остановка. fadeOutMs больше 0 даёт плавное затухание, после которого звук останавливается.</summary>
    public void Stop(int fadeOutMs = 0)
    {
        if (_stream == 0) return;
        if (fadeOutMs > 0 && IsPlaying)
        {
            // Не перезапускаем уже идущее затухание, чтобы повторный клик его не затягивал.
            if (_fadingOut) return;
            _pausing = false;
            _fadingOut = true;
            Bass.BASS_ChannelSlideAttribute(_stream, Bass.ATTRIB_VOL, 0f, (uint)fadeOutMs);
            return;
        }
        HardStop();
    }

    /// <summary>Мгновенная остановка без фейда. Позиция возвращается на начало.</summary>
    public void HardStop()
    {
        if (_stream == 0) return;
        _wantPlay = false;
        _pausing = false;
        _fadingOut = false;
        Bass.BASS_ChannelStop(_stream);
        RestoreVolume();
        Position = StartPosition;
    }

    private void RestoreVolume()
    {
        // SetAttribute в BASS сразу отменяет активный slide по ATTRIB_VOL.
        Bass.BASS_ChannelSetAttribute(_stream, Bass.ATTRIB_VOL, EffectiveVolume);
    }

    /// <summary>Вызывать из таймера интерфейса (каждые 10-30 мс).</summary>
    public void Update()
    {
        if (_stream == 0) return;

        if (_fadingOut && !Bass.BASS_ChannelIsSliding(_stream, Bass.ATTRIB_VOL))
        {
            HardStop();
            return;
        }

        uint state = Bass.BASS_ChannelIsActive(_stream);

        if (_wantPlay && state == Bass.ACTIVE_STOPPED && _loop && !_fadingOut && !_pausing)
        {
            Position = StartPosition;
            Bass.BASS_ChannelPlay(_stream, false);
            return;
        }
        if (_wantPlay && state == Bass.ACTIVE_STOPPED)
        {
            _wantPlay = false;
            if (_pausing)
            {
                _pausing = false;
                RestoreVolume();
            }
            Position = StartPosition;
            Ended?.Invoke();
            return;
        }

        if (state == Bass.ACTIVE_PLAYING)
        {
            double pos = Position;
            double effectiveEnd = EndPosition > 0 && Length > 0 ? Math.Min(EndPosition, Length) : EndPosition;
            if (effectiveEnd > 0 && pos >= effectiveEnd && _loop)
                Position = StartPosition;
            else if (effectiveEnd > 0 && pos >= effectiveEnd)
            {
                HardStop();
                Ended?.Invoke();
                return;
            }
            if (LoopEnabled && LoopEnd > LoopStart && LoopStart >= 0 && pos >= LoopEnd)
                Position = LoopStart;
            if (_pausing && !Bass.BASS_ChannelIsSliding(_stream, Bass.ATTRIB_VOL))
                PauseNow();
        }
    }

    public void Dispose()
    {
        if (_stream == 0) return;
        if (_endSync != 0)
        {
            Bass.BASS_ChannelRemoveSync(_stream, _endSync);
            _endSync = 0;
        }
        Bass.BASS_ChannelStop(_stream);
        Bass.BASS_StreamFree(_stream);
        _stream = 0;
    }
}
