using System.Runtime.InteropServices;

namespace ClassPilot.Core.Infrastructure;

/// <summary>v1.10.1：老师传旨前把系统默认输出音量提到 100% 并取消静音（需要管理员权限）；结束/关闭后恢复原值。</summary>
public static class SystemVolume
{
    public readonly record struct VolumeSnapshot(float Level, bool Mute);

    public static bool SetToMaximum()
    {
        var snapshot = RaiseToMaximum();
        if (snapshot is null) return false;
        Log.Info($"系统音量已提升到 100%（原音量 {snapshot.Value.Level:P0}，原静音={snapshot.Value.Mute}）");
        return true;
    }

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
        catch (Exception ex)
        {
            Log.Warn("提升系统音量失败（需要管理员权限/音频设备不可用）：" + ex.Message);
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
            Log.Info($"系统音量已恢复（{snapshot.Value.Level:P0}，静音={snapshot.Value.Mute}）");
        }
        catch (Exception ex)
        {
            Log.Warn("恢复系统音量失败：" + ex.Message);
        }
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

    // 方法顺序必须与 endpointvolume.idl 的 vtable 一致，不能随意调换。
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
