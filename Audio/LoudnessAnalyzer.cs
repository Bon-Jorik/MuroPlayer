using System.Collections.Concurrent;
using System.IO;
using MuroPlayer.Model;
using MuroPlayer.Settings;

namespace MuroPlayer.Audio;

/// <summary>Результат измерения воспринимаемой громкости аудиофайла (ITU-R BS.1770 / LUFS + пик).</summary>
public readonly record struct LoudnessInfo(double Lufs, double Peak);

/// <summary>Результат глубокой проверки одного аудиофайла/отрезка через decode-поток BASS.</summary>
public readonly record struct AudioInspectResult(bool Opened, int BassErrorCode, double LengthSeconds, LoudnessInfo? Loudness);

/// <summary>Результат поиска тишины в начале аудиофайла.</summary>
public readonly record struct LeadingSilenceResult(bool Opened, int SilenceMs, bool IsAllSilent, string? Error);

/// <summary>
/// Оффлайн-анализатор громкости (K-взвешенный LUFS по ITU-R BS.1770-4 + пик с защитой от клиппинга).
/// Работает на виртуальном decode-устройстве BASS (device 0), не мешая воспроизведению.
/// </summary>
public static class LoudnessAnalyzer
{
    public const double MinTargetLufs = -20.0;
    public const double MaxTargetLufs = -8.0;
    public const double DefaultTargetLufs = -14.0;
    public const double DefaultSilenceThresholdDbfs = -45.0;
    public const int DefaultSilencePreRollMs = 10;

    // Потолок пика -1 dBFS (~0.891) гарантирует отсутствие цифрового клиппинга.
    private const double PeakCeiling = 0.8912509381337456;
    private const double MaxBoostDb = 12.0;
    private const double MaxCutDb = -18.0;

    /// <summary>Вычисляет линейный множитель усиления для блока с защитой от перегруза по пику.</summary>
    public static float ComputeGain(double? loudnessLufs, double? peakLevel, double targetLufs)
    {
        if (!loudnessLufs.HasValue || double.IsNaN(loudnessLufs.Value) || double.IsInfinity(loudnessLufs.Value))
            return 1f;

        double target = Math.Clamp(targetLufs, MinTargetLufs, MaxTargetLufs);
        double deltaDb = Math.Clamp(target - loudnessLufs.Value, MaxCutDb, MaxBoostDb);
        double gain = Math.Pow(10.0, deltaDb / 20.0);

        if (peakLevel is > 1e-4 and < 100.0)
        {
            double maxSafe = PeakCeiling / peakLevel.Value;
            if (gain > maxSafe) gain = maxSafe;
        }

        return (float)Math.Clamp(gain, 0.05, 4.0);
    }

    /// <summary>Измеряет LUFS и линейный пик буфера float PCM (для автотестов и прямого анализа).</summary>
    public static LoudnessInfo? AnalyzePcm(ReadOnlySpan<float> interleaved, int channels, int sampleRate)
    {
        if (channels < 1 || sampleRate < 8000 || interleaved.Length < channels) return null;
        var state = new KWeightingMeter(channels, sampleRate);
        state.Process(interleaved);
        return state.Finish();
    }

    /// <summary>Декодирует аудиофайл (с учётом обрезки StartMs..EndMs) через BASS device 0 и считает LUFS + пик.</summary>
    public static LoudnessInfo? AnalyzeFile(string path, int startMs, int endMs, CancellationToken token) =>
        InspectFile(path, startMs, endMs, token).Loudness;

