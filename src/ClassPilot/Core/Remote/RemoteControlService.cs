using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;
using ClassPilot.Views;

namespace ClassPilot.Core.Remote;

public sealed record RemoteSessionInfo(string RoleName, string Ip, DateTime CreatedAt, DateTime LastSeen);
public sealed record RemoteRecipientInfo(string Id, string Name, string RoleName, string Kind, string Ip, DateTime LastSeen, bool HasPermanentKey);

/// <summary>
/// v1.8.0 手机遥控：ClassPilot内嵌一个只监听局域网的小型 HTTP 服务（无管理员权限、无外部依赖）。
/// 手机浏览器扫码/输配对码后可以看课表、抽签、计时，班主任/授权同学还可以远程调课。
/// 安全：必须配对（一次性 6 位码）→ 换取会话 token；服务默认关闭，可随时停止；所有写操作校验角色。
/// </summary>
public sealed class RemoteControlService : IDisposable
{
    private const int MaxBodyBytes = 32 * 1024;
    private const int PairCodeMinutes = 10;
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);

    private readonly object _gate = new();
    private readonly Dictionary<string, PairEntry> _pairs = new();
    private readonly Dictionary<string, SessionEntry> _sessions = new();
    // v1.15：每个受信地址（127.0.0.1 + 局域网 IPv4）一个 TcpListener，不再监听 0.0.0.0。
    private readonly List<TcpListener> _listeners = new();
    private volatile string[] _listenAddresses = Array.Empty<string>();
    // v1.15：配对尝试限流（同一来源 IP 每分钟 10 次）。
    private readonly PairAttemptLimiter _pairLimiter = new(10, TimeSpan.FromSeconds(60));
    private CancellationTokenSource? _cts;
    private int _port;

    public bool IsRunning
    {
        get { lock (_gate) return _listeners.Count > 0; }
    }

    public int Port
    {
        get { lock (_gate) return _port; }
    }

    /// <summary>手机可访问的地址（首选局域网 IPv4；没有局域网地址时为 127.0.0.1），服务未启动时为 null。</summary>
    public string? Url { get; private set; }

    public event EventHandler? Changed;

    /// <summary>永久授权密码存储（API Key 式）。</summary>
    public PermanentAccessStore PermanentKeys { get; } = new();
    /// <summary>v1.12.0：主端↔远端双向消息与附件。</summary>
    public RemoteMessageStore Messages { get; } = new();

    /// <summary>公网中转客户端（第二阶段）。</summary>
    public RemoteRelayClient? Relay { get; private set; }

    public string RelayStatus => Relay?.Status ?? "未启用";

    /// <summary>启动公网中转（v1.15.0：agentKey 为可选的中继接入密钥，非空时随 WebSocket 地址以 &amp;agent= 发送）。</summary>
    public bool StartRelay(string url, string token, string credentialParam = "token", string agentKey = "")
    {
        if (!IsRunning) return false;
        try
        {
            if (Relay is null)
            {
                Relay = new RemoteRelayClient();
                Relay.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
            }
            Relay.Start(url, token, $"http://127.0.0.1:{Port}", credentialParam, agentKey);
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("启动远程中转失败", ex);
            return false;
        }
    }

    public void StopRelay()
    {
        Relay?.Stop();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>启动 HTTP 服务；端口被占用时自动向后找可用端口。返回是否成功。</summary>
    public bool Start(int preferredPort = 17890)
    {
        lock (_gate)
        {
            if (_listeners.Count > 0) return true;
            // v1.15（R10）：只监听 127.0.0.1 + 私有局域网 IPv4（排除 100.64/10 Tailscale 与 169.254/16）。
            // 绝不回退到 0.0.0.0；若无法确定局域网地址，就只监听回环并在日志里警告。
            var addresses = RemoteNetwork.GetListenAddresses();
            List<TcpListener>? listeners = null;
            var port = preferredPort;
            for (var i = 0; i < 20; i++)
            {
                listeners = TryBindAll(preferredPort + i, addresses);
                if (listeners is not null)
                {
                    port = preferredPort + i;
                    break;
                }
            }
            if (listeners is null)
            {
                Log.Warn("手机遥控启动失败：找不到可用端口");
                return false;
            }

            _listeners.AddRange(listeners);
            _listenAddresses = addresses.Select(a => a.ToString()).ToArray();
            _port = port;
            var preferred = RemoteNetwork.PreferredIPv4();
            Url = $"http://{preferred}:{port}/";
            _cts = new CancellationTokenSource();
            foreach (var listener in listeners)
                _ = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
            if (addresses.Count <= 1)
                Log.Warn($"手机遥控未找到可用的局域网 IPv4，仅监听 127.0.0.1:{port}（同 Wi-Fi 手机将无法直连，可改用远程中转）");
            Log.Info($"手机遥控已启动：{Url}");
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>尝试在给定端口上把每个受信地址都绑好；任一地址失败（如端口被占）则回滚全部并返回 null。</summary>
    private static List<TcpListener>? TryBindAll(int port, IReadOnlyList<IPAddress> addresses)
    {
        var bound = new List<TcpListener>();
        foreach (var address in addresses)
        {
            try
            {
                var listener = new TcpListener(address, port);
                listener.Start();
                bound.Add(listener);
            }
            catch (SocketException)
            {
                foreach (var l in bound) { try { l.Stop(); } catch { /* ignore */ } }
                return null;
            }
        }
        return bound;
    }

    public void Stop()
    {
        List<TcpListener> listeners;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            listeners = _listeners.ToList();
            cts = _cts;
            _listeners.Clear();
            _listenAddresses = Array.Empty<string>();
            _cts = null;
            _pairs.Clear();
            _sessions.Clear();
            Url = null;
            _pairLimiter.Reset();
        }
        try { cts?.Cancel(); } catch { /* ignore */ }
        foreach (var listener in listeners) { try { listener.Stop(); } catch { /* ignore */ } }
        try { Relay?.Stop(); } catch { /* ignore */ }
        Log.Info("手机遥控已停止");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        Stop();
        try { Relay?.Dispose(); } catch { /* ignore */ }
        Relay = null;
    }

    /// <summary>生成一次性配对码（角色决定手机端权限）。</summary>
    public (string Code, DateTime ExpiresAt) GeneratePairCode(RemoteRole role)
    {
        lock (_gate)
        {
            Cleanup();
            string code;
            do { code = RemotePairCodes.NewCode(Random.Shared.Next); }
            while (_pairs.ContainsKey(code));
            var expires = DateTime.Now.AddMinutes(PairCodeMinutes);
            _pairs[code] = new PairEntry(role, expires);
            Changed?.Invoke(this, EventArgs.Empty);
            return (code, expires);
        }
    }

    public IReadOnlyList<RemoteSessionInfo> Sessions()
    {
        lock (_gate)
        {
            Cleanup();
            return _sessions.Values
                .OrderByDescending(s => s.LastSeen)
                .Select(s => new RemoteSessionInfo(RemoteRoles.ToChinese(s.Role), s.Ip, s.CreatedAt, s.LastSeen))
                .ToList();
        }
    }

    /// <summary>v1.12.1：当前已配对的远端客户端（同一设备的多次登录合并为一个可发送对象）。</summary>
    public IReadOnlyList<RemoteRecipientInfo> GetRecipients()
    {
        List<SessionEntry> sessions;
        lock (_gate)
        {
            Cleanup();
            sessions = _sessions.Values
                .GroupBy(s => s.ClientId, StringComparer.Ordinal)
                .Select(g => g.OrderByDescending(s => s.LastSeen).First())
                .OrderByDescending(s => s.LastSeen).ToList();
        }

        var baseNames = sessions.ToDictionary(s => s.ClientId, s => s.DisplayName, StringComparer.Ordinal);
        var duplicated = baseNames.Values.GroupBy(n => n, StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return sessions.Select(s =>
        {
            var name = baseNames[s.ClientId];
            if (duplicated.Contains(name))
                name += " #" + (s.ClientId.Length > 4 ? s.ClientId[..4] : s.ClientId);
            return new RemoteRecipientInfo(s.ClientId, name, RemoteRoles.ToChinese(s.Role), s.ClientName, s.Ip, s.LastSeen, s.HasPermanentKey);
        }).ToList();
    }

    /// <summary>v1.12.1：主端发送消息；toAll=true 时发给所有人，否则只发给 recipientIds 指定的客户端。</summary>
    public RemoteMessage SendOutgoingMessage(string text, string? attachmentPath, bool toAll, IReadOnlyCollection<string>? recipientIds)
    {
        if (toAll) return Messages.AddOutgoing(text, attachmentPath, toAll: true);
        var ids = (recipientIds ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) throw new InvalidOperationException("请至少选择一个发送对象");
        var known = GetRecipients().ToDictionary(r => r.Id, r => r.Name, StringComparer.Ordinal);
        var names = ids.Select(id => known.TryGetValue(id, out var name) ? name : id).ToList();
        return Messages.AddOutgoing(text, attachmentPath, toAll: false, recipientIds: ids, recipientNames: names);
    }

    public void RevokeAllSessions()
    {
        lock (_gate) _sessions.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RevokeSessionsForKey(string keyId)
    {
        lock (_gate)
        {
            foreach (var token in _sessions.Where(s => s.Value.KeyId == keyId).Select(s => s.Key).ToList())
                _sessions.Remove(token);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // =========================================================================
    // HTTP 服务
    // =========================================================================

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(token); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }
            _ = Task.Run(() => HandleClient(client), token);
        }
    }

    private async Task HandleClient(TcpClient client)
    {
        using (client)
        {
            client.ReceiveTimeout = 6000;
            client.SendTimeout = 6000;
            try
            {
                using var stream = client.GetStream();
                // v1.15（R3）：记录真实客户端 IP（来自 TcpClient 远端端点）；经中继时由 X-Forwarded-For 标注。
                var remote = client.Client.RemoteEndPoint as IPEndPoint;
                var peer = remote?.Address;
                var peerIsLoopback = peer is not null && IPAddress.IsLoopback(peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer);
                var peerIp = peer is null ? "" : (peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer).ToString();
                var request = await HttpRequest.ReadAsync(stream, peerIp, peerIsLoopback);
                if (request is null) return;
                await RouteAsync(stream, request);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                // 手机断开/超时：忽略
            }
            catch (Exception ex)
            {
                Log.Warn($"手机遥控请求处理失败：{ex.Message}");
            }
        }
    }

    private async Task RouteAsync(NetworkStream stream, HttpRequest request)
    {
        var path = request.Path;
        // v1.15（R15）：轻量防护。Host 只允许本机/局域网地址（防 DNS rebinding）；
        // 带 Origin 的请求必须同源（防跨站）；写操作要求 Content-Type: application/json。
        if (!RemoteRequestGuard.IsAllowedHost(request.Host, _listenAddresses))
        {
            await WriteJsonAsync(stream, 403, new { ok = false, error = "Host 校验失败：请使用本机或局域网地址访问" });
            return;
        }
        if (!RemoteRequestGuard.IsAllowedOrigin(request.Origin, request.Host))
        {
            await WriteJsonAsync(stream, 403, new { ok = false, error = "跨站请求已被拒绝" });
            return;
        }
        if (request.Method is "POST" or "PUT" or "DELETE" or "PATCH" && !RemoteRequestGuard.IsJsonContentType(request.ContentType))
        {
            await WriteJsonAsync(stream, 415, new { ok = false, error = "请求格式不受支持（需要 Content-Type: application/json）" });
            return;
        }
        if (request.Method == "GET" && path == "/")
        {
            var html = request.HasQuery("legacy", "1")
                ? RemoteLegacyPage.Html
                : request.HasQuery("compat", "1")
                    ? RemoteLegacyPage.CompatHtml
                    : RemotePage.Html;
            await WriteResponseAsync(stream, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html));
            return;
        }
        if (request.Method == "GET" && path == "/favicon.ico")
        {
            try
            {
                var favicon = System.Windows.Application.GetResourceStream(
                    new Uri("pack://application:,,,/Assets/classpilot-favicon.ico"));
                if (favicon is not null)
                {
                    using var buffer = new MemoryStream();
                    await favicon.Stream.CopyToAsync(buffer);
                    await WriteResponseAsync(stream, 200, "image/x-icon", buffer.ToArray());
                    return;
                }
            }
            catch { /* 回退 204 */ }
            await WriteResponseAsync(stream, 204, "text/plain", Array.Empty<byte>());
            return;
        }
        if (request.Method == "POST" && path == "/api/pair")
        {
            await HandlePairAsync(stream, request);
            return;
        }
        if (request.Method == "GET" && path == "/api/state")
        {
            var session = FindSession(request.Token);
            if (session is null) { await WriteJsonAsync(stream, 401, new { ok = false, error = "未配对或登录已过期" }); return; }
            session.LastSeen = DateTime.Now;
            await WriteJsonAsync(stream, 200, BuildState(session));
            return;
        }
        if (request.Method == "POST" && path == "/api/action")
        {
            await HandleActionAsync(stream, request);
            return;
        }
        if (path.StartsWith("/api/messages", StringComparison.Ordinal) || path.StartsWith("/api/files", StringComparison.Ordinal))
        {
            await HandleMessageRouteAsync(stream, request);
            return;
        }
        await WriteJsonAsync(stream, 404, new { ok = false, error = "未知请求" });
    }

    private async Task HandleMessageRouteAsync(NetworkStream stream, HttpRequest request)
    {
        var session = FindSession(request.Token);
        if (session is null) { await WriteJsonAsync(stream, 401, new { ok = false, error = "未配对或登录已过期" }); return; }
        session.LastSeen = DateTime.Now;
        var path = request.Path;
        try
        {
            if (request.Method == "GET" && path == "/api/messages")
            {
                long.TryParse(request.GetQuery("after"), out var after);
                var list = Messages.GetAfterForClient(after, session.ClientId, 200, session.ReceivesTeacherRelay);
                await WriteJsonAsync(stream, 200, new
                {
                    ok = true,
                    historyLimit = Messages.HistoryLimit,
                    messages = list.Select(m => new
                    {
                        id = m.Id, direction = m.Direction, sender = m.Sender, senderId = m.SenderId, text = m.Text,
                        time = m.Time.ToString("yyyy-MM-dd HH:mm:ss"), attachmentId = m.AttachmentId,
                        attachmentName = m.AttachmentName, attachmentSize = m.AttachmentSize,
                        toAll = m.ToAll || (m.Direction == "out" && m.RecipientIds.Count == 0)
                    })
                });
                return;
            }
            if (request.Method == "POST" && path == "/api/messages")
            {
                string? text = null;
                using (var doc = JsonDocument.Parse(request.Body))
                    if (doc.RootElement.TryGetProperty("text", out var t)) text = t.GetString();
                text = (text ?? "").Trim();
                if (text.Length == 0) { await WriteJsonAsync(stream, 400, new { ok = false, error = "消息不能为空" }); return; }
                if (text.Length > 4000) text = text[..4000];
                var msg = Messages.AddIncoming(text, session.DisplayName, senderId: session.ClientId);
                await WriteJsonAsync(stream, 200, new { ok = true, id = msg.Id });
                return;
            }
            if (request.Method == "POST" && path == "/api/files/begin")
            {
                string name = "file"; long size = 0;
                using (var doc = JsonDocument.Parse(request.Body))
                {
                    if (doc.RootElement.TryGetProperty("name", out var n)) name = n.GetString() ?? "file";
                    if (doc.RootElement.TryGetProperty("size", out var s)) long.TryParse(s.ToString(), out size);
                }
                var uploadId = Messages.BeginUpload(name, size);
                await WriteJsonAsync(stream, 200, new { ok = true, uploadId });
                return;
            }
            if (request.Method == "POST" && path == "/api/files/chunk")
            {
                string? uploadId = null; byte[] data = Array.Empty<byte>();
                using (var doc = JsonDocument.Parse(request.Body))
                {
                    if (doc.RootElement.TryGetProperty("uploadId", out var u)) uploadId = u.GetString();
                    if (doc.RootElement.TryGetProperty("data", out var d)) data = Convert.FromBase64String(d.GetString() ?? "");
                }
                if (string.IsNullOrWhiteSpace(uploadId)) { await WriteJsonAsync(stream, 400, new { ok = false, error = "缺少 uploadId" }); return; }
                var received = Messages.AppendChunk(uploadId, data);
                if (received < 0) { await WriteJsonAsync(stream, 400, new { ok = false, error = "上传任务不存在或已过期" }); return; }
                await WriteJsonAsync(stream, 200, new { ok = true, received });
                return;
            }
            if (request.Method == "POST" && path == "/api/files/finish")
            {
                string? uploadId = null; string? text = null;
                using (var doc = JsonDocument.Parse(request.Body))
                {
                    if (doc.RootElement.TryGetProperty("uploadId", out var u)) uploadId = u.GetString();
                    if (doc.RootElement.TryGetProperty("text", out var t)) text = t.GetString();
                }
                if (string.IsNullOrWhiteSpace(uploadId)) { await WriteJsonAsync(stream, 400, new { ok = false, error = "缺少 uploadId" }); return; }
                var msg = Messages.FinishUpload(uploadId, session.DisplayName, text ?? "", session.ClientId);
                await WriteJsonAsync(stream, 200, new { ok = true, id = msg.Id });
                return;
            }
            if (request.Method == "GET" && path == "/api/files/get")
            {
                var id = request.GetQuery("id");
                long.TryParse(request.GetQuery("offset"), out var offset);
                if (!int.TryParse(request.GetQuery("count"), out var count)) count = 512 * 1024;
                if (!Messages.TryReadAttachment(id, offset, count, out var data, out var total, out var name, session.ClientId, session.ReceivesTeacherRelay))
                { await WriteJsonAsync(stream, 404, new { ok = false, error = "附件不存在" }); return; }
                await WriteJsonAsync(stream, 200, new
                {
                    ok = true, name, total, offset, eof = offset + data.Length >= total,
                    data = Convert.ToBase64String(data)
                });
                return;
            }
            await WriteJsonAsync(stream, 404, new { ok = false, error = "未知消息请求" });
        }
        catch (Exception ex)
        {
            await WriteJsonAsync(stream, 400, new { ok = false, error = ex.Message });
        }
    }

    private async Task HandlePairAsync(NetworkStream stream, HttpRequest request)
    {
        // v1.15（R3）：按来源 IP 的配对尝试限流（每分钟 10 次）。配对码/永久码都只有 6 位数字，
        // 必须限制猜测速度；超限返回 429 JSON（中继侧的限流见 relay/server.js）。
        if (!_pairLimiter.TryAcquire(request.RateKey, DateTime.UtcNow))
        {
            await WriteJsonAsync(stream, 429, new { ok = false, error = "配对尝试过于频繁，请稍后再试", reason = "rate_limited" },
                new Dictionary<string, string> { ["Retry-After"] = "60" });
            return;
        }

        string? code = null;
        string? clientId = null;
        string? clientName = null;
        string? clientType = null;
        try
        {
            using var doc = JsonDocument.Parse(request.Body);
            if (doc.RootElement.TryGetProperty("code", out var codeEl)) code = codeEl.GetString();
            if (doc.RootElement.TryGetProperty("clientId", out var cidEl)) clientId = cidEl.GetString();
            if (doc.RootElement.TryGetProperty("clientName", out var cnEl)) clientName = cnEl.GetString();
            if (doc.RootElement.TryGetProperty("clientType", out var ctEl)) clientType = ctEl.GetString();
        }
        catch (JsonException) { /* fallthrough */ }

        if (!RemotePairCodes.IsWellFormed(code))
        {
            await WriteJsonAsync(stream, 400, new { ok = false, error = "配对码格式不对（6 位数字）" });
            return;
        }

        SessionEntry? created = null;
        lock (_gate)
        {
            Cleanup();
            if (_pairs.TryGetValue(code!.Trim(), out var pair))
            {
                if (pair.ExpiresAt < DateTime.Now)
                {
                    _pairs.Remove(code.Trim());
                }
                else
                {
                    _pairs.Remove(code.Trim());
                    var token = Guid.NewGuid().ToString("N");
                    created = new SessionEntry(pair.Role, token, request.RemoteIp, clientId: clientId, clientName: clientName, clientType: clientType);
                    _sessions[token] = created;
                }
            }
        }

        if (created is null)
        {
            var permanent = PermanentKeys.FindByCode(code);
            if (permanent is not null)
            {
                var token = Guid.NewGuid().ToString("N");
                created = new SessionEntry(RemoteRole.Manager, token, request.RemoteIp, permanent, clientId, clientName, clientType);
                lock (_gate) _sessions[token] = created;
            }
        }

        if (created is null)
        {
            // reason=pair_invalid 明确告诉远端：这是被主端明确拒绝的失效码/永久密钥，
            // 而不是主端暂时不可用（503/504/超时），远端据此决定是否清除保存的永久密钥。
            await WriteJsonAsync(stream, 401, new { ok = false, error = "配对码无效或已过期，请在ClassPilot上重新生成", reason = "pair_invalid" });
            return;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        await WriteJsonAsync(stream, 200, new
        {
            ok = true,
            token = created.Token,
            role = created.Role.ToString(),
            roleName = RemoteRoles.ToChinese(created.Role),
            ownerName = created.OwnerName,
            greeting = created.OwnerName.Length > 0 ? $"您好，{created.OwnerName}！" : "",
            clientId = created.ClientId,
            clientName = created.ClientName,
            permanent = created.HasPermanentKey,
            teacherRelay = created.ReceivesTeacherRelay,
            url = Url
        });
    }

    private async Task HandleActionAsync(NetworkStream stream, HttpRequest request)
    {
        string? action = null;
        var session = FindSession(request.Token);
        if (session is null)
        {
            await WriteJsonAsync(stream, 401, new { ok = false, error = "未配对或登录已过期" });
            return;
        }
        session.LastSeen = DateTime.Now;
        JsonDocument? doc = null;
        try
        {
            doc = JsonDocument.Parse(request.Body);
            if (doc.RootElement.TryGetProperty("action", out var actionEl)) action = actionEl.GetString();
        }
        catch (JsonException) { /* fallthrough */ }

        if (string.IsNullOrWhiteSpace(action) || !RemotePolicy.IsActionAllowed(session.Role, action!))
        {
            await WriteJsonAsync(stream, 403, new { ok = false, error = "当前角色没有这个权限" });
            doc?.Dispose();
            return;
        }

        string message;
        try
        {
            message = ExecuteAction(session, action!, doc.RootElement);
        }
        catch (Exception ex)
        {
            Log.Warn($"手机遥控动作 {action} 失败：{ex.Message}");
            await WriteJsonAsync(stream, 500, new { ok = false, error = ex.Message });
            doc?.Dispose();
            return;
        }
        doc?.Dispose();
        await WriteJsonAsync(stream, 200, new
        {
            ok = true,
            message,
            state = BuildState(session)
        });
    }

    private string ExecuteAction(SessionEntry session, string action, JsonElement body)
    {
        var role = session.Role;
        int IntProperty(string name, int fallback = 0) =>
            body.TryGetProperty(name, out var el) && el.TryGetInt32(out var v) ? v : fallback;
        string? StringProperty(string name) =>
            body.TryGetProperty(name, out var el) ? el.GetString() : null;
        bool BoolProperty(string name) =>
            body.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;

        switch (action)
        {
            case "pick":
            {
                var result = OnUi(() => AppServices.Current.Picker.Pick());
                return $"抽中：{result.Student.DisplayName}";
            }
            case "timer.start":
            {
                var minutes = Math.Clamp(IntProperty("minutes", 5), 1, 120);
                OnUi(() => AppServices.Current.Timers.StartCountdown(TimeSpan.FromMinutes(minutes)));
                return $"倒计时 {minutes} 分钟已开始";
            }
            case "timer.stopwatch":
                OnUi(() => AppServices.Current.Timers.StartStopwatch());
                return "正计时已开始";
            case "timer.cancel":
                OnUi(() => AppServices.Current.Timers.Cancel());
                return "计时已取消";
            case "pet.show":
                OnUi(() => { AppServices.Current.Settings.Update(s => s.HidePet = false); AppServices.Current.Clock.Refresh(); });
                return "已显示宠物";
            case "pet.hide":
                OnUi(() => { AppServices.Current.Settings.Update(s => s.HidePet = true); AppServices.Current.Clock.Refresh(); });
                return "已隐藏宠物";
            case "table.show":
                OnUi(() => { AppServices.Current.Settings.Update(s => s.ShowTimetablePanel = true); AppServices.Current.Clock.Refresh(); });
                return "已显示课表";
            case "table.hide":
                OnUi(() => { AppServices.Current.Settings.Update(s => s.ShowTimetablePanel = false); AppServices.Current.Clock.Refresh(); });
                return "已隐藏课表";
            case "notice.send":
            {
                var text = StringProperty("text")?.Trim() ?? "";
                var mode = StringProperty("mode") ?? "bubble";
                var seconds = Math.Clamp(IntProperty("seconds", 10), 1, 300);
                var signature = StringProperty("signature")?.Trim() ?? "";
                var recipient = StringProperty("recipient")?.Trim() ?? "";
                if (string.IsNullOrEmpty(text)) throw new InvalidOperationException("传旨内容不能为空");
                if (string.IsNullOrEmpty(signature)) throw new InvalidOperationException("传旨必须填写署名");
                if (string.IsNullOrEmpty(recipient)) throw new InvalidOperationException("传旨必须选择收件人");
                if (text.Length > 200) text = text[..200];
                if (signature.Length > 24) signature = signature[..24];
                if (recipient.Length > 24) recipient = recipient[..24];
                var display = $"{text}\n\n—— {signature}\n致：{recipient}";
                if (mode == "banner")
                {
                    OnUi(() =>
                    {
                        var window = new RemoteDecreeWindow(display, seconds);
                        window.Show();
                    });
                    return $"已全屏传旨给{recipient}（{seconds} 秒）";
                }
                OnUi(() =>
                {
                    AppServices.Current.Notices.ShowToast(new ClassPilot.Core.Abstractions.NoticeToast
                    {
                        Title = $"传旨 · {signature}",
                        Message = $"{text}（致 {recipient}）",
                        Kind = ClassPilot.Core.Abstractions.NoticeToastKind.Generic,
                        HoldMilliseconds = Math.Clamp(seconds, 1, 120) * 1000
                    });
                });
                return $"已发送气泡传旨给{recipient}（{seconds} 秒）";
            }
            case "auth.delete-self":
            {
                if (!session.HasPermanentKey) throw new InvalidOperationException("当前不是永久授权登录");
                if (session.IsDeveloper) throw new InvalidOperationException("开发者的永久密码不可删除");
                if (!PermanentKeys.Delete(session.KeyId))
                    throw new InvalidOperationException("删除失败（可能已被删除）");
                RevokeSessionsForKey(session.KeyId);
                return "已删除你的永久授权密码，当前登录已失效";
            }
            case "auth.delete-key":
            {
                if (!session.CanDeleteOtherKeys) throw new InvalidOperationException("只有班主任或开发者可以删除其他永久密码");
                var id = StringProperty("id")?.Trim() ?? "";
                if (PermanentAccessStore.IsDeveloperId(id)) throw new InvalidOperationException("开发者的永久密码不可删除");
                if (!PermanentKeys.Delete(id)) throw new InvalidOperationException("永久密码不存在或已删除");
                RevokeSessionsForKey(id);
                return "已删除该永久授权密码";
            }
            case "timetable.set":
            {
                var periodIndex = IntProperty("periodIndex");
                var course = StringProperty("course")?.Trim() ?? "";
                var cancel = BoolProperty("cancel");
                if (periodIndex <= 0) throw new InvalidOperationException("节次无效");
                OnUi(() =>
                {
                    var svc = AppServices.Current;
                    var date = DateOnly.FromDateTime(DateTime.Now);
                    var ov = svc.Timetable.GetOverride(date) ?? new DayOverride { Date = date };
                    ov.Date = date;
                    if (cancel)
                    {
                        ov.CancelledPeriods.Add(periodIndex);
                        ov.CourseReplacements.Remove(periodIndex);
                    }
                    else
                    {
                        ov.CancelledPeriods.Remove(periodIndex);
                        if (string.IsNullOrEmpty(course)) ov.CourseReplacements.Remove(periodIndex);
                        else ov.CourseReplacements[periodIndex] = course;
                    }
                    if (ov.IsEmpty) svc.Timetable.RemoveOverride(date);
                    else svc.Timetable.SetOverride(ov);
                    svc.Clock.Refresh();
                });
                return cancel ? $"第 {periodIndex} 节已取消" : $"第 {periodIndex} 节已改为“{course}”";
            }
            case "timetable.clear":
            {
                OnUi(() =>
                {
                    var svc = AppServices.Current;
                    var date = DateOnly.FromDateTime(DateTime.Now);
                    var ov = svc.Timetable.GetOverride(date);
                    if (ov is null) return;
                    ov.CourseReplacements.Clear();
                    ov.CancelledPeriods.Clear();
                    if (ov.IsEmpty) svc.Timetable.RemoveOverride(date);
                    else svc.Timetable.SetOverride(ov);
                    svc.Clock.Refresh();
                });
                return "已清除今天的临时调课";
            }
            case "refresh":
                OnUi(() => AppServices.Current.Clock.Refresh());
                return "已刷新";
            default:
                throw new InvalidOperationException("不支持的操作");
        }
    }

    private object BuildState(SessionEntry session)
    {
        var role = session.Role;
        return OnUi(() =>
        {
            var svc = AppServices.Current;
            var snapshot = svc.Clock.Current;
            var settings = svc.Settings.Current;
            var today = DateOnly.FromDateTime(DateTime.Now);
            var overrides = svc.Timetable.GetOverride(today);
            return new
            {
                ok = true,
                role = role.ToString(),
                roleName = RemoteRoles.ToChinese(role),
                now = DateTime.Now.ToString("HH:mm:ss"),
                greeting = session.OwnerName.Length > 0
                    ? $"您好，{session.OwnerName}！"
                    : $"您好，{RemoteRoles.ToChinese(role)}！",
                ownerName = session.OwnerName,
                subject = session.Subject,
                isClassTeacher = session.IsClassTeacher,
                isDeveloper = session.IsDeveloper,
                hasPermanentKey = session.HasPermanentKey,
                ownKeyId = session.KeyId,
                canDeleteOtherKeys = session.CanDeleteOtherKeys,
                phase = PhaseName(snapshot.Phase),
                current = Occurrence(snapshot.Current),
                next = Occurrence(snapshot.Next),
                untilCurrentEnd = Seconds(snapshot.UntilCurrentEnd),
                untilNextStart = Seconds(snapshot.UntilNextStart),
                untilSchoolEnd = Seconds(snapshot.UntilSchoolEnd),
                periodsRemaining = snapshot.PeriodsRemaining,
                today = snapshot.Today.Select(Occurrence).ToArray(),
                timer = svc.Timers.Current is { } timer
                    ? new { running = true, display = timer.DisplayText, kind = timer.Kind.ToString() }
                    : null,
                hidePet = settings.HidePet,
                showTable = settings.ShowTimetablePanel,
                hasTodayOverride = overrides is not null && !overrides.IsEmpty,
                canControl = RemoteRoles.CanControl(role),
                canModifyTimetable = RemoteRoles.CanModifyTimetable(role),
                duty = BuildDuty(),
                canSendDecree = RemoteRoles.CanModifyTimetable(role),
                students = ActiveRosterNames(),
                permanentKeys = session.CanDeleteOtherKeys ? PermanentKeyList() : null
            };
        })!;
    }

    private static string[] ActiveRosterNames()
    {
        try
        {
            var roster = AppServices.Current.Rosters.Active;
            return roster?.Students.Where(s => s.IsValid).Select(s => s.DisplayName).ToArray()
                   ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private object[] PermanentKeyList()
    {
        var list = PermanentKeys.Snapshot().Select(k => (object)new
        {
            id = k.Id,
            ownerName = k.OwnerName,
            subject = k.Subject,
            isClassTeacher = k.IsClassTeacher,
            createdAt = k.CreatedAt.ToString("MM-dd HH:mm"),
            isDeveloper = false
        }).ToList();
        list.Add(new
        {
            id = PermanentAccessStore.DeveloperId,
            ownerName = PermanentAccessStore.DeveloperName,
            subject = "",
            isClassTeacher = true,
            createdAt = "固定",
            isDeveloper = true
        });
        return list.ToArray();
    }

    private static object? BuildDuty()
    {
        try
        {
            var duty = AppServices.Current.Duty.GetSchedule(DateOnly.FromDateTime(DateTime.Now));
            return new
            {
                mode = duty.Mode.ToString(),
                group = duty.GroupName ?? "",
                paused = duty.IsPaused,
                summary = duty.Summary,
                lines = duty.PanelLines,
                tasks = duty.Tasks.Select(t => new
                {
                    name = t.TaskName,
                    members = t.MembersText,
                    top = t.IsTopTask
                }).ToArray()
            };
        }
        catch
        {
            return null;
        }
    }

    private static object? Occurrence(CourseOccurrence? occurrence) => occurrence is null ? null : new
    {
        index = occurrence.PeriodIndex,
        name = occurrence.PeriodName,
        course = occurrence.Course,
        display = occurrence.CourseDisplay,
        start = occurrence.Start.ToString("HH:mm"),
        end = occurrence.End.ToString("HH:mm"),
        status = occurrence.Status.ToString()
    };

    private static int? Seconds(TimeSpan? value) =>
        value is null ? null : Math.Max(0, (int)Math.Ceiling(value.Value.TotalSeconds));

    private static string PhaseName(SchedulePhase phase) => phase switch
    {
        SchedulePhase.BeforeSchool => "上课前",
        SchedulePhase.InClass => "上课中",
        SchedulePhase.Break => "课间",
        SchedulePhase.LunchBreak => "午休",
        SchedulePhase.AfterSchool => "放学后",
        SchedulePhase.NoTimetable => "无课表",
        _ => phase.ToString()
    };

    private SessionEntry? FindSession(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        lock (_gate)
        {
            Cleanup();
            if (!_sessions.TryGetValue(token, out var session)) return null;
            if (DateTime.Now - session.LastSeen > SessionLifetime)
            {
                _sessions.Remove(token);
                return null;
            }
            return session;
        }
    }

    private void Cleanup()
    {
        var now = DateTime.Now;
        foreach (var code in _pairs.Where(p => p.Value.ExpiresAt < now).Select(p => p.Key).ToList())
            _pairs.Remove(code);
        foreach (var token in _sessions.Where(s => now - s.Value.LastSeen > SessionLifetime)
                     .Select(s => s.Key).ToList())
            _sessions.Remove(token);
    }

    private static T OnUi<T>(Func<T> func)
    {
        var app = Application.Current;
        if (app is null || app.Dispatcher.CheckAccess()) return func();
        return app.Dispatcher.Invoke(func);
    }

    private static void OnUi(Action action)
    {
        var app = Application.Current;
        if (app is null || app.Dispatcher.CheckAccess()) { action(); return; }
        app.Dispatcher.Invoke(action);
    }

    private static async Task WriteJsonAsync(NetworkStream stream, int status, object payload,
        IReadOnlyDictionary<string, string>? extraHeaders = null)
    {
        var json = JsonSerializer.Serialize(payload);
        await WriteResponseAsync(stream, status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), extraHeaders);
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int status, string contentType, byte[] body,
        IReadOnlyDictionary<string, string>? extraHeaders = null)
    {
        var reason = status switch
        {
            200 => "OK", 204 => "No Content", 400 => "Bad Request",
            401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found",
            415 => "Unsupported Media Type", 429 => "Too Many Requests",
            500 => "Internal Server Error", _ => "OK"
        };
        var header = new StringBuilder()
            .Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n")
            .Append("Content-Type: ").Append(contentType).Append("\r\n")
            .Append("Content-Length: ").Append(body.Length).Append("\r\n")
            .Append("Cache-Control: no-store\r\n")
            .Append("Connection: close\r\n");
        if (extraHeaders is not null)
            foreach (var pair in extraHeaders) header.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
        header.Append("\r\n");
        var headerBytes = Encoding.ASCII.GetBytes(header.ToString());
        await stream.WriteAsync(headerBytes);
        if (body.Length > 0) await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    private sealed record PairEntry(RemoteRole Role, DateTime ExpiresAt);

    private sealed class SessionEntry
    {
        public SessionEntry(RemoteRole role, string token, string ip, PermanentAccessKey? permanent = null,
            string? clientId = null, string? clientName = null, string? clientType = null)
        {
            Role = role;
            Token = token;
            Ip = ip;
            ClientId = NormalizeClientId(clientId, token);
            ClientName = NormalizeClientName(clientName);
            ClientType = NormalizeClientType(clientType);
            CreatedAt = DateTime.Now;
            LastSeen = DateTime.Now;
            KeyId = permanent?.Id ?? "";
            OwnerName = permanent?.OwnerName ?? "";
            Subject = permanent?.Subject ?? "";
            IsClassTeacher = permanent?.IsClassTeacher == true;
            IsDeveloper = PermanentAccessStore.IsDeveloperId(permanent?.Id);
        }

        public RemoteRole Role { get; }
        public string Token { get; }
        public string Ip { get; }
        /// <summary>远端自报的稳定客户端 ID；旧客户端未上报时退化为本次会话 token。</summary>
        public string ClientId { get; }
        public string ClientName { get; }
        public string ClientType { get; }
        public DateTime CreatedAt { get; }
        public DateTime LastSeen { get; set; }
        public string KeyId { get; }
        public string OwnerName { get; }
        public string Subject { get; }
        public bool IsClassTeacher { get; }
        public bool IsDeveloper { get; }
        public bool HasPermanentKey => !string.IsNullOrEmpty(KeyId);
        public bool CanDeleteOtherKeys => IsDeveloper || IsClassTeacher;
        /// <summary>v1.13.0：使用永久密钥登录的老师单文件客户端，同时接收所有学生发给主端的来信。</summary>
        public bool ReceivesTeacherRelay => HasPermanentKey && string.Equals(ClientType, "windows-remote", StringComparison.Ordinal);
        public string DisplayName
        {
            get
            {
                var baseName = string.IsNullOrWhiteSpace(OwnerName) ? RemoteRoles.ToChinese(Role) : OwnerName;
                if (string.IsNullOrWhiteSpace(ClientName) || ClientName == baseName) return baseName;
                return baseName + " · " + ClientName;
            }
        }

        private static string NormalizeClientId(string? raw, string token)
        {
            var value = (raw ?? "").Trim();
            if (value.Length is > 0 and <= 64 &&
                value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                return value;
            return "legacy:" + token;
        }

        private static string NormalizeClientName(string? raw)
        {
            var value = new string((raw ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (value.Length > 40) value = value[..40];
            return value.Length == 0 ? "远端设备" : value;
        }

        private static string NormalizeClientType(string? raw)
        {
            var value = (raw ?? "").Trim().ToLowerInvariant();
            if (value.Length > 24) value = value[..24];
            return value is "windows-remote" or "web" ? value : "";
        }
    }
}

/// <summary>极简 HTTP/1.1 请求解析（只支持本项目移动端需要的 GET/POST）。</summary>
internal sealed class HttpRequest
{
    private const int MaxBodyBytes = 1024 * 1024;

    public string Method { get; private init; } = "GET";
    public string Path { get; private init; } = "/";
    public string Query { get; private init; } = "";
    public string? Token { get; private init; }
    /// <summary>展示用客户端地址：真实 IP，或“经中继 · 真实 IP”。</summary>
    public string RemoteIp { get; private init; } = "";
    /// <summary>限流用的真实来源 IP（经中继时取 X-Forwarded-For 首跳）。</summary>
    public string RateKey { get; private init; } = "";
    public bool ViaRelay { get; private init; }
    public IReadOnlyDictionary<string, string> Headers { get; private init; } = new Dictionary<string, string>();
    public string Host => Header("Host") ?? "";
    public string Origin => Header("Origin") ?? "";
    public string ContentType => Header("Content-Type") ?? "";
    public byte[] Body { get; private init; } = Array.Empty<byte>();

    public bool HasQuery(string key, string value) => string.Equals(QueryValue(Query, key), value, StringComparison.OrdinalIgnoreCase);
    public string GetQuery(string key) => QueryValue(Query, key) ?? "";
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;

    public static async Task<HttpRequest?> ReadAsync(NetworkStream stream, string peerIp = "", bool peerIsLoopback = false)
    {
        var buffer = new MemoryStream();
        var read = new byte[4096];
        var headerEnd = -1;
        while (headerEnd < 0)
        {
            var n = await stream.ReadAsync(read);
            if (n <= 0) return null;
            buffer.Write(read, 0, n);
            if (buffer.Length > MaxHeaderBytes) return null;
            var bytes = buffer.GetBuffer();
            headerEnd = IndexOfHeaderEnd(bytes, (int)buffer.Length);
        }

        var all = buffer.ToArray();
        var headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
        var lines = headerText.Split("\r\n");
        if (lines.Length == 0) return null;
        var parts = lines[0].Split(' ');
        if (parts.Length < 2) return null;
        var method = parts[0].ToUpperInvariant();
        var target = parts[1];
        var path = target;
        var query = "";
        var q = target.IndexOf('?');
        if (q >= 0)
        {
            path = target[..q];
            query = target[(q + 1)..];
        }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }
        var length = 0;
        if (headers.TryGetValue("Content-Length", out var lenText)) int.TryParse(lenText, out length);
        if (length < 0 || length > MaxBodyBytes) return null;
        var bodyStart = headerEnd + 4;
        var body = new byte[length];
        var already = all.Length - bodyStart;
        if (already > 0) Array.Copy(all, bodyStart, body, 0, Math.Min(already, length));
        var remaining = length - Math.Min(already, length);
        var offset = Math.Min(already, length);
        while (remaining > 0)
        {
            var n = await stream.ReadAsync(body.AsMemory(offset, remaining));
            if (n <= 0) break;
            offset += n;
            remaining -= n;
        }
        var token = headers.TryGetValue("X-ClassPilot-Token", out var headerToken) ? headerToken : QueryValue(query, "token");
        // v1.15（R3）：默认用 TcpClient 的远端地址；只有连接来自本机回环（本机中继）时才信任 X-Forwarded-For，
        // 防止局域网设备伪造该头。经中继的请求在会话列表显示“经中继 · 真实 IP”。
        var normalizedPeer = string.IsNullOrWhiteSpace(peerIp) ? "未知" : peerIp;
        var forwarded = FirstForwardedIp(headers.TryGetValue("X-Forwarded-For", out var xff) ? xff : null);
        var viaRelay = peerIsLoopback && forwarded is not null;
        var realIp = viaRelay ? forwarded! : normalizedPeer;
        return new HttpRequest
        {
            Method = method,
            Path = path,
            Query = query,
            Token = token,
            Body = body,
            Headers = headers,
            RemoteIp = viaRelay ? "经中继 · " + realIp : realIp,
            RateKey = realIp,
            ViaRelay = viaRelay
        };
    }

    private static string? FirstForwardedIp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var first = value.Split(',')[0].Trim();
        if (first.Length is < 2 or > 45) return null;
        return IPAddress.TryParse(first, out var ip) ? ip.ToString() : null;
    }

    private const int MaxHeaderBytes = 16 * 1024;

    private static int IndexOfHeaderEnd(byte[] bytes, int count)
    {
        for (var i = 0; i + 3 < count; i++)
        {
            if (bytes[i] == '\r' && bytes[i + 1] == '\n' && bytes[i + 2] == '\r' && bytes[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static string? QueryValue(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return null;
        foreach (var part in query.Split('&'))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            if (part[..eq] == key) return Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        return null;
    }
}
