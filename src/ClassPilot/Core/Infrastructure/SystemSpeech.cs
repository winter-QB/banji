using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ClassPilot.Core.Infrastructure;

/// <summary>v1.11.0：传旨朗读。默认 Windows SAPI 中文语音；可选本地 Piper 自然语音（中文女声模型）。</summary>
public static class SystemSpeech
{
    private static readonly object Gate = new();
    private static object? _currentVoice;
    private static Process? _piperProcess;

    public static bool SpeakAsync(string text, Action? completed)
    {
        if (string.IsNullOrWhiteSpace(text)) { completed?.Invoke(); return false; }
        Stop();
        var t = new Thread(() =>
        {
            object? voice = null;
            try
            {
                var type = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (type is null) return;
                voice = Activator.CreateInstance(type);
                if (voice is null) return;
                lock (Gate) _currentVoice = voice;
                try
                {
                    var voices = type.InvokeMember("GetVoices", BindingFlags.InvokeMethod, null, voice, new object[] { "Language=804" });
                    if (voices is not null)
                    {
                        var count = Convert.ToInt32(voices.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, voices, null));
                        if (count > 0)
                        {
                            var token = voices.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, voices, new object[] { 0 });
                            if (token is not null) type.InvokeMember("Voice", BindingFlags.SetProperty, null, voice, new[] { token });
                        }
                    }
                }
                catch { /* use default voice */ }
                type.InvokeMember("Speak", BindingFlags.InvokeMethod, null, voice, new object[] { text, 0 });
                Log.Info("传旨语音朗读完成（系统语音）");
            }
            catch (Exception ex)
            {
                Log.Warn("传旨语音朗读失败：" + ex.Message);
            }
            finally
            {
                try { if (voice is not null && Marshal.IsComObject(voice)) Marshal.FinalReleaseComObject(voice); } catch { }
                lock (Gate) { if (ReferenceEquals(_currentVoice, voice)) _currentVoice = null; }
                completed?.Invoke();
            }
        })
        { IsBackground = true, Name = "ClassPilot-Speech" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return true;
    }

    /// <summary>本地自然语音：Piper CLI 合成 wav 后用系统音量同步播放（约几十 MB 模型）。</summary>
    public static bool SpeakPiperAsync(string text, string exePath, string modelPath, Action? completed)
    {
        if (string.IsNullOrWhiteSpace(text) || !File.Exists(exePath) || !File.Exists(modelPath))
        {
            completed?.Invoke();
            return false;
        }
        Stop();
        var t = new Thread(() =>
        {
            var wav = Path.Combine(Path.GetTempPath(), "ClassPilot-tts-" + Guid.NewGuid().ToString("N") + ".wav");
            Process? p = null;
            try
            {
                var config = File.Exists(modelPath + ".json") ? modelPath + ".json" : modelPath;
                var args = $"--model \"{modelPath}\" --config \"{config}\" --output_file \"{wav}\"";
                p = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = exePath,
                        Arguments = args,
                        UseShellExecute = false,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        StandardInputEncoding = Encoding.UTF8,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8
                    }
                };
                if (!p.Start()) { completed?.Invoke(); return; }
                lock (Gate) _piperProcess = p;
                p.StandardInput.Write(text);
                p.StandardInput.Close();
                var errTask = p.StandardError.ReadToEndAsync();
                var outTask = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(90000))
                {
                    try { p.Kill(true); } catch { }
                    Log.Warn("Piper 朗读超时");
                }
                var err = errTask.GetAwaiter().GetResult();
                if (p.ExitCode == 0 && File.Exists(wav))
                {
                    lock (Gate) _piperProcess = null;
                    PlaySound(wav, IntPtr.Zero, SND_FILENAME | SND_SYNC | SND_NODEFAULT);
                    Log.Info("传旨语音朗读完成（Piper 本地自然语音）");
                }
                else
                {
                    Log.Warn($"Piper 朗读失败（exit={p.ExitCode}）：" + err);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Piper 朗读失败：" + ex.Message);
                try { p?.Kill(true); } catch { }
            }
            finally
            {
                lock (Gate) { if (ReferenceEquals(_piperProcess, p)) _piperProcess = null; }
                try { if (File.Exists(wav)) File.Delete(wav); } catch { }
                completed?.Invoke();
            }
        })
        { IsBackground = true, Name = "ClassPilot-PiperSpeech" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return true;
    }

    public static void Stop()
    {
        object? voice;
        Process? piper;
        lock (Gate)
        {
            voice = _currentVoice;
            _currentVoice = null;
            piper = _piperProcess;
            _piperProcess = null;
        }
        try
        {
            if (voice is not null)
            {
                var type = Type.GetTypeFromProgID("SAPI.SpVoice");
                type?.InvokeMember("Speak", BindingFlags.InvokeMethod, null, voice, new object[] { "", 3 });
            }
        }
        catch { }
        try { piper?.Kill(true); } catch { }
        try { PlaySound(null, IntPtr.Zero, 0); } catch { }
    }

    private const uint SND_SYNC = 0x0000;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_FILENAME = 0x00020000;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool PlaySound(string? sound, IntPtr hmod, uint flags);
}
