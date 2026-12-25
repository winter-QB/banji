using System.Runtime.InteropServices;

namespace ClassPilot.Remote;

/// <summary>v1.13.0：远端收到传旨时把系统默认输出音量提到 100% 并取消静音；结束/关闭后恢复原值。</summary>
internal static class SystemVolume
{
    internal readonly record struct VolumeSnapshot(float Level, bool Mute);

    public static VolumeSnapshot? RaiseToMaximum()
    {
        try
        {
            var volume = OpenDefaultVolume();
            if (volume is null) return null;
            volume.GetMasterVolumeLevelScalar(out var level);
            volume.GetMute(out var mute);
            volume.SetMasterVolumeLevelScalar(1.0f, Guid.Empty);
            volume.SetMute(false, Guid.Empty);
            return new VolumeSnapshot(level, mute);
        }
        catch
        {
            return null;
        }
    }

    public static void Restore(VolumeSnapshot? snapshot)
    {
        if (snapshot is null) return;
        try
        {
            var volume = OpenDefaultVolume();
            if (volume is null) return;
            volume.SetMasterVolumeLevelScalar(Math.Clamp(snapshot.Value.Level, 0f, 1f), Guid.Empty);
            volume.SetMute(snapshot.Value.Mute, Guid.Empty);
        }
        catch { /* ignore */ }
    }

    private static IAudioEndpointVolume? OpenDefaultVolume()
    {
        var enumeratorType = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
        if (enumeratorType is null) return null;
        var enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(enumeratorType);
        if (enumerator is null) return null;
        var hr = enumerator.GetDefaultAudioEndpoint(0, 0, out var device);
        if (hr != 0 || device is null) return null;
        var iid = typeof(IAudioEndpointVolume).GUID;
        hr = device.Activate(ref iid, 23, IntPtr.Zero, out var obj);
        return hr == 0 ? obj as IAudioEndpointVolume : null;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, IntPtr devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object? iface);
    }

    // vtable 顺序与 endpointvolume.idl 一致。
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr notify);
        int UnregisterControlChangeNotify(IntPtr notify);
        int GetChannelCount(out uint count);
        int SetMasterVolumeLevel(float levelDb, Guid eventContext);
        int SetMasterVolumeLevelScalar(float level, Guid eventContext);
        int GetMasterVolumeLevel(out float levelDb);
        int GetMasterVolumeLevelScalar(out float level);
        int SetChannelVolumeLevel(uint channel, float levelDb, Guid eventContext);
        int SetChannelVolumeLevelScalar(uint channel, float level, Guid eventContext);
        int GetChannelVolumeLevel(uint channel, out float levelDb);
        int GetChannelVolumeLevelScalar(uint channel, out float level);
        int SetMute(bool mute, Guid eventContext);
        int GetMute(out bool mute);
    }
}
