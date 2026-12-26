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

    /// <summary>
    /// v1.15：把结束回调包装成“所有路径恰好调用一次”。早退、异常、线程启动失败都走这里，
    /// 回调自身抛异常也只记日志，保证音量恢复/UI 收尾不被跳过、也不会重复调用。
    /// </summary>
    private static Action Once(Action? completed)
    {
        var called = 0;
        return () =>
        {
            if (Interlocked.Exchange(ref called, 1) != 0) return;
            try { completed?.Invoke(); }
            catch (Exception ex) { Log.Warn("传旨朗读结束回调失败：" + ex.Message); }
        };
    }

    public static bool SpeakAsync(string text, Action? completed)
    {
        var done = Once(completed);
        if (string.IsNullOrWhiteSpace(text)) { done(); return false; }
        Stop();
        var t = new Thread(() =>
        {
            object? voice = null;
            try
            {
                var type = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (type is null) return; // finally 中会调用 done()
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
                done();
            }
        })
        { IsBackground = true, Name = "ClassPilot-Speech" };
        try
        {
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("启动系统语音线程失败：" + ex.Message);
            done();
            return false;
        }
    }

    /// <summary>本地自然语音：Piper CLI 合成 wav 后用系统音量同步播放（约几十 MB 模型）。</summary>
    public static bool SpeakPiperAsync(string text, string exePath, string modelPath, Action? completed)
    {
        var done = Once(completed);
        if (string.IsNullOrWhiteSpace(text) || !File.Exists(exePath) || !File.Exists(modelPath))
        {
            done();
            return false;
        }
        Stop();
        var t = new Thread(() =>
        {
            string? wav = null;
            Process? p = null;
            try
            {
                // v1.15：合成用的临时 wav 改放 D 盘临时目录（AppPaths.TempDir），不再写 %TEMP%。
                var tempDir = AppPaths.TempDir;
                Directory.CreateDirectory(tempDir);
                CleanupStaleWavFiles(tempDir);
                wav = Path.Combine(tempDir, "ClassPilot-tts-" + Guid.NewGuid().ToString("N") + ".wav");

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
                if (!p.Start())
                {
                    Log.Warn("Piper 朗读启动失败");
                    return; // finally 会清理并调用 done()
                }
                lock (Gate) _piperProcess = p;
                p.StandardInput.Write(text);
                p.StandardInput.Close();
                var errTask = p.StandardError.ReadToEndAsync();
                var outTask = p.StandardOutput.ReadToEndAsync();
                var timedOut = false;
                if (!p.WaitForExit(90000))
                {
                    timedOut = true;
                    try { p.Kill(true); } catch { }
                    try { p.WaitForExit(5000); } catch { /* 仅尽量回收进程 */ }
                    Log.Warn("Piper 朗读超时（90 秒），已终止合成进程");
                }

                if (timedOut)
                {
                    // v1.15（L5）：超时后子进程可能仍持有输出管道，不能无超时等待 ReadToEndAsync；
                    // 最多再等 2 秒让流任务收尾，之后不再强求排空，直接走 finally 的 done() 恢复系统音量。
                    WaitForOutputStreamsBounded(errTask, outTask, 2000);
                    // 超时后进程状态不可靠，不再读取 p.ExitCode（未退出时访问会抛 InvalidOperationException）。
                    Log.Warn("Piper 朗读失败：合成超时，本次不播放");
                }
                else
                {
                    // 正常退出路径保持读取输出（排空 stdout/stderr，避免管道写满卡住子进程）。
                    var err = errTask.GetAwaiter().GetResult();
                    _ = outTask.GetAwaiter().GetResult();
                    if (p.ExitCode == 0 && File.Exists(wav))
                    {
                        lock (Gate) { if (ReferenceEquals(_piperProcess, p)) _piperProcess = null; }
                        PlaySound(wav, IntPtr.Zero, SND_FILENAME | SND_SYNC | SND_NODEFAULT);
                        Log.Info("传旨语音朗读完成（Piper 本地自然语音）");
                    }
                    else
                    {
                        Log.Warn($"Piper 朗读失败（exit={p.ExitCode}）：" + err);
                    }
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
                if (wav is not null)
                {
                    try { if (File.Exists(wav)) File.Delete(wav); } catch { }
                }
                done();
            }
        })
        { IsBackground = true, Name = "ClassPilot-PiperSpeech" };
        try
        {
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("启动 Piper 朗读线程失败：" + ex.Message);
            done();
            return false;
        }
    }

    /// <summary>
    /// v1.15（L5）：带时限等待输出流任务收尾。超时后子进程可能仍持有 stdout/stderr 管道，
    /// 这里最多等 <paramref name="timeoutMs"/>（或流任务先完成）就返回，绝不无限阻塞 finally 里的音量恢复回调。
    /// </summary>
    private static void WaitForOutputStreamsBounded(Task errTask, Task outTask, int timeoutMs)
    {
        try
        {
            _ = Task.WhenAny(Task.WhenAll(errTask, outTask), Task.Delay(Math.Max(0, timeoutMs))).GetAwaiter().GetResult();
        }
        catch
        {
            // 流任务自身异常不影响收尾；调用方超时路径本来就不会使用输出内容。
        }
    }

    /// <summary>清理临时目录里超过 1 天的 Piper 残留 wav（异常退出时可能留下），只碰 ClassPilot-tts-*.wav。</summary>
    private static void CleanupStaleWavFiles(string tempDir)
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (var file in Directory.EnumerateFiles(tempDir, "ClassPilot-tts-*.wav"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file);
                }
                catch { /* 单个残留清理失败不影响朗读 */ }
            }
        }
        catch { /* 目录枚举失败忽略 */ }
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
