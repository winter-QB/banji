using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ClassPilot.Core.Backup;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Core.Remote;

/// <summary>
/// v1.8.0 第二阶段：ClassPilot主动长连 gy7 中转（WebSocket）。
/// 中转把手机的 HTTP 请求以 JSON 帧转发过来，本机再用 HttpClient 访问本地
/// RemoteControlService 的 127.0.0.1 端口，从而实现“教室不用公网 IP、不用 tailnet”。
/// </summary>
public sealed class RemoteRelayClient : IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(8)
    })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private string _localBase = "";
    private string _url = "";
    private string _token = "";
    private string _credentialParam = "token";

    public string Status { get; private set; } = "未连接";
    public bool IsConnected => _socket?.State == WebSocketState.Open;
    public event EventHandler? Changed;

    public void Start(string url, string token, string localBase, string credentialParam = "token")
    {
        Stop();
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(token))
        {
            Status = "未填写中转地址或密钥";
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }
        _url = url.Trim();
        _token = token.Trim();
        _localBase = localBase.TrimEnd('/');
        _credentialParam = string.IsNullOrWhiteSpace(credentialParam) ? "token" : credentialParam;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _socket?.Abort(); _socket?.Dispose(); } catch { /* ignore */ }
        _socket = null;
        _cts = null;
        _loop = null;
        Status = "未连接";
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        Stop();
        try { _http.Dispose(); } catch { /* ignore */ }
    }

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            ClientWebSocket? socket = null;
            try
            {
                socket = new ClientWebSocket();
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                // 走系统代理时访问 Tailscale Funnel 会失败；远程中转直连，不经过本机代理
                try { socket.Options.Proxy = null; } catch { /* 旧运行时忽略 */ }
                var uri = new Uri(_url + (_url.Contains('?') ? "&" : "?") + _credentialParam + "=" + Uri.EscapeDataString(_token));
                Status = "连接中…";
                Changed?.Invoke(this, EventArgs.Empty);
                await socket.ConnectAsync(uri, token);
                _socket = socket;
                Status = "已连接中转";
                Changed?.Invoke(this, EventArgs.Empty);
                Log.Info($"远程中转已连接：{_url}");
                // version 供中继在 /banji/health 里暴露「这台ClassPilot现在跑的是哪一版」，
                // 让"开发发了新版、宣传还按旧版做"有可查询的事实来源。
                await SendAsync(new { type = "hello", name = "ClassPilot", version = BackupService.AppVersion }, token);
                await ReceiveLoopAsync(socket, token);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log.Warn($"远程中转连接失败/断开：{ex.Message}");
                Status = "重连中…";
                Changed?.Invoke(this, EventArgs.Empty);
            }
            finally
            {
                try { socket?.Dispose(); } catch { /* ignore */ }
                _socket = null;
            }
            if (token.IsCancellationRequested) break;
            try { await Task.Delay(TimeSpan.FromSeconds(4), token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            message.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, token);
                if (result.MessageType == WebSocketMessageType.Close) return;
                if (message.Length + result.Count > 4 * 1024 * 1024) throw new InvalidOperationException("中转消息过大");
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text) continue;
            var text = Encoding.UTF8.GetString(message.ToArray());
            _ = Task.Run(() => HandleMessageAsync(text, token), token);
        }
    }

    private async Task HandleMessageAsync(string text, CancellationToken token)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeEl) || typeEl.GetString() != "req") return;
            var id = root.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out var v) ? v : 0;
            var method = root.TryGetProperty("method", out var m) ? m.GetString() ?? "GET" : "GET";
            var path = root.TryGetProperty("path", out var p) ? p.GetString() ?? "/" : "/";
            var requestToken = root.TryGetProperty("token", out var t) ? t.GetString() ?? "" : "";
            var contentType = root.TryGetProperty("contentType", out var c) ? c.GetString() ?? "" : "";
            var bodyBase64 = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";

            var target = _localBase + (path.StartsWith('/') ? path : "/" + path);
            using var request = new HttpRequestMessage(
                string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase) ? HttpMethod.Post : HttpMethod.Get,
                target);
            if (!string.IsNullOrEmpty(requestToken))
                request.Headers.TryAddWithoutValidation("X-ClassPilot-Token", requestToken);
            if (string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                var body = string.IsNullOrEmpty(bodyBase64) ? Array.Empty<byte>() : Convert.FromBase64String(bodyBase64);
                request.Content = new ByteArrayContent(body);
                if (!string.IsNullOrEmpty(contentType))
                    request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }

            using var response = await _http.SendAsync(request, token);
            var responseBytes = await response.Content.ReadAsByteArrayAsync(token);
            var responseType = response.Content.Headers.ContentType?.ToString() ?? "text/plain";
            await SendAsync(new
            {
                type = "res",
                id,
                status = (int)response.StatusCode,
                contentType = responseType,
                body = Convert.ToBase64String(responseBytes)
            }, token);
        }
        catch (Exception ex)
        {
            Log.Warn($"处理中转请求失败：{ex.Message}");
        }
    }

    private async Task SendAsync(object payload, CancellationToken token)
    {
        var socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open) return;
        var json = JsonSerializer.Serialize(payload);
        var bytes = Encoding.UTF8.GetBytes(json);
        await _sendLock.WaitAsync(token);
        try
        {
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, token);
        }
        finally
        {
            _sendLock.Release();
        }
    }
}
