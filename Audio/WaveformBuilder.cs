namespace MuroPlayer.Audio;

/// <summary>Строит огибающую громкости файла для рисования волны (работает в фоновом потоке).</summary>
public static class WaveformBuilder
{
    public static float[] Build(string path, int buckets, CancellationToken ct)
    {
        if (buckets <= 0 || !AudioEngine.EnsureDecodeDevice())
            return Array.Empty<float>();

        uint handle = Bass.BASS_StreamCreateFile(false, path, 0, 0,
            Bass.UNICODE | Bass.STREAM_DECODE | Bass.SAMPLE_FLOAT);
        if (handle == 0)
            return Array.Empty<float>();

        try
        {
            ulong lenBytes = Bass.BASS_ChannelGetLength(handle, 0);
            if (lenBytes == 0 || lenBytes == ulong.MaxValue)
                return Array.Empty<float>();

            long totalSamples = (long)(lenBytes / 4);
            if (totalSamples <= 0)
                return Array.Empty<float>();

            var peaks = new float[buckets];
            var buffer = new float[16384];
            long index = 0;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                uint got = Bass.BASS_ChannelGetData(handle, buffer, (uint)(buffer.Length * 4));
                if (got == 0 || got == uint.MaxValue) break;

                int n = (int)(got / 4);
                for (int i = 0; i < n; i++)
                {
                    float a = Math.Abs(buffer[i]);
                    long bucket = (index + i) * buckets / totalSamples;
                    if (bucket >= buckets) bucket = buckets - 1;
                    if (a > peaks[bucket]) peaks[bucket] = a;
                }
                index += n;
            }
            return peaks;
        }
        finally
        {
            Bass.BASS_StreamFree(handle);
        }
    }
}
