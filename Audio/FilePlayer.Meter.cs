namespace MuroPlayer.Audio;

public sealed partial class FilePlayer
{
    /// <summary>Текущий пиковый уровень (максимум L/R) с учётом громкости канала (для VU-метра микшера).</summary>
    public float PeakLevel()
    {
        if (_stream == 0 || Bass.BASS_ChannelIsActive(_stream) != Bass.ACTIVE_PLAYING) return 0f;
        Bass.BASS_ChannelGetAttribute(_stream, Bass.ATTRIB_VOL, out float volume);
        uint level = Bass.BASS_ChannelGetLevel(_stream);
        if (level == uint.MaxValue) return 0f;
        float l = (level & 0xFFFF) / 32768f * volume;
        float r = (level >> 16) / 32768f * volume;
        return Math.Max(l, r);
    }

    /// <summary>Добавляет квадраты уровней и спектра этого звука (для корректного энергетического сложения). fft: 512 значений.</summary>
    public void Meter(float[] fft, float[] sumSq, ref float leftSq, ref float rightSq)
    {
        if (_stream == 0 || Bass.BASS_ChannelIsActive(_stream) != Bass.ACTIVE_PLAYING) return;
        Bass.BASS_ChannelGetAttribute(_stream, Bass.ATTRIB_VOL, out float volume);
        uint level = Bass.BASS_ChannelGetLevel(_stream);
        if (level != uint.MaxValue)
        {
            float l = (level & 0xFFFF) / 32768f * volume;
            float r = (level >> 16) / 32768f * volume;
            leftSq += l * l;
            rightSq += r * r;
        }
        const uint Fft1024 = 0x80000002;
        if (Bass.BASS_ChannelGetData(_stream, fft, Fft1024) == uint.MaxValue) return;
        for (int i = 0; i < sumSq.Length; i++)
        {
            float v = fft[i] * volume;
            sumSq[i] += v * v;
        }
    }
}
