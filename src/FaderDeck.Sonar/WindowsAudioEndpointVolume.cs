using System.Runtime.InteropServices;
using FaderDeck.Domain;

namespace FaderDeck.Sonar;

public enum OutputReadiness { Offline, Pending, Ready }

public sealed class WindowsAudioEndpointVolume
{
    /// <summary>
    /// Reads the Windows volume of one endpoint by device id. The streamer main-control rows edit
    /// the device's own endpoint volume, which is the percentage SteelSeries GG shows next to
    /// 个人合成器 / 流式处理合成器 / 麦克风输入.
    /// </summary>
    public bool TryGetDeviceVolume(string deviceId, out VolumeState state) =>
        ProbeDeviceVolume(deviceId, out state) == OutputReadiness.Ready;

    public OutputReadiness ProbeDeviceVolume(string deviceId, out VolumeState state) =>
        AccessEndpoint(deviceId, null, out state);

    public bool TrySetDeviceVolume(string deviceId, float volume, out VolumeState state)
    {
        if (volume is < 0 or > 1 || float.IsNaN(volume))
            throw new ArgumentOutOfRangeException(nameof(volume));

        return AccessEndpoint(deviceId, volume, out state) == OutputReadiness.Ready;
    }

    private static OutputReadiness AccessEndpoint(string endpointId, float? requestedVolume, out VolumeState state)
    {
        state = default!;
        if (string.IsNullOrWhiteSpace(endpointId)) return OutputReadiness.Offline;
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows audio endpoints are only available on Windows.");
        }

        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? instance = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)(object)new MMDeviceEnumerator();
            // Only a missing or inactive endpoint is evidence of an offline headset.
            const int notFound = unchecked((int)0x80070490);
            const int active = 1;
            var result = enumerator.GetDevice(endpointId, out device);
            if (result == notFound) return OutputReadiness.Offline;
            Marshal.ThrowExceptionForHR(result);
            Marshal.ThrowExceptionForHR(device.GetState(out var deviceState));
            if (deviceState != active) return OutputReadiness.Offline;
            var interfaceId = typeof(IAudioEndpointVolume).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref interfaceId, ClsCtxAll, IntPtr.Zero, out instance));
            var endpoint = (IAudioEndpointVolume)instance;
            if (requestedVolume is float value)
                Marshal.ThrowExceptionForHR(endpoint.SetMasterVolumeLevelScalar(value, Guid.Empty));
            Marshal.ThrowExceptionForHR(endpoint.GetMasterVolumeLevelScalar(out var volume));
            Marshal.ThrowExceptionForHR(endpoint.GetMute(out var muted));
            state = new VolumeState(volume, muted);
            return OutputReadiness.Ready;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or IOException)
        {
            return OutputReadiness.Pending;
        }
        finally
        {
            if (instance is not null)
            {
                Marshal.FinalReleaseComObject(instance);
            }

            if (device is not null)
            {
                Marshal.FinalReleaseComObject(device);
            }

            if (enumerator is not null)
            {
                Marshal.FinalReleaseComObject(enumerator);
            }
        }
    }

    private const int ClsCtxAll = 23;

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private sealed class MMDeviceEnumerator;

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int stateMask, out object devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(
            ref Guid interfaceId,
            int classContext,
            IntPtr activationParameters,
            [MarshalAs(UnmanagedType.IUnknown)] out object instance);

        [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
        [PreserveSig] int GetId(out IntPtr id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
