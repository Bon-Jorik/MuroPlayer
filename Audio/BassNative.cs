using System.Runtime.InteropServices;

namespace MuroPlayer.Audio;

[StructLayout(LayoutKind.Sequential)]
internal struct DeviceInfoNative
{
    public IntPtr name;
    public IntPtr driver;
    public uint flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct InfoNative
{
    public uint flags, hwsize, hwfree, freesam, free3d, minrate, maxrate;
    public int eax;
    public uint minbuf, dsver, latency, initflags, speakers, freq;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ChannelInfoNative
{
    public uint freq, chans, flags, ctype, origres, plugin, sample;
    public IntPtr filename;
}

[UnmanagedFunctionPointer(CallingConvention.StdCall)]
internal delegate void SyncProc(uint handle, uint channel, uint data, IntPtr user);

/// <summary>
/// Минимальные P/Invoke-обёртки над bass.dll и bass_fx.dll (API 2.4).
/// </summary>
internal static class Bass
{
    private const string Lib = "bass.dll";
    private const string FxLib = "bass_fx.dll";

    // Конфигурация
    public const uint CONFIG_BUFFER = 0;
    public const uint CONFIG_UPDATEPERIOD = 1;
    public const uint CONFIG_DEV_BUFFER = 27;
    public const uint CONFIG_UNICODE = 42;

    // Флаги устройств
    public const uint DEVICE_ENABLED = 1;
    public const uint DEVICE_DEFAULT = 2;
    public const uint DEVICE_LATENCY = 0x100;

    // Флаги потоков
    public const uint SAMPLE_FLOAT = 0x100;
    public const uint SAMPLE_LOOP = 4;
    public const uint SAMPLE_OVER_POS = 0x20000;
    public const uint STREAM_PRESCAN = 0x20000;
    public const uint STREAM_DECODE = 0x200000;
    public const uint UNICODE = 0x80000000;
    public const uint FX_FREESOURCE = 0x10000;

    // Синхронизация
    public const uint SYNC_POS = 0;
    public const uint SYNC_MIXTIME = 0x40000000;

    // Атрибуты каналов
    public const uint ATTRIB_FREQ = 1;
    public const uint ATTRIB_VOL = 2;
    public const uint ATTRIB_NOBUFFER = 5;
    public const uint ATTRIB_TEMPO = 0x10000;

    // Состояния канала
    public const uint ACTIVE_STOPPED = 0;
    public const uint ACTIVE_PLAYING = 1;
    public const uint ACTIVE_STALLED = 2;
    public const uint ACTIVE_PAUSED = 3;

    [DllImport(Lib)] public static extern uint BASS_GetVersion();
    [DllImport(Lib)] public static extern int BASS_ErrorGetCode();
    [DllImport(Lib)] public static extern bool BASS_SetConfig(uint option, uint value);
    [DllImport(Lib)] public static extern bool BASS_Init(int device, uint freq, uint flags, IntPtr win, IntPtr dsguid);
    [DllImport(Lib)] public static extern bool BASS_Free();
    [DllImport(Lib)] public static extern bool BASS_SetDevice(uint device);
    [DllImport(Lib)] public static extern bool BASS_GetDeviceInfo(uint device, out DeviceInfoNative info);
    [DllImport(Lib)] public static extern bool BASS_GetInfo(out InfoNative info);
    [DllImport(Lib)] public static extern uint BASS_PluginLoad([MarshalAs(UnmanagedType.LPWStr)] string file, uint flags);

    [DllImport(Lib)]
    public static extern uint BASS_StreamCreateFile(bool mem, [MarshalAs(UnmanagedType.LPWStr)] string file,
        ulong offset, ulong length, uint flags);
    [DllImport(Lib)] public static extern bool BASS_StreamFree(uint handle);

    [DllImport(Lib)]
    public static extern uint BASS_SampleLoad(bool mem, byte[] data, ulong offset, uint length, uint max, uint flags);
    [DllImport(Lib)] public static extern uint BASS_SampleGetChannel(uint handle, uint flags);
    [DllImport(Lib)] public static extern bool BASS_SampleFree(uint handle);

    [DllImport(Lib)] public static extern bool BASS_ChannelPlay(uint handle, bool restart);
    [DllImport(Lib)] public static extern bool BASS_ChannelPause(uint handle);
    [DllImport(Lib)] public static extern bool BASS_ChannelStop(uint handle);
    [DllImport(Lib)] public static extern uint BASS_ChannelIsActive(uint handle);
    [DllImport(Lib)] public static extern ulong BASS_ChannelGetLength(uint handle, uint mode);
    [DllImport(Lib)] public static extern ulong BASS_ChannelGetPosition(uint handle, uint mode);
    [DllImport(Lib)] public static extern bool BASS_ChannelSetPosition(uint handle, ulong pos, uint mode);
    [DllImport(Lib)] public static extern double BASS_ChannelBytes2Seconds(uint handle, ulong pos);
    [DllImport(Lib)] public static extern ulong BASS_ChannelSeconds2Bytes(uint handle, double pos);
    [DllImport(Lib)] public static extern bool BASS_ChannelSetAttribute(uint handle, uint attrib, float value);
    [DllImport(Lib)] public static extern bool BASS_ChannelGetAttribute(uint handle, uint attrib, out float value);
    [DllImport(Lib)] public static extern bool BASS_ChannelSlideAttribute(uint handle, uint attrib, float value, uint time);
    [DllImport(Lib)] public static extern bool BASS_ChannelIsSliding(uint handle, uint attrib);
    [DllImport(Lib)] public static extern uint BASS_ChannelGetData(uint handle, [Out] float[] buffer, uint length);
    [DllImport(Lib)] public static extern bool BASS_ChannelGetInfo(uint handle, out ChannelInfoNative info);
    [DllImport(Lib)] public static extern uint BASS_ChannelGetLevel(uint handle);
    [DllImport(Lib)] public static extern uint BASS_ChannelFlags(uint handle, uint flags, uint mask);
    [DllImport(Lib)] public static extern uint BASS_ChannelSetFX(uint handle, uint type, int priority);
    [DllImport(Lib)] public static extern bool BASS_ChannelRemoveFX(uint handle, uint fx);
    [DllImport(Lib)] public static extern bool BASS_FXGetParameters(uint fx, [In, Out] int[] parameters);
    [DllImport(Lib)] public static extern bool BASS_FXSetParameters(uint fx, int[] parameters);
    [DllImport(Lib)] public static extern uint BASS_ChannelSetSync(uint handle, uint type, ulong param, SyncProc proc, IntPtr user);
    [DllImport(Lib)] public static extern bool BASS_ChannelRemoveSync(uint handle, uint sync);

    [DllImport(FxLib)] public static extern uint BASS_FX_GetVersion();
    [DllImport(FxLib)] public static extern uint BASS_FX_TempoCreate(uint chan, uint flags);

    public static string ErrorText(int code) => code switch
    {
        0 => "нет ошибки",
        1 => "не хватает памяти",
        2 => "не удалось открыть файл",
        3 => "драйвер недоступен",
        5 => "неверный дескриптор",
        6 => "формат не поддерживается",
        7 => "неверная позиция",
        8 => "устройство не инициализировано",
        14 => "устройство уже инициализировано",
        23 => "устройство недоступно",
        24 => "воспроизведение не началось",
        27 => "это не файл",
        32 => "нет сети",
        34 => "эффект недоступен",
        38 => "нужен decode-поток",
        40 => "тайм-аут",
        41 => "формат файла не распознан",
        44 => "кодек недоступен",
        _ => $"код ошибки {code}",
    };
}

public sealed class AudioException : Exception
{
    public AudioException(string message) : base(message) { }
}