    /// <summary>
    /// Открывает аудиофайл в decode-потоке BASS, проверяет длительность, валидность обрезки и считает LUFS + пик.
    /// Используется и фоновой очередью, и предконцертной проверкой.
    /// </summary>
    public static AudioInspectResult InspectFile(string path, int startMs, int endMs, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new AudioInspectResult(false, 2, 0, null);
        if (!AudioEngine.EnsureDecodeDevice())
            return new AudioInspectResult(false, 8, 0, null);

        bool trimmed = startMs > 0 || endMs > 0;
        uint flags = Bass.UNICODE | Bass.SAMPLE_FLOAT | Bass.STREAM_DECODE | (trimmed ? Bass.STREAM_PRESCAN : 0);
        uint stream = Bass.BASS_StreamCreateFile(false, path, 0, 0, flags);
        if (stream == 0)
            return new AudioInspectResult(false, Bass.BASS_ErrorGetCode(), 0, null);

        try
        {
            ulong totalBytes = Bass.BASS_ChannelGetLength(stream, 0);
            double lengthSec = totalBytes == ulong.MaxValue ? 0 : Bass.BASS_ChannelBytes2Seconds(stream, totalBytes);
            if (!Bass.BASS_ChannelGetInfo(stream, out var info) || info.freq < 8000 || info.chans < 1)
                return new AudioInspectResult(true, 0, lengthSec, null);

            if (lengthSec <= 0.01)
                return new AudioInspectResult(true, 0, lengthSec, null);

            if ((startMs > 0 && startMs / 1000.0 >= lengthSec - 0.01) || (endMs > 0 && endMs <= startMs))
                return new AudioInspectResult(true, 0, lengthSec, null);

            int channels = (int)Math.Min(info.chans, 8);
            int sampleRate = (int)info.freq;
            ulong startByte = startMs > 0 ? Bass.BASS_ChannelSeconds2Bytes(stream, startMs / 1000.0) : 0;
            ulong endByte = endMs > startMs ? Bass.BASS_ChannelSeconds2Bytes(stream, Math.Min(endMs / 1000.0, lengthSec)) : 0;

            if (startByte > 0)
                Bass.BASS_ChannelSetPosition(stream, startByte, 0);

            var meter = new KWeightingMeter(channels, sampleRate);
            float[] buffer = new float[16384]; // 64 КБ за проход
            uint byteCap = (uint)(buffer.Length * sizeof(float));
            ulong readSoFar = 0;
            ulong limitBytes = endByte > startByte ? endByte - startByte : ulong.MaxValue;

            while (!token.IsCancellationRequested && readSoFar < limitBytes)
            {
                uint toRead = byteCap;
                if (limitBytes != ulong.MaxValue)
                {
                    ulong rem = limitBytes - readSoFar;
                    if (rem < toRead) toRead = (uint)rem;
                    if (toRead < (uint)(channels * sizeof(float))) break;
                }

                uint got = Bass.BASS_ChannelGetData(stream, buffer, toRead);
                if (got == uint.MaxValue || got == 0) break;

                readSoFar += got;
                int floats = (int)(got / sizeof(float));
                int frames = floats / channels;
                if (frames > 0)
                    meter.Process(buffer.AsSpan(0, frames * channels));
            }

            return new AudioInspectResult(true, 0, lengthSec, token.IsCancellationRequested ? null : meter.Finish());
        }
        finally
        {
            Bass.BASS_StreamFree(stream);
        }
    }

