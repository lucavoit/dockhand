using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Dockhand.Actions.Desktop;

public enum AudioDevice { Speakers, Microphone }

/// <summary>
/// Mute state of the default playback or recording device through Windows Core Audio
/// (IAudioEndpointVolume). Null off Windows or when there is no such device.
/// </summary>
public static class WindowsAudio
{
    public static bool? IsMuted(AudioDevice device)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            return WithEndpoint(device, v =>
            {
                Marshal.ThrowExceptionForHR(v.GetMute(out var muted));
                return muted;
            });
        }
        catch (COMException)
        {
            return null; // no device, or the device went away
        }
    }

    /// <summary>Sets mute and returns the new state, or null if it could not.</summary>
    public static bool? SetMuted(AudioDevice device, bool muted)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            return WithEndpoint(device, v =>
            {
                var context = Guid.Empty;
                Marshal.ThrowExceptionForHR(v.SetMute(muted, ref context));
                Marshal.ThrowExceptionForHR(v.GetMute(out var now));
                return now;
            });
        }
        catch (COMException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static T WithEndpoint<T>(AudioDevice device, Func<IAudioEndpointVolume, T> use)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        IMMDevice? endpoint = null;
        object? volume = null;
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(device == AudioDevice.Microphone ? 1 : 0, 0, out endpoint));
            var iid = typeof(IAudioEndpointVolume).GUID;
            Marshal.ThrowExceptionForHR(endpoint.Activate(ref iid, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out volume));
            return use((IAudioEndpointVolume)volume);
        }
        finally
        {
            if (volume is not null)
                Marshal.ReleaseComObject(volume);
            if (endpoint is not null)
                Marshal.ReleaseComObject(endpoint);
            Marshal.ReleaseComObject(enumerator);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
