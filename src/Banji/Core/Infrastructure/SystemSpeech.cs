using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace Banji.Core.Infrastructure;

/// <summary>v1.11.0：用 Windows SAPI 的中文语音朗读传旨文本（不依赖额外 NuGet 包）。</summary>
public static class SystemSpeech
{
    private static readonly object Gate = new();
    private static object? _currentVoice;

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
                            if (token is not null)
                                type.InvokeMember("Voice", BindingFlags.SetProperty, null, voice, new[] { token });
                        }
                    }
                }
                catch { /* 没找到中文语音就用系统默认语音 */ }
                // 0 = 同步朗读；线程结束时才回调，保证音量保持到朗读结束。
                type.InvokeMember("Speak", BindingFlags.InvokeMethod, null, voice, new object[] { text, 0 });
                Log.Info("传旨语音朗读完成");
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

    public static void Stop()
    {
        object? voice;
        lock (Gate) { voice = _currentVoice; _currentVoice = null; }
        if (voice is null) return;
        try
        {
            var type = Type.GetTypeFromProgID("SAPI.SpVoice");
            // 3 = 异步 + 先清空队列；打断当前朗读。
            type?.InvokeMember("Speak", BindingFlags.InvokeMethod, null, voice, new object[] { "", 3 });
        }
        catch { /* ignore */ }
    }
}
