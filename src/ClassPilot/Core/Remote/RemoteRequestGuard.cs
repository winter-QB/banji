using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ClassPilot.Core.Remote;

/// <summary>
/// v1.15：手机遥控 HTTP 服务的纯逻辑防护工具（便于单测）。
/// Host 校验用于防 DNS rebinding；Origin 校验拒绝跨站写请求；写操作要求 JSON。
/// 注意：Host 可以是本机实际监听地址；中继转发到主端时 Host 是 127.0.0.1:端口，也在允许范围内。
/// </summary>
public static class RemoteRequestGuard
{
    /// <summary>从 Host 头取出主机部分（去掉 :端口 与 IPv6 方括号）；格式非法返回 null。</summary>
    public static string? HostNameOf(string? hostHeader)
    {
        var value = (hostHeader ?? "").Trim();
        if (value.Length == 0) return null;
        // 只允许主机[:端口]；出现路径、空白、@ 等一律视为非法。
        if (value.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or '@' or '?' or '#')) return null;
        string host;
        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']');
            if (close <= 1) return null;
            host = value[1..close];
            var rest = value[(close + 1)..];
            if (rest.Length > 0 && (rest[0] != ':' || !int.TryParse(rest[1..], out _))) return null;
        }
        else
        {
            var colon = value.LastIndexOf(':');
            // 裸 IPv6（多个冒号）不合法，必须带方括号。
            if (colon >= 0 && value.IndexOf(':') != colon) return null;
            host = colon >= 0 ? value[..colon] : value;
            if (colon >= 0 && !int.TryParse(value[(colon + 1)..], out _)) return null;
        }
        host = host.Trim();
        return host.Length == 0 ? null : host;
    }

    /// <summary>Host 是否为受信来源：localhost、回环、私有局域网 IPv4、或本机实际监听地址。</summary>
    public static bool IsAllowedHost(string? hostHeader, IReadOnlyCollection<string>? localAddresses = null)
    {
        var host = HostNameOf(hostHeader);
        if (string.IsNullOrEmpty(host)) return false;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (!IPAddress.TryParse(host, out var ip)) return false;
        return IsTrustedAddress(ip, localAddresses);
    }

    /// <summary>
    /// Origin 校验（防跨站请求）：没有 Origin 头放行（同源 GET/POST 或旧客户端）；
    /// 带 Origin 时必须与 Host 同主机同端口（同源）。`Origin: null` 与跨站来源一律拒绝。
    /// 中继转发的请求不携带 Origin（RemoteRelayClient 不透传 Origin），因此不受影响。
    /// </summary>
    public static bool IsAllowedOrigin(string? originHeader, string? hostHeader)
    {
        if (string.IsNullOrWhiteSpace(originHeader)) return true;
        var originText = originHeader.Trim();
        if (originText.Equals("null", StringComparison.OrdinalIgnoreCase)) return false;
        if (!Uri.TryCreate(originText, UriKind.Absolute, out var origin)) return false;
        if (origin.Scheme != Uri.UriSchemeHttp && origin.Scheme != Uri.UriSchemeHttps) return false;

        var hostName = HostNameOf(hostHeader);
        if (string.IsNullOrEmpty(hostName)) return false;
        // 用同一套解析得到 Host 头里的主机与端口（缺省端口按 80 处理；中继/Funnel 场景不会带 Origin）。
        if (!Uri.TryCreate("http://" + hostHeader!.Trim() + "/", UriKind.Absolute, out var hostUri)) return false;
        if (!string.Equals(origin.DnsSafeHost, hostUri.DnsSafeHost, StringComparison.OrdinalIgnoreCase)) return false;
        return origin.Port == hostUri.Port;
    }

    /// <summary>写操作（POST 等）必须声明 application/json；现有网页与 Windows 远端均发送 JSON。</summary>
    public static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return false;
        var media = contentType.Split(';')[0].Trim();
        return media.Equals("application/json", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTrustedAddress(IPAddress? address, IReadOnlyCollection<string>? localAddresses = null)
    {
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            if (RemoteNetwork.IsPrivateLanIPv4(address)) return true;
            if (localAddresses is not null && localAddresses.Contains(address.ToString(), StringComparer.Ordinal)) return true;
            return false;
        }
        // IPv6：只额外放行链路本地/唯一本地地址（局域网直连场景），公网 IPv6 拒绝。
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal) return true;
            var b = address.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC; // fc00::/7 ULA
        }
        return false;
    }
}

