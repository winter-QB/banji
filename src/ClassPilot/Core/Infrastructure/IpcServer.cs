using System.Text;
using System.Text.Json;

namespace ClassPilot.Core.Infrastructure;

/// <summary>单实例命名管道：第二个实例把命令转发给首实例。</summary>
public sealed class IpcServer : IDisposable
{
    /// <summary>
    /// 命名管道名。默认 ClassPilot.Ipc；可用环境变量 CLASSPILOT_INSTANCE_SUFFIX 隔离并行测试实例。
    /// </summary>
    public static string PipeName { get; set; } = "ClassPilot.Ipc";

    private readonly Action<string[]> _handler;
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _disposed;

    public IpcServer(Action<string[]> handler)
    {
        _handler = handler;
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "ClassPilot.IpcServer"
        };
        _thread.Start();
        Log.Info("IPC 服务已启动");
    }

    private void Loop()
    {
        while (_running)
        {
            try
            {
                using var server = new System.IO.Pipes.NamedPipeServerStream(
                    PipeName, System.IO.Pipes.PipeDirection.In, 1,
                    System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.None);
                server.WaitForConnection();
                using var reader = new StreamReader(server, new UTF8Encoding(false));
                var line = reader.ReadLine();
                if (!string.IsNullOrWhiteSpace(line))
                {
                    var args = ParseLine(line);
                    if (args.Length > 0)
                    {
                        try { _handler(args); }
                        catch (Exception ex) { Log.Error("IPC 命令执行失败", ex); }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_running) break;
                Log.Warn($"IPC 循环异常: {ex.Message}");
                Thread.Sleep(200);
            }
        }
    }

    /// <summary>
    /// v1.15：带“总超时”的重试发送。主实例启动较慢时管道可能尚未创建，
    /// 每隔约 200ms 重试连接一次，直到 <paramref name="connectTimeoutMs"/>（默认 8 秒）用完。
    /// </summary>
    public static bool TrySendCommand(string[] args, int connectTimeoutMs = 8000)
    {
        var payload = JsonSerializer.Serialize(args);
        var totalMs = Math.Max(1, connectTimeoutMs);
        var deadline = Environment.TickCount64 + totalMs;
        while (true)
        {
            var remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                Log.Warn($"IPC 转发失败（等待 {totalMs}ms 超时，主实例可能仍在启动或管道不可用）：{string.Join(' ', args)}");
                return false;
            }
            try
            {
                using var client = new System.IO.Pipes.NamedPipeClientStream(".", PipeName, System.IO.Pipes.PipeDirection.Out);
                // 单次只等一小段：连不上就间隔 200ms 再试，期间一旦管道就绪可立刻连上。
                client.Connect((int)Math.Min(remaining, 200));
                using var writer = new StreamWriter(client, new UTF8Encoding(false));
                writer.WriteLine(payload);
                writer.Flush();
                return true;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                remaining = deadline - Environment.TickCount64;
                if (remaining <= 0)
                {
                    Log.Warn($"IPC 转发失败（等待 {totalMs}ms 超时，主实例可能仍在启动或管道不可用）：{string.Join(' ', args)} :: {ex.Message}");
                    return false;
                }
                Thread.Sleep((int)Math.Min(200, remaining));
            }
            catch (Exception ex)
            {
                Log.Warn($"IPC 转发失败（{ex.GetType().Name}）：{ex.Message}");
                return false;
            }
        }
    }

    private static string[] ParseLine(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(line) ?? Array.Empty<string>();
        }
        catch
        {
            return line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        // 用一个“哑客户端”连接一次，唤醒阻塞在 WaitForConnection 的服务线程，让它尽快退出。
        try
        {
            using var wake = new System.IO.Pipes.NamedPipeClientStream(".", PipeName, System.IO.Pipes.PipeDirection.Out);
            wake.Connect(200);
        }
        catch { /* ignore */ }
        try { _thread?.Join(800); } catch { /* ignore */ }
    }
}
