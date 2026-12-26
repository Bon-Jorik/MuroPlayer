using System.IO;
using MuroPlayer.Settings;

namespace MuroPlayer.Audio;

public enum UiSoundKind
{
    Click,
    Tab,
    ModeEdit,
    ModePlayer,
    Save,
    Warning,
    Error,
}

/// <summary>
/// Тактильные звуки интерфейса в стиле железного пульта / DAW.
/// Синтезируются один раз в память (WAV 44.1 кГц, без обращения к диску) и проигрываются через BASS_SampleLoad
/// на устройство редактора. Если устройство редактора совпадает с основным выходом, в режиме плеера
/// звуки автоматически заглушаются, чтобы ничего не попало в зал на выступлении.
/// </summary>
public static class UiSounds
{
    private const int SampleRate = 44100;

    private static readonly object Sync = new();
    private static readonly Dictionary<UiSoundKind, byte[]> Wavs = BuildAllWavs();
    private static readonly Dictionary<UiSoundKind, uint> Samples = new();
    private static int _loadedDevice;
    private static int _cachedEditorDev = -1;
    private static int _cachedMainDev = -1;
    private static volatile bool _editMode;
    private static volatile bool _muted;
    private static long _lastPlayTicks;
    private static float _lastPeak;

    public static bool IsEditMode
    {
        get => _editMode;
        set => _editMode = value;
    }

    public static bool IsMuted
    {
        get => _muted;
        set => _muted = value;
    }

    /// <summary>Кратковременный пик для VU-метра канала «Интерфейс» в микшере.</summary>
    public static float CurrentPeak
    {
        get
        {
            long ticks = Volatile.Read(ref _lastPlayTicks);
            if (ticks == 0) return 0f;
            double ageSec = (System.Diagnostics.Stopwatch.GetTimestamp() - ticks) / (double)System.Diagnostics.Stopwatch.Frequency;
            if (ageSec < 0 || ageSec > 0.25) return 0f;
            return _lastPeak * (float)(1.0 - ageSec / 0.25);
        }
    }

    /// <summary>Определяет, можно ли сейчас воспроизвести звук интерфейса (концертная защита).</summary>
    public static bool ShouldPlay(bool enabled, double volume, int editorDevice, int mainDevice, bool isEditMode, bool forcePreview = false)
    {
        if (!enabled || volume <= 0.001 || editorDevice < 1) return false;
        if (!forcePreview && !isEditMode && editorDevice == mainDevice) return false;
        return true;
    }

    /// <summary>Кэширует индексы устройств и заранее загружает все 7 WAV-сэмплов в память BASS (убирает задержку на кликах).</summary>
    public static void WarmUp()
    {
        lock (Sync)
        {
            RefreshDevicesLocked();
            if (_cachedEditorDev > 0 && _loadedDevice != _cachedEditorDev)
                EnsureSamplesLocked(_cachedEditorDev);
        }
    }

    public static void Play(UiSoundKind kind, bool forcePreview = false)
    {
        var s = AppSettings.Current;
        if (_muted && !forcePreview) return;
        if (!s.UiSoundsEnabled || s.UiSoundsVolume <= 0.001) return;
        if (s.RehearsalDevice == AppSettings.NoDevice) return;

        lock (Sync)
        {
            if (_cachedEditorDev < 0 || _cachedMainDev < 0)
                RefreshDevicesLocked();

            int editorDev = _cachedEditorDev;
            int mainDev = _cachedMainDev;

            if (!ShouldPlay(s.UiSoundsEnabled, s.UiSoundsVolume, editorDev, mainDev, _editMode, forcePreview))
                return;

            if (_loadedDevice != editorDev && !EnsureSamplesLocked(editorDev))
                return;

            if (!Samples.TryGetValue(kind, out uint handle) || handle == 0) return;
            uint ch = Bass.BASS_SampleGetChannel(handle, 0);
            if (ch == 0) return;

            // Мягкий коэффициент (0.45) + отключение буфера канала (ATTRIB_NOBUFFER) для мгновенного отклика.
            float vol = (float)(Math.Clamp(s.UiSoundsVolume, 0.0, 1.0) * 0.45);
            Bass.BASS_ChannelSetAttribute(ch, Bass.ATTRIB_NOBUFFER, 1f);
            Bass.BASS_ChannelSetAttribute(ch, Bass.ATTRIB_VOL, vol);
            Bass.BASS_ChannelPlay(ch, false);

            _lastPeak = Math.Clamp((float)s.UiSoundsVolume, 0f, 1f);
            Volatile.Write(ref _lastPlayTicks, System.Diagnostics.Stopwatch.GetTimestamp());
        }
    }