/// <summary>v1.15：监听地址选择。默认只监听回环 + 私有局域网 IPv4，绝不监听 0.0.0.0（排除 Tailscale 100.64/10、公网网卡）。</summary>
public static class RemoteNetwork
{
    /// <summary>只认 RFC1918 私有 IPv4：10/8、172.16/12、192.168/16。100.64/10（Tailscale）与 169.254/16 不在其中。</summary>
    public static bool IsPrivateLanIPv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        if (b[0] == 10) return true;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
        if (b[0] == 192 && b[1] == 168) return true;
        return false;
    }

    /// <summary>当前可用的局域网 IPv4（私有地址，已按 192.168 → 10 → 172 排序，去重）。</summary>
    public static IReadOnlyList<string> GetLanIPv4()
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                            && n.NetworkInterfaceType is not NetworkInterfaceType.Loopback
                            && n.NetworkInterfaceType is not NetworkInterfaceType.Tunnel)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivateLanIPv4(a.Address))
                .Select(a => a.Address.ToString())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(Rank)
                .ThenBy(ip => ip, StringComparer.Ordinal)
                .ToList();
            return candidates;
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static int Rank(string ip) =>
        ip.StartsWith("192.168.", StringComparison.Ordinal) ? 0
        : ip.StartsWith("10.", StringComparison.Ordinal) ? 1 : 2;

    /// <summary>实际要监听的地址：127.0.0.1 + 每个局域网 IPv4；没有局域网地址时只监听 127.0.0.1。</summary>
    public static IReadOnlyList<IPAddress> GetListenAddresses()
    {
        var list = new List<IPAddress> { IPAddress.Loopback };
        foreach (var ip in GetLanIPv4())
            if (IPAddress.TryParse(ip, out var address)) list.Add(address);
        return list;
    }

    /// <summary>展示给手机扫码/输入的地址：首选局域网 IPv4，没有则返回 127.0.0.1（与实际监听一致）。</summary>
    public static string PreferredIPv4() => GetLanIPv4().FirstOrDefault() ?? "127.0.0.1";
}

/// <summary>
/// v1.15：配对尝试限流（内存滑动窗口，纯逻辑、可注入时间，便于单测）。
/// 6 位数字配对码/永久码只有 90 万种组合，必须限制同一来源 IP 每分钟的尝试次数（默认 10 次）。
/// </summary>
public sealed class PairAttemptLimiter
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<DateTime>> _attempts = new(StringComparer.Ordinal);
    private readonly int _limit;
    private readonly TimeSpan _window;

    public PairAttemptLimiter(int limit = 10, TimeSpan? window = null)
    {
        _limit = Math.Max(1, limit);
        _window = window ?? TimeSpan.FromSeconds(60);
    }

    public int Limit => _limit;
    public TimeSpan Window => _window;

    /// <summary>尝试占用一次配额：窗口内已达上限返回 false（调用方应返回 429）；否则记录本次尝试并返回 true。</summary>
    public bool TryAcquire(string? key, DateTime now)
    {
        var k = string.IsNullOrWhiteSpace(key) ? "unknown" : key!;
        lock (_gate)
        {
            if (!_attempts.TryGetValue(k, out var queue))
            {
                queue = new Queue<DateTime>();
                _attempts[k] = queue;
            }
            Prune(queue, now);
            if (queue.Count >= _limit) return false;
            queue.Enqueue(now);
            // 防止大量伪造来源 IP 让字典无限增长：键太多时清掉窗口外的旧键。
            if (_attempts.Count > 4096)
            {
                foreach (var pair in _attempts.ToList())
                {
                    Prune(pair.Value, now);
                    if (pair.Value.Count == 0) _attempts.Remove(pair.Key);
                }
            }
            return true;
        }
    }

    /// <summary>只查询是否已超限，不占用配额。</summary>
    public bool IsLimited(string? key, DateTime now)
    {
        var k = string.IsNullOrWhiteSpace(key) ? "unknown" : key!;
        lock (_gate)
        {
            if (!_attempts.TryGetValue(k, out var queue)) return false;
            Prune(queue, now);
            if (queue.Count == 0) { _attempts.Remove(k); return false; }
            return queue.Count >= _limit;
        }
    }

    public void Reset()
    {
        lock (_gate) _attempts.Clear();
    }

    private void Prune(Queue<DateTime> queue, DateTime now)
    {
        while (queue.Count > 0 && now - queue.Peek() >= _window) queue.Dequeue();
    }
}
