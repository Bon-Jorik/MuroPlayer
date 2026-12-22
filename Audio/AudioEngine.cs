using System.Runtime.InteropServices;
using System.Text;

namespace MuroPlayer.Audio;

public sealed record AudioDeviceInfo(int Index, string Name, bool IsDefault)
{
    public override string ToString() => IsDefault ? Name + " (по умолчанию)" : Name;
}

/// <summary>Глобальная инициализация BASS, список устройств, диагностика.</summary>
public static class AudioEngine
{
    private static readonly HashSet<int> Initialized = new();
    private static readonly object InitLock = new();
    private static bool _started;

    public static string BassVersion { get; private set; } = "?";
    public static string FxVersion { get; private set; } = "?";
    public static bool FlacLoaded { get; private set; }
    public static bool OpusLoaded { get; private set; }
    public static int BufferMs { get; private set; }
    public static int UpdatePeriodMs { get; private set; }

    private static string FormatVersion(uint v) =>
        $"{v >> 24}.{(v >> 16) & 0xFF}.{(v >> 8) & 0xFF}.{v & 0xFF}";

    /// <summary>Вызывается один раз при запуске. Бросает исключения, если DLL не найдены или не подходят.</summary>
    public static void Startup(int bufferMs, int updatePeriodMs, int deviceBufferMs)
    {
        lock (InitLock)
        {
            if (_started) return;

            uint v = Bass.BASS_GetVersion();
            if ((v >> 16) != 0x0204)
                throw new AudioException($"Версия bass.dll ({FormatVersion(v)}) не подходит, нужна 2.4.x.");
            BassVersion = FormatVersion(v);
            FxVersion = FormatVersion(Bass.BASS_FX_GetVersion());

            BufferMs = Math.Clamp(bufferMs, 10, 1000);
            UpdatePeriodMs = Math.Clamp(updatePeriodMs, 5, 100);

            Bass.BASS_SetConfig(Bass.CONFIG_UNICODE, 1);
            Bass.BASS_SetConfig(Bass.CONFIG_UPDATEPERIOD, (uint)UpdatePeriodMs);
            Bass.BASS_SetConfig(Bass.CONFIG_BUFFER, (uint)BufferMs);
            if (deviceBufferMs > 0)
                Bass.BASS_SetConfig(Bass.CONFIG_DEV_BUFFER, (uint)Math.Clamp(deviceBufferMs, 1, 1000));

            FlacLoaded = Bass.BASS_PluginLoad("bassflac.dll", Bass.UNICODE) != 0;
            OpusLoaded = Bass.BASS_PluginLoad("bassopus.dll", Bass.UNICODE) != 0;

            // Устройство 0 (без вывода) нужно для фонового декодирования (построение волны и др.).
            if (Bass.BASS_Init(0, 44100, 0, IntPtr.Zero, IntPtr.Zero) || Bass.BASS_ErrorGetCode() == 14)
                Initialized.Add(0);

            _started = true;
        }
    }

    public static void Shutdown()
    {
        lock (InitLock)
        {
            foreach (int device in Initialized)
            {
                if (Bass.BASS_SetDevice((uint)device))
                    Bass.BASS_Free();
            }
            Initialized.Clear();
            _started = false;
        }
    }

    /// <summary>Список устройств вывода (нумерация BASS с 1).</summary>
    public static IReadOnlyList<AudioDeviceInfo> GetOutputDevices()
    {
        var list = new List<AudioDeviceInfo>();
        for (uint i = 1; Bass.BASS_GetDeviceInfo(i, out DeviceInfoNative info); i++)
        {
            if ((info.flags & Bass.DEVICE_ENABLED) == 0) continue;
            string name = info.name == IntPtr.Zero
                ? $"Устройство {i}"
                : Marshal.PtrToStringUTF8(info.name) ?? $"Устройство {i}";
            list.Add(new AudioDeviceInfo((int)i, name, (info.flags & Bass.DEVICE_DEFAULT) != 0));
        }
        return list;
    }

    /// <summary>Проверяет, доступно ли ещё устройство в системе (не отключена ли USB-карта).</summary>
    public static bool IsDeviceAvailable(int device)
    {
        if (device < 1) return false;
        return Bass.BASS_GetDeviceInfo((uint)device, out DeviceInfoNative info) &&
               (info.flags & Bass.DEVICE_ENABLED) != 0;
    }

    /// <summary>Сбрасывает инициализацию конкретного устройства для чистого переподключения.</summary>
    public static void ResetDevice(int device)
    {
        if (device < 1) return;
        lock (InitLock)
        {
            if (!Initialized.Remove(device)) return;
            if (Bass.BASS_SetDevice((uint)device))
                Bass.BASS_Free();
        }
    }

    /// <summary>Выбирает устройство 0 (No Sound) для текущего потока, чтобы безопасно создавать decode-потоки.</summary>
    public static bool EnsureDecodeDevice()
    {
        lock (InitLock)
        {
            if (!_started) return false;
            if (!Initialized.Contains(0))
            {
                if (!Bass.BASS_Init(0, 44100, 0, IntPtr.Zero, IntPtr.Zero) && Bass.BASS_ErrorGetCode() != 14)
                    return false;
                Initialized.Add(0);
            }
        }
        return Bass.BASS_SetDevice(0);
    }

    /// <summary>Инициализирует устройство (если ещё не) и делает его текущим для этого потока.</summary>
    public static bool EnsureInit(int device, out string error)
    {
        error = "";
        if (device < 1)
        {
            error = "Не выбрано устройство вывода.";
            return false;
        }

        lock (InitLock)
        {
            if (!_started)
            {
                error = "Звуковая система не запущена.";
                return false;
            }
            if (!Initialized.Contains(device))
            {
                if (!Bass.BASS_Init(device, 44100, Bass.DEVICE_LATENCY, IntPtr.Zero, IntPtr.Zero))
                {
                    int code = Bass.BASS_ErrorGetCode();
                    if (code != 14) // 14 = уже инициализировано
                    {
                        error = "Не удалось открыть устройство: " + Bass.ErrorText(code);
                        return false;
                    }
                }
                Initialized.Add(device);
            }
        }

        Bass.BASS_SetDevice((uint)device);
        return true;
    }

    /// <summary>Текстовый отчёт о состоянии звуковой системы для выбранного устройства.</summary>
    public static string Describe(AudioDeviceInfo? device)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"BASS {BassVersion}, BASS_FX {FxVersion}");
        sb.AppendLine($"Форматы: FLAC {(FlacLoaded ? "есть" : "нет")}, Opus {(OpusLoaded ? "есть" : "нет")}");
        sb.AppendLine($"Буфер потока: {BufferMs} мс, период обновления: {UpdatePeriodMs} мс");

        if (device == null)
        {
            sb.Append("Устройство не выбрано.");
            return sb.ToString();
        }

        sb.AppendLine($"Устройство: {device.Name} (индекс {device.Index})");
        if (EnsureInit(device.Index, out string error) && Bass.BASS_GetInfo(out InfoNative info))
        {
            sb.AppendLine($"Частота вывода: {info.freq} Гц");
            sb.AppendLine($"Задержка старта по данным BASS: {info.latency} мс");
            sb.Append($"Минимальный буфер устройства: {info.minbuf} мс");
        }
        else
        {
            sb.Append(string.IsNullOrEmpty(error) ? "Не удалось получить данные устройства." : error);
        }
        return sb.ToString();
    }
}