    public static void InvalidateDevice()
    {
        lock (Sync)
        {
            FreeSamplesLocked();
            _cachedEditorDev = -1;
            _cachedMainDev = -1;
        }
    }

    public static void Shutdown()
    {
        lock (Sync)
        {
            FreeSamplesLocked();
            _cachedEditorDev = -1;
            _cachedMainDev = -1;
        }
    }

    private static void RefreshDevicesLocked()
    {
        var s = AppSettings.Current;
        var devices = AudioEngine.GetOutputDevices();
        _cachedEditorDev = s.RehearsalDevice == AppSettings.NoDevice ? 0 : ResolveDeviceIndex(devices, s.RehearsalDevice);
        _cachedMainDev = s.OutputDevice == AppSettings.NoDevice ? 0 : ResolveDeviceIndex(devices, s.OutputDevice);
    }

    private static bool EnsureSamplesLocked(int editorDev)
    {
        FreeSamplesLocked();
        if (editorDev < 1 || !AudioEngine.EnsureInit(editorDev, out _)) return false;
        foreach (var (k, wav) in Wavs)
        {
            uint sample = Bass.BASS_SampleLoad(true, wav, 0, (uint)wav.Length, 4, Bass.SAMPLE_OVER_POS);
            if (sample != 0) Samples[k] = sample;
        }
        _loadedDevice = editorDev;
        return Samples.Count > 0;
    }

    private static void FreeSamplesLocked()
    {
        foreach (uint handle in Samples.Values)
            if (handle != 0) Bass.BASS_SampleFree(handle);
        Samples.Clear();
        _loadedDevice = 0;
    }

    private static int ResolveDeviceIndex(IReadOnlyList<AudioDeviceInfo> devices, string savedName)
    {
        var d = devices.FirstOrDefault(x => x.Name == savedName)
                ?? devices.FirstOrDefault(x => x.IsDefault)
                ?? devices.FirstOrDefault();
        return d?.Index ?? 0;
    }

    // =====================================================================
    // Синтез сухих тактильных WAV-сэмплов (железный пульт / DAW)
    // =====================================================================

    public static byte[] SynthesizeWav(UiSoundKind kind) => Wavs[kind];

