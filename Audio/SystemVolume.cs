using System.Runtime.InteropServices;

namespace MuroPlayer.Audio;

/// <summary>
/// Управление системной громкостью и Mute устройства вывода Windows через Core Audio API (WASAPI).
/// Не требует прав администратора и не использует сторонних пакетов.
/// </summary>
public static class SystemVolume
{
    private const int ERender = 0;
    private const int EMultimedia = 1;
    private const uint ClsCtxAll = 23;

    private static readonly Guid IidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Guid IidAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");

    public static bool IsAvailable => TryGet(out _, out _);

    public static bool TryGet(out float volume, out bool muted)
    {
        volume = 0f;
        muted = false;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? epv = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device) != 0 || device == null)
                return false;

            Guid iid = IidAudioEndpointVolume;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object obj) != 0 || obj is not IAudioEndpointVolume vol)
                return false;
            epv = vol;

            if (epv.GetMasterVolumeLevelScalar(out float level) != 0) return false;
            if (epv.GetMute(out bool isMuted) != 0) return false;

            volume = Math.Clamp(level, 0f, 1f);
            muted = isMuted;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseCom(epv);
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    public static bool SetVolume(float volume)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? epv = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device) != 0 || device == null)
                return false;

            Guid iid = IidAudioEndpointVolume;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object obj) != 0 || obj is not IAudioEndpointVolume vol)
                return false;
            epv = vol;

            Guid ctx = Guid.Empty;
            return epv.SetMasterVolumeLevelScalar(Math.Clamp(volume, 0f, 1f), ref ctx) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseCom(epv);
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    public static bool SetMute(bool muted)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? epv = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device) != 0 || device == null)
                return false;

            Guid iid = IidAudioEndpointVolume;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object obj) != 0 || obj is not IAudioEndpointVolume vol)
                return false;
            epv = vol;

            Guid ctx = Guid.Empty;
            return epv.SetMute(muted, ref ctx) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseCom(epv);
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    /// <summary>Текущий пиковый уровень системного вывода (0..1) для VU-метра канала «Система».</summary>
    public static float GetPeakLevel()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioMeterInformation? meter = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device) != 0 || device == null)
                return 0f;

            Guid iid = IidAudioMeterInformation;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object obj) != 0 || obj is not IAudioMeterInformation m)
                return 0f;
            meter = m;

            return meter.GetPeakValue(out float peak) == 0 ? Math.Clamp(peak, 0f, 1f) : 0f;
        }
        catch
        {
            return 0f;
        }
        finally
        {
            ReleaseCom(meter);
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
            Marshal.ReleaseComObject(obj);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, uint stateMask, out IntPtr devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr notify);
        int UnregisterControlChangeNotify(IntPtr notify);
        int GetChannelCount(out uint channelCount);
        int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
        int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        int GetMasterVolumeLevel(out float levelDb);
        int GetMasterVolumeLevelScalar(out float level);
        int SetChannelVolumeLevel(uint channelNumber, float levelDb, ref Guid eventContext);
        int SetChannelVolumeLevelScalar(uint channelNumber, float level, ref Guid eventContext);
        int GetChannelVolumeLevel(uint channelNumber, out float levelDb);
        int GetChannelVolumeLevelScalar(uint channelNumber, out float level);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
    private interface IAudioMeterInformation
    {
        int GetPeakValue(out float peak);
    }
}
