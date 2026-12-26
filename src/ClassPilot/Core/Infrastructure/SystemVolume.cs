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
        IAudioEndpointVolume? volume = null;
        try
        {
            volume = OpenDefaultVolume();
            if (volume is null) return null;
            // v1.15：COM 方法均带 [PreserveSig]，返回 HRESULT 必须逐个检查，失败不能当成成功。
            CheckHr(volume.GetMasterVolumeLevelScalar(out var level), "读取当前音量");
            CheckHr(volume.GetMute(out var mute), "读取当前静音状态");
            var snapshot = new VolumeSnapshot(level, mute);

            var hr = volume.SetMasterVolumeLevelScalar(1.0f, Guid.Empty);
            if (hr != 0)
            {
                // 设置失败时尽力恢复读到的原值，避免只改了一半。
                TryRestoreCore(volume, snapshot);
                CheckHr(hr, "把音量提升到 100%");
            }
            hr = volume.SetMute(false, Guid.Empty);
            if (hr != 0)
            {
                TryRestoreCore(volume, snapshot);
                CheckHr(hr, "取消系统静音");
            }
            return snapshot;
        }
        catch (Exception ex)
        {
            Log.Warn("提升系统音量失败（需要管理员权限/音频设备不可用）：" + ex.Message);
            return null;
        }
        finally
        {
            ReleaseCom(volume);
        }
    }

    public static void Restore(VolumeSnapshot? snapshot)
    {
        if (snapshot is null) return;
        IAudioEndpointVolume? volume = null;
        try
        {
            volume = OpenDefaultVolume();
            if (volume is null) return;
            var level = Math.Clamp(snapshot.Value.Level, 0f, 1f);
            var hrLevel = volume.SetMasterVolumeLevelScalar(level, Guid.Empty);
            var hrMute = volume.SetMute(snapshot.Value.Mute, Guid.Empty);
            CheckHr(hrLevel, "恢复原音量");
            CheckHr(hrMute, "恢复原静音状态");
            Log.Info($"系统音量已恢复（{snapshot.Value.Level:P0}，静音={snapshot.Value.Mute}）");
        }
        catch (Exception ex)
        {
            Log.Warn("恢复系统音量失败：" + ex.Message);
        }
        finally
        {
            ReleaseCom(volume);
        }
    }

    private static void TryRestoreCore(IAudioEndpointVolume volume, VolumeSnapshot snapshot)
    {
        try
        {
            _ = volume.SetMasterVolumeLevelScalar(Math.Clamp(snapshot.Level, 0f, 1f), Guid.Empty);
            _ = volume.SetMute(snapshot.Mute, Guid.Empty);
        }
        catch { /* 回滚尽力而为 */ }
    }

    /// <summary>HRESULT 非 0 即失败，抛出带中文说明与十六进制 HRESULT 的 COMException。</summary>
    private static void CheckHr(int hr, string action)
    {
        if (hr != 0) throw new COMException($"{action}失败（HRESULT 0x{hr:X8}）", hr);
    }

    private static void ReleaseCom(object? com)
    {
        try { if (com is not null && Marshal.IsComObject(com)) Marshal.FinalReleaseComObject(com); } catch { /* ignore */ }
    }

    private static IAudioEndpointVolume? OpenDefaultVolume()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        try
        {
            var enumeratorType = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (enumeratorType is null) return null;
            enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(enumeratorType);
            if (enumerator is null) return null;
            var hr = enumerator.GetDefaultAudioEndpoint(0, 0, out device);
            if (hr != 0 || device is null)
            {
                if (hr != 0) Log.Warn($"获取默认音频输出设备失败（HRESULT 0x{hr:X8}）");
                return null;
            }
            var iid = typeof(IAudioEndpointVolume).GUID;
            hr = device.Activate(ref iid, 23, IntPtr.Zero, out var obj);
            if (hr != 0 || obj is null)
            {
                Log.Warn($"激活音量控制接口失败（HRESULT 0x{hr:X8}）");
                return null;
            }
            var volume = obj as IAudioEndpointVolume;
            if (volume is null) Log.Warn("音频设备未提供 IAudioEndpointVolume 接口");
            return volume;
        }
        finally
        {
            // 枚举器与设备接口只是用来拿到音量控制接口，用完即释放引用。
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int stateMask, IntPtr devices);
        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int dwClsCtx, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object? iface);
    }

    // 方法顺序必须与 endpointvolume.idl 的 vtable 一致，不能随意调换。
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig]
        int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig]
        int GetChannelCount(out uint count);
        [PreserveSig]
        int SetMasterVolumeLevel(float levelDb, Guid eventContext);
        [PreserveSig]
        int SetMasterVolumeLevelScalar(float level, Guid eventContext);
        [PreserveSig]
        int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig]
        int SetChannelVolumeLevel(uint channel, float levelDb, Guid eventContext);
        [PreserveSig]
        int SetChannelVolumeLevelScalar(uint channel, float level, Guid eventContext);
        [PreserveSig]
        int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig]
        int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig]
        int SetMute(bool mute, Guid eventContext);
        [PreserveSig]
        int GetMute(out bool mute);
    }
}
