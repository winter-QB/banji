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
    // v1.15.0：中继接入密钥（agent-key，可选，防抢注）。非空时在 WebSocket URL 追加 &agent=<编码后的值>。
    private string _agentKey = "";

    // v1.15（R7）：中继默认请求体上限 8MB；WS 文本帧是 base64 后的正文（约 4/3 倍）+ JSON 包装，
    // 这里与 relay/server.js 的 MAX_WS_MESSAGE 对齐，避免大附件分块/回包被误判为“中转消息过大”。
    private const int MaxRelayBodyBytes = 8 * 1024 * 1024;
    private const int MaxRelayMessageBytes = (MaxRelayBodyBytes / 3 + 1) * 4 + 512 * 1024;
    // v1.15（R6）：只透传安全请求头；与 relay/server.js 的 FORWARD_REQUEST_HEADERS 保持一致。
    private static readonly HashSet<string> ForwardRequestHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "X-ClassPilot-Token", "Content-Type", "Accept", "Range",
        "If-Range", "If-None-Match", "If-Modified-Since", "Cache-Control"
    };
    private static readonly string[] ForwardResponseHeaders =
    {
        "Content-Type", "Content-Disposition", "Cache-Control", "Set-Cookie"
    };

    public string Status { get; private set; } = "未连接";
    public bool IsConnected => _socket?.State == WebSocketState.Open;
    public event EventHandler? Changed;

    public void Start(string url, string token, string localBase, string credentialParam = "token", string agentKey = "")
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
        _agentKey = (agentKey ?? "").Trim();
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    /// <summary>
    /// v1.15.0：拼出 agent 的 WebSocket 地址。凭据参数（房间模式 secret / 旧单教室 token）照旧，
    /// 只有 agentKey 非空时才追加 `&amp;agent=&lt;Uri.EscapeDataString(agentKey)&gt;`（空则完全不加，兼容未设置 agent-key 的旧中继）。
    /// 纯函数便于单测。
    /// </summary>
    public static string BuildAgentUri(string url, string credentialParam, string token, string? agentKey)
    {
        var baseUrl = (url ?? "").Trim();
        var param = string.IsNullOrWhiteSpace(credentialParam) ? "token" : credentialParam.Trim();
        var uri = baseUrl + (baseUrl.Contains('?') ? "&" : "?") + param + "=" + Uri.EscapeDataString(token ?? "");
        var key = (agentKey ?? "").Trim();
        if (key.Length > 0) uri += "&agent=" + Uri.EscapeDataString(key);
        return uri;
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
                // v1.15.0：如有 agent-key 会一并追加 &agent=...；为空则与旧版 URL 完全一致。
                var uri = new Uri(BuildAgentUri(_url, _credentialParam, _token, _agentKey));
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
                if (message.Length + result.Count > MaxRelayMessageBytes) throw new InvalidOperationException("中转消息过大");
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
            var forwardedFor = root.TryGetProperty("forwardedFor", out var ff) ? ff.GetString() ?? "" : "";

            var target = _localBase + (path.StartsWith('/') ? path : "/" + path);
            // v1.15（R6）：GET/POST/PUT/DELETE/HEAD/PATCH/OPTIONS 原样透传，不再把非 POST 一律当 GET。
            var httpMethod = ResolveMethod(method);
            using var request = new HttpRequestMessage(httpMethod, target);

            // v1.15（R6）：按白名单透传请求头（新版中继放在 headers 对象里；旧版只有 token/contentType）。
            var headerToken = "";
            if (root.TryGetProperty("headers", out var headersEl) && headersEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in headersEl.EnumerateObject())
                {
                    if (!ForwardRequestHeaders.Contains(prop.Name) || prop.Value.ValueKind != JsonValueKind.String) continue;
                    var value = prop.Value.GetString() ?? "";
                    if (value.Length == 0) continue;
                    if (string.Equals(prop.Name, "Content-Type", StringComparison.OrdinalIgnoreCase)) { contentType = value; continue; }
                    if (string.Equals(prop.Name, "X-ClassPilot-Token", StringComparison.OrdinalIgnoreCase)) { headerToken = value; continue; }
                    request.Headers.TryAddWithoutValidation(prop.Name, value);
                }
            }
            var effectiveToken = !string.IsNullOrEmpty(headerToken) ? headerToken : requestToken;
            if (!string.IsNullOrEmpty(effectiveToken))
                request.Headers.TryAddWithoutValidation("X-ClassPilot-Token", effectiveToken);
            // 主端只信任回环连接上的 X-Forwarded-For；用它显示“经中继 · 真实 IP”并做配对限流。
            if (!string.IsNullOrEmpty(forwardedFor))
                request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);

            if (httpMethod != HttpMethod.Get && httpMethod != HttpMethod.Head &&
                (!string.IsNullOrEmpty(bodyBase64) || httpMethod == HttpMethod.Post))
            {
                var body = string.IsNullOrEmpty(bodyBase64) ? Array.Empty<byte>() : Convert.FromBase64String(bodyBase64);
                request.Content = new ByteArrayContent(body);
                if (!string.IsNullOrEmpty(contentType))
                    request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }

            using var response = await _http.SendAsync(request, token);
            var responseBytes = await response.Content.ReadAsByteArrayAsync(token);
            var responseType = response.Content.Headers.ContentType?.ToString() ?? "text/plain";
            // v1.15（R6）：只回传白名单响应头（Set-Cookie 可能多条，用数组；其余取第一条）。
            var responseHeaders = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in ForwardResponseHeaders)
            {
                var values = HeaderValues(response, name);
                if (values.Length == 0) continue;
                if (string.Equals(name, "Set-Cookie", StringComparison.OrdinalIgnoreCase)) responseHeaders[name] = values;
                else responseHeaders[name] = values[0];
            }
            if (string.IsNullOrEmpty(responseType) && responseHeaders.TryGetValue("Content-Type", out var ctObj))
                responseType = ctObj.ToString() ?? "text/plain";
            await SendAsync(new
            {
                type = "res",
                id,
                status = (int)response.StatusCode,
                contentType = responseType,
                headers = responseHeaders,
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

    private static HttpMethod ResolveMethod(string? raw)
    {
        var method = (raw ?? "").Trim().ToUpperInvariant();
        return method switch
        {
            "POST" => HttpMethod.Post,
            "PUT" => HttpMethod.Put,
            "DELETE" => HttpMethod.Delete,
            "HEAD" => HttpMethod.Head,
            "PATCH" => HttpMethod.Patch,
            "OPTIONS" => HttpMethod.Options,
            _ => HttpMethod.Get
        };
    }

    private static string[] HeaderValues(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out var values)) return values.ToArray();
        if (response.Content.Headers.TryGetValues(name, out var contentValues)) return contentValues.ToArray();
        return Array.Empty<string>();
    }
}