    private static Dictionary<UiSoundKind, byte[]> BuildAllWavs() => new()
    {
        // Сухой короткий механический клик клавиши пульта (18 мс)
        [UiSoundKind.Click] = RenderWav(0.020, (t, rng) =>
        {
            double snap = (rng.NextDouble() * 2 - 1) * Math.Exp(-t * 340.0) * 0.48;
            double body = Math.Sin(2 * Math.PI * 1350 * t) * Math.Exp(-t * 210.0) * 0.35;
            double thump = Math.Sin(2 * Math.PI * 380 * t) * Math.Exp(-t * 260.0) * 0.25;
            return (snap + body + thump) * FadeIn(t, 0.0012);
        }),

        // Более плотный «thock» переключения вкладки/секции (28 мс)
        [UiSoundKind.Tab] = RenderWav(0.028, (t, rng) =>
        {
            double snap = (rng.NextDouble() * 2 - 1) * Math.Exp(-t * 280.0) * 0.32;
            double body = Math.Sin(2 * Math.PI * 740 * t) * Math.Exp(-t * 145.0) * 0.48;
            double sub = Math.Sin(2 * Math.PI * 290 * t) * Math.Exp(-t * 170.0) * 0.28;
            return (snap + body + sub) * FadeIn(t, 0.0015);
        }),

        // Тумблер «Вход в режим редактирования»: щелчок + восходящий 2-тоновый импульс (75 мс)
        [UiSoundKind.ModeEdit] = RenderWav(0.080, (t, rng) =>
        {
            double click = (rng.NextDouble() * 2 - 1) * Math.Exp(-t * 320.0) * 0.38;
            double a = ToneBurst(t, 0.000, 520, 75) * 0.45;
            double b = ToneBurst(t, 0.028, 780, 65) * 0.50;
            return click + a + b;
        }),

        // Тумблер «Выход в режим плеера»: щелчок + нисходящий собранный импульс (75 мс)
        [UiSoundKind.ModePlayer] = RenderWav(0.080, (t, rng) =>
        {
            double click = (rng.NextDouble() * 2 - 1) * Math.Exp(-t * 320.0) * 0.38;
            double a = ToneBurst(t, 0.000, 660, 75) * 0.45;
            double b = ToneBurst(t, 0.028, 440, 62) * 0.52;
            return click + a + b;
        }),

        // Сохранение проекта: сухая аналоговая квинта подтверждения (120 мс)
        [UiSoundKind.Save] = RenderWav(0.125, (t, _) =>
        {
            double a = ToneBurst(t, 0.000, 659.25, 48) * 0.42;
            double b = ToneBurst(t, 0.042, 987.77, 36) * 0.48;
            double harm = ToneBurst(t, 0.042, 1975.5, 65) * 0.10;
            return a + b + harm;
        }),

        // Предупреждение / диалог: короткий приглушённый двойной импульс (105 мс)
        [UiSoundKind.Warning] = RenderWav(0.110, (t, _) =>
        {
            double a = ToneBurst(t, 0.000, 392, 65) * 0.48;
            double b = ToneBurst(t, 0.048, 330, 52) * 0.50;
            return a + b;
        }),

        // Ошибка: короткий низкий глухой аналоговый thump-сигнал (130 мс)
        [UiSoundKind.Error] = RenderWav(0.135, (t, _) =>
        {
            double env = Math.Exp(-t * 28.0) * FadeIn(t, 0.003);
            double freq = 215.0 - 55.0 * Math.Min(1.0, t / 0.11);
            double wave = Math.Sin(2 * Math.PI * freq * t) + 0.35 * Math.Sin(2 * Math.PI * freq * 2.0 * t);
            return Math.Tanh(wave * 1.1) * env * 0.55;
        }),
    };

    private static double FadeIn(double t, double attackSec) =>
        t < attackSec ? t / attackSec : 1.0;

    private static double ToneBurst(double t, double startSec, double freq, double decayRate)
    {
        double dt = t - startSec;
        if (dt < 0) return 0;
        return Math.Sin(2 * Math.PI * freq * dt) * Math.Exp(-dt * decayRate) * FadeIn(dt, 0.002);
    }

    private static byte[] RenderWav(double durationSec, Func<double, Random, double> sampleAt)
    {
        int frames = Math.Max(1, (int)(SampleRate * durationSec));
        int dataBytes = frames * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);

        // Заголовок RIFF/WAVE PCM 16-bit mono 44100 Гц
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);               // PCM
        bw.Write((short)1);               // Mono
        bw.Write(SampleRate);
        bw.Write(SampleRate * 2);         // ByteRate
        bw.Write((short)2);               // BlockAlign
        bw.Write((short)16);              // BitsPerSample
        bw.Write("data"u8);
        bw.Write(dataBytes);

        var rng = new Random(1337);
        int fadeOutSamples = Math.Min(frames, (int)(SampleRate * 0.004));
        for (int i = 0; i < frames; i++)
        {
            double t = i / (double)SampleRate;
            double v = sampleAt(t, rng);
            // Гарантированный плавный хвост в 0 на последних 4 мс (без щелчков).
            int rem = frames - 1 - i;
            if (rem < fadeOutSamples)
                v *= rem / (double)fadeOutSamples;
            short pcm = (short)Math.Clamp(Math.Round(v * 32767.0), short.MinValue, short.MaxValue);
            bw.Write(pcm);
        }

        bw.Flush();
        return ms.ToArray();
    }
}