    /// <summary>
    /// Ищет длительность тишины в начале PCM-буфера (в мс) с учётом защитного отступа до атаки.
    /// Возвращает null, если весь буфер ниже порога тишины.
    /// </summary>
    public static int? FindLeadingSilenceMs(
        ReadOnlySpan<float> interleaved,
        int channels,
        int sampleRate,
        double thresholdDbfs = DefaultSilenceThresholdDbfs,
        int preRollMs = DefaultSilencePreRollMs)
    {
        if (channels < 1 || sampleRate < 1 || interleaved.Length < channels) return null;
        float threshold = (float)Math.Pow(10.0, thresholdDbfs / 20.0);
        int frames = interleaved.Length / channels;
        for (int f = 0; f < frames; f++)
        {
            int baseIdx = f * channels;
            for (int c = 0; c < channels; c++)
            {
                if (MathF.Abs(interleaved[baseIdx + c]) >= threshold)
                {
                    int rawMs = (int)Math.Round(f * 1000.0 / sampleRate);
                    return Math.Max(0, rawMs - Math.Max(0, preRollMs));
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Потоково декодирует начало файла через BASS device 0 и возвращает длительность начальной тишины (в мс)
    /// с защитным отступом preRollMs до первой атаки. Останавливается сразу на первом слышимом звуке.
    /// </summary>
    public static LeadingSilenceResult DetectLeadingSilence(
        string path,
        double thresholdDbfs = DefaultSilenceThresholdDbfs,
        int preRollMs = DefaultSilencePreRollMs,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new LeadingSilenceResult(false, 0, false, "Файл не найден.");
        if (!AudioEngine.EnsureDecodeDevice())
            return new LeadingSilenceResult(false, 0, false, "Звуковая система не запущена.");

        uint flags = Bass.UNICODE | Bass.SAMPLE_FLOAT | Bass.STREAM_DECODE;
        uint stream = Bass.BASS_StreamCreateFile(false, path, 0, 0, flags);
        if (stream == 0)
            return new LeadingSilenceResult(false, 0, false, $"Не удалось открыть файл: {Bass.ErrorText(Bass.BASS_ErrorGetCode())}.");

        try
        {
            if (!Bass.BASS_ChannelGetInfo(stream, out var info) || info.freq < 1 || info.chans < 1)
                return new LeadingSilenceResult(false, 0, false, "Не удалось прочитать параметры аудиопотока.");

            int channels = (int)info.chans;
            int sampleRate = (int)info.freq;
            float threshold = (float)Math.Pow(10.0, thresholdDbfs / 20.0);
            float[] buffer = new float[16384];
            uint byteCap = (uint)(buffer.Length * sizeof(float));
            long scannedFrames = 0;

            while (!token.IsCancellationRequested)
            {
                uint got = Bass.BASS_ChannelGetData(stream, buffer, byteCap);
                if (got == uint.MaxValue || got == 0) break;

                int floats = (int)(got / sizeof(float));
                int frames = floats / channels;
                for (int f = 0; f < frames; f++)
                {
                    int baseIdx = f * channels;
                    for (int c = 0; c < channels; c++)
                    {
                        if (MathF.Abs(buffer[baseIdx + c]) >= threshold)
                        {
                            int rawMs = (int)Math.Round((scannedFrames + f) * 1000.0 / sampleRate);
                            int trimmedMs = Math.Max(0, rawMs - Math.Max(0, preRollMs));
                            return new LeadingSilenceResult(true, trimmedMs, false, null);
                        }
                    }
                }
                scannedFrames += frames;
            }

            if (token.IsCancellationRequested)
                return new LeadingSilenceResult(false, 0, false, null);

            return new LeadingSilenceResult(true, 0, true, null);
        }
        finally
        {
            Bass.BASS_StreamFree(stream);
        }
    }

    // ---------- потоковый ITU-R BS.1770-4 K-взвешенный фильтр и гейтинг ----------

    private sealed class KWeightingMeter
    {
        private readonly int _channels;
        private readonly int _stepFrames; // 100 мс (шаг 75% перекрытия 400 мс блоков)
        private readonly Biquad[] _stage1;
        private readonly Biquad[] _stage2;
        private readonly List<double> _stepEnergy = new();

        private double _peak;
        private double _totalWeightedSq;
        private long _totalFrames;
        private double _curStepSq;
        private int _curStepFrames;

        public KWeightingMeter(int channels, int sampleRate)
        {
            _channels = channels;
            _stepFrames = Math.Max(1, sampleRate / 10);

            var c1 = DesignPreFilter(sampleRate);
            var c2 = DesignRlbHighPass(sampleRate);
            _stage1 = new Biquad[channels];
            _stage2 = new Biquad[channels];
            for (int c = 0; c < channels; c++)
            {
                _stage1[c] = new Biquad(c1);
                _stage2[c] = new Biquad(c2);
            }
        }

        public void Process(ReadOnlySpan<float> interleaved)
        {
            int frames = interleaved.Length / _channels;
            for (int f = 0; f < frames; f++)
            {
                int baseIdx = f * _channels;
                double frameSq = 0;
                for (int c = 0; c < _channels; c++)
                {
                    double x = interleaved[baseIdx + c];
                    double abs = Math.Abs(x);
                    if (abs > _peak) _peak = abs;

                    double y = _stage2[c].Step(_stage1[c].Step(x));
                    // По BS.1770 каналы L/R/C имеют вес 1.0, surround — 1.41, LFE (4-й в 5.1) не учитывается.
                    double weight = (_channels >= 6 && c == 3) ? 0.0 : (c >= 4 ? 1.41 : 1.0);
                    frameSq += weight * y * y;
                }

                _totalWeightedSq += frameSq;
                _totalFrames++;
                _curStepSq += frameSq;
                _curStepFrames++;

                if (_curStepFrames >= _stepFrames)
                {
                    _stepEnergy.Add(_curStepSq / _curStepFrames);
                    _curStepSq = 0;
                    _curStepFrames = 0;
                }
            }
        }

        public LoudnessInfo? Finish()
        {
            if (_totalFrames == 0 || _peak <= 1e-6) return null;

            double lufs;
            if (_stepEnergy.Count >= 4)
            {
                // 400 мс окна с шагом 100 мс (скользящая сумма 4 шагов).
                var blockMeans = new List<double>(_stepEnergy.Count - 3);
                double absGateLinear = Math.Pow(10.0, (-70.0 + 0.691) / 10.0);
                double absSum = 0;
                int absCount = 0;

                for (int i = 0; i <= _stepEnergy.Count - 4; i++)
                {
                    double mean = 0.25 * (_stepEnergy[i] + _stepEnergy[i + 1] + _stepEnergy[i + 2] + _stepEnergy[i + 3]);
                    if (mean > absGateLinear)
                    {
                        blockMeans.Add(mean);
                        absSum += mean;
                        absCount++;
                    }
                }

                if (absCount > 0)
                {
                    double ungatedMean = absSum / absCount;
                    double relThreshold = ungatedMean * 0.1; // -10 dB относительный порог BS.1770
                    double relSum = 0;
                    int relCount = 0;
                    for (int i = 0; i < blockMeans.Count; i++)
                    {
                        if (blockMeans[i] > relThreshold)
                        {
                            relSum += blockMeans[i];
                            relCount++;
                        }
                    }
                    double finalMean = relCount > 0 ? relSum / relCount : ungatedMean;
                    lufs = -0.691 + 10.0 * Math.Log10(Math.Max(finalMean, 1e-12));
                }
                else
                {
                    lufs = -0.691 + 10.0 * Math.Log10(Math.Max(_totalWeightedSq / _totalFrames, 1e-12));
                }
            }
            else
            {
                // Короткий клип (< 400 мс): считаем интегральную K-взвешенную энергию целиком.
                lufs = -0.691 + 10.0 * Math.Log10(Math.Max(_totalWeightedSq / _totalFrames, 1e-12));
            }

            if (double.IsNaN(lufs) || double.IsInfinity(lufs)) return null;
            return new LoudnessInfo(Math.Round(lufs, 2), Math.Round(_peak, 4));
        }

        private readonly record struct Coeffs(double B0, double B1, double B2, double A1, double A2);

        private struct Biquad
        {
            private readonly Coeffs _c;
            private double _z1, _z2;
            public Biquad(Coeffs c) => _c = c;
            public double Step(double x)
            {
                double y = _c.B0 * x + _z1;
                _z1 = _c.B1 * x - _c.A1 * y + _z2;
                _z2 = _c.B2 * x - _c.A2 * y;
                return y;
            }
        }

        // ITU-R BS.1770-4 Stage 1: High-shelf (+4 dB, f0 = 1681.97 Hz, Q = 0.707175) для любой частоты дискретизации.
        private static Coeffs DesignPreFilter(double fs)
        {
            const double db = 3.999843853973347;
            const double f0 = 1681.974450955533;
            const double q = 0.7071752369554196;
            double k = Math.Tan(Math.PI * f0 / fs);
            double vh = Math.Pow(10.0, db / 20.0);
            double vb = Math.Pow(vh, 0.4996667741545416);
            double a0 = 1.0 + k / q + k * k;
            return new Coeffs(
                (vh + vb * k / q + k * k) / a0,
                2.0 * (k * k - vh) / a0,
                (vh - vb * k / q + k * k) / a0,
                2.0 * (k * k - 1.0) / a0,
                (1.0 - k / q + k * k) / a0);
        }

        // ITU-R BS.1770-4 Stage 2: RLB High-pass (f0 = 38.135 Hz, Q = 0.500327).
        private static Coeffs DesignRlbHighPass(double fs)
        {
            const double f0 = 38.13547087602444;
            const double q = 0.5003270373238773;
            double k = Math.Tan(Math.PI * f0 / fs);
            double a0 = 1.0 + k / q + k * k;
            return new Coeffs(
                1.0 / a0,
                -2.0 / a0,
                1.0 / a0,
                2.0 * (k * k - 1.0) / a0,
                (1.0 - k / q + k * k) / a0);
        }
    }
}

/// <summary>Фоновая очередь анализа громкости блоков текущей страницы (не блокирует UI и воспроизведение).</summary>
public sealed class LoudnessQueue : IDisposable
{
    private readonly ConcurrentDictionary<string, LoudnessInfo> _sessionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;
    private Task? _worker;

    /// <summary>Вызывается в фоновом потоке после расчёта громкости блока.</summary>
    public event Action<SoundBlock>? BlockAnalyzed;

    public void Prepare(IEnumerable<SoundBlock> blocks)
    {
        var pending = new List<SoundBlock>();
        foreach (var b in blocks)
        {
            if (string.IsNullOrWhiteSpace(b.FilePath)) continue;
            if (b.LoudnessLufs.HasValue && b.PeakLevel.HasValue)
            {
                _sessionCache[KeyOf(b)] = new LoudnessInfo(b.LoudnessLufs.Value, b.PeakLevel.Value);
                continue;
            }
            if (_sessionCache.TryGetValue(KeyOf(b), out var cached))
            {
                b.LoudnessLufs = cached.Lufs;
                b.PeakLevel = cached.Peak;
                BlockAnalyzed?.Invoke(b);
                continue;
            }
            pending.Add(b);
        }

        if (pending.Count == 0) return;

        CancellationTokenSource cts;
        lock (_lock)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            cts = new CancellationTokenSource();
            _cts = cts;
            var token = cts.Token;
            _worker = Task.Run(() => Run(pending, token), token);
        }
    }

    private void Run(List<SoundBlock> pending, CancellationToken token)
    {
        foreach (var b in pending)
        {
            if (token.IsCancellationRequested) return;
            string key = KeyOf(b);
            if (_sessionCache.TryGetValue(key, out var cached))
            {
                b.LoudnessLufs = cached.Lufs;
                b.PeakLevel = cached.Peak;
                BlockAnalyzed?.Invoke(b);
                continue;
            }

            try
            {
                var info = LoudnessAnalyzer.AnalyzeFile(b.FilePath, b.StartMs, b.EndMs, token);
                if (info is { } measured && !token.IsCancellationRequested)
                {
                    _sessionCache[key] = measured;
                    b.LoudnessLufs = measured.Lufs;
                    b.PeakLevel = measured.Peak;
                    BlockAnalyzed?.Invoke(b);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"LoudnessQueue({b.Name})", ex);
            }
        }
    }

    private static string KeyOf(SoundBlock b) => $"{b.FilePath}|{b.StartMs}|{b.EndMs}";

    public void Dispose()
    {
        Task? worker;
        lock (_lock)
        {
            _cts?.Cancel();
            worker = _worker;
            _worker = null;
        }
        try { worker?.Wait(300); } catch { }
        lock (_lock)
        {
            _cts?.Dispose();
            _cts = null;
        }
    }
}
