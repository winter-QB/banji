using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Settings;

namespace ClassPilot.Core.Ai;

/// <summary>v1.15：DeepSeek API“测试连接”的结果（中文说明，UI 直接显示）。</summary>
public sealed class AiConnectionTestResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>
/// v1.15：DeepSeek / OpenAI 兼容 API 的安全辅助（纯逻辑优先，便于单测）：
/// - Base URL 校验：只允许 https；http 仅允许本机地址（localhost / 127.0.0.1 / ::1）；
/// - API Key 存储：Windows DPAPI（CryptProtectData/CryptUnprotectData，P/Invoke，不新增 NuGet），
///   settings.json 里存 "dpapi:&lt;base64&gt;"；读取时兼容旧版明文；
/// - 日志脱敏 / HTTP 失败中文原因 / 测试连接（GET /models 最小请求）。
/// 任何路径都不会把 Key 或 Authorization 头写入日志。
/// </summary>
public static class AiApiSecurity
{
    /// <summary>settings.json 中 DPAPI 密文的前缀。</summary>
    public const string ProtectedPrefix = "dpapi:";

    // 附加熵：把密文绑定到 ClassPilot 的 API Key 用途（同一 Windows 用户下其他程序不能直接拿去解密）。
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ClassPilot.AI.ApiKey.v1");

    private const int CryptProtectUiForbidden = 0x1;
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(15);

    private static readonly HttpClient TestHttp = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    // =========================================================================
    // Base URL 校验
    // =========================================================================

    /// <summary>校验 API Base URL：仅 http/https；http 只允许本机回环地址；不允许内嵌账号密码或查询串。</summary>
    public static bool ValidateBaseUrl(string? baseUrl, out string message)
    {
        message = "";
        var raw = (baseUrl ?? "").Trim();
        if (raw.Length == 0)
        {
            message = "API Base URL 不能为空";
            return false;
        }
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
        {
            message = "API Base URL 格式不正确（示例：https://api.deepseek.com/v1）";
            return false;
        }
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            message = "API Base URL 只支持 http/https（远程地址必须用 https）；已拒绝其他协议";
            return false;
        }
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            message = "API Base URL 不能包含用户名或密码";
            return false;
        }
        if (uri.Scheme == Uri.UriSchemeHttp && !IsLoopbackHost(uri.Host))
        {
            message = "出于安全考虑，http 只允许本机地址（localhost / 127.0.0.1 / ::1）；远程地址请使用 https";
            return false;
        }
        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            message = "API Base URL 不应包含查询参数或 # 片段";
            return false;
        }
        return true;
    }

    private static bool IsLoopbackHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
        var trimmed = host.Trim('[', ']');
        return IPAddress.TryParse(trimmed, out var ip) && IPAddress.IsLoopback(ip);
    }

    /// <summary>去掉首尾空白与末尾斜杠（只做规范化，不代替校验）。</summary>
    public static string NormalizeBaseUrl(string? baseUrl)
        => (baseUrl ?? "").Trim().TrimEnd('/');

    /// <summary>把基地址和接口路径拼起来，例如 BuildEndpoint("https://api.deepseek.com/v1", "/models")。</summary>
    public static string BuildEndpoint(string? baseUrl, string relativePath)
    {
        var root = NormalizeBaseUrl(baseUrl);
        var path = (relativePath ?? "").Trim();
        if (path.Length == 0) return root;
        if (!path.StartsWith('/')) path = "/" + path;
        return root + path;
    }

    // =========================================================================
    // API Key：DPAPI 加密存储（dpapi:<base64>）
    // =========================================================================

    public static bool IsProtected(string? stored)
        => !string.IsNullOrEmpty(stored) && stored.TrimStart().StartsWith(ProtectedPrefix, StringComparison.Ordinal);

    /// <summary>当前存储的 Key 是否可用（旧版明文或能成功解密的 dpapi 密文）。</summary>
    public static bool HasUsableApiKey(string? stored)
    {
        var key = UnprotectApiKey(stored);
        return !string.IsNullOrWhiteSpace(key);
    }

    /// <summary>
    /// 把明文 API Key 加密成 "dpapi:&lt;base64&gt;"；空串返回空串；已是密文则原样返回。
    /// 非 Windows 或 DPAPI 失败时回退为明文（不抛异常，由调用方决定是否接受）。
    /// </summary>
    public static string ProtectApiKey(string? plain)
    {
        var key = (plain ?? "").Trim();
        if (key.Length == 0) return "";
        if (IsProtected(key)) return key;
        if (!OperatingSystem.IsWindows()) return key;
        try
        {
            var cipher = DpapiProtect(Encoding.UTF8.GetBytes(key));
            return ProtectedPrefix + Convert.ToBase64String(cipher);
        }
        catch (Exception ex)
        {
            // 只记录异常类型，绝不记录 Key 本身
            Log.Warn("API Key 加密失败（回退为明文存储，请检查系统 DPAPI 是否可用）：" + ex.GetType().Name);
            return key;
        }
    }

    /// <summary>
    /// 读取 API Key：旧版明文原样返回；"dpapi:&lt;base64&gt;" 解密后返回；
    /// 解密失败（换机器/换用户/密文损坏）返回空串并只记录异常类型，不抛异常。
    /// </summary>
    public static string UnprotectApiKey(string? stored)
    {
        var value = (stored ?? "").Trim();
        if (value.Length == 0) return "";
        if (!IsProtected(value)) return value; // 兼容旧版明文
        if (!OperatingSystem.IsWindows()) return "";
        try
        {
            var cipher = Convert.FromBase64String(value[ProtectedPrefix.Length..]);
            var plain = DpapiUnprotect(cipher);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex)
        {
            Log.Warn("API Key 解密失败（密文可能来自其他 Windows 用户/机器，或已损坏），请在 AI 服务设置里重新填写：" + ex.GetType().Name);
            return "";
        }
    }

    private static byte[] DpapiProtect(byte[] data)
    {
        var inputPtr = IntPtr.Zero;
        var entropyPtr = IntPtr.Zero;
        var output = new DataBlob();
        try
        {
            inputPtr = Marshal.AllocHGlobal(Math.Max(1, data.Length));
            Marshal.Copy(data, 0, inputPtr, data.Length);
            entropyPtr = Marshal.AllocHGlobal(Entropy.Length);
            Marshal.Copy(Entropy, 0, entropyPtr, Entropy.Length);
            var input = new DataBlob { cbData = data.Length, pbData = inputPtr };
            var entropy = new DataBlob { cbData = Entropy.Length, pbData = entropyPtr };
            if (!CryptProtectData(ref input, "ClassPilot AI API Key", ref entropy, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, out output))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return CopyBlob(output);
        }
        finally
        {
            if (inputPtr != IntPtr.Zero) Marshal.FreeHGlobal(inputPtr);
            if (entropyPtr != IntPtr.Zero) Marshal.FreeHGlobal(entropyPtr);
            if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
        }
    }

    private static byte[] DpapiUnprotect(byte[] data)
    {
        var inputPtr = IntPtr.Zero;
        var entropyPtr = IntPtr.Zero;
        var output = new DataBlob();
        try
        {
            inputPtr = Marshal.AllocHGlobal(Math.Max(1, data.Length));
            Marshal.Copy(data, 0, inputPtr, data.Length);
            entropyPtr = Marshal.AllocHGlobal(Entropy.Length);
            Marshal.Copy(Entropy, 0, entropyPtr, Entropy.Length);
            var input = new DataBlob { cbData = data.Length, pbData = inputPtr };
            var entropy = new DataBlob { cbData = Entropy.Length, pbData = entropyPtr };
            if (!CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, out output))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return CopyBlob(output);
        }
        finally
        {
            if (inputPtr != IntPtr.Zero) Marshal.FreeHGlobal(inputPtr);
            if (entropyPtr != IntPtr.Zero) Marshal.FreeHGlobal(entropyPtr);
            if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
        }
    }

    private static byte[] CopyBlob(DataBlob blob)
    {
        var result = new byte[Math.Max(0, blob.cbData)];
        if (result.Length > 0) Marshal.Copy(blob.pbData, result, 0, result.Length);
        return result;
    }

    // =========================================================================
    // 日志脱敏 / HTTP 失败中文原因
    // =========================================================================

    /// <summary>
    /// 日志脱敏：替换掉已知的 Key 原文，并用规则遮住 Bearer xxx / sk-xxx / api_key=xxx 之类片段，最长 300 字。
    /// </summary>
    public static string RedactSecret(string? text, string? secret)
    {
        var value = text ?? "";
        var key = (secret ?? "").Trim();
        if (key.Length >= 4) value = value.Replace(key, "***", StringComparison.Ordinal);
        value = Regex.Replace(value, @"(?i)(bearer\s+)[^\s""',;]+", "$1***");
        value = Regex.Replace(value, @"(?i)(sk-)[A-Za-z0-9_\-]{6,}", "$1***");
        value = Regex.Replace(value, @"(?i)((?:api[_-]?key|authorization|token)\s*[=:]\s*)[^\s""',;]+", "$1***");
        return value.Length > 300 ? value[..300] + "…" : value;
    }

    private static string CleanDetail(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var oneLine = Regex.Replace(text.Trim(), @"\s+", " ");
        return oneLine.Length > 120 ? oneLine[..120] + "…" : oneLine;
    }

    /// <summary>从 OpenAI 兼容接口的错误响应里提取 error.message / message（提取不到返回空串）。</summary>
    public static string ExtractApiErrorMessage(string? responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody)) return "";
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out var err))
                {
                    if (err.ValueKind == JsonValueKind.String) return CleanDetail(err.GetString());
                    if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var em))
                        return CleanDetail(em.GetString());
                }
                if (root.TryGetProperty("message", out var msg)) return CleanDetail(msg.GetString());
            }
        }
        catch (JsonException)
        {
            // 非 JSON（例如网关 HTML 错误页）：不把原始内容透传到界面/日志
        }
        return "";
    }

    /// <summary>把 HTTP 失败状态码翻译成中文原因（可选附上服务端的一句话说明，已脱敏）。</summary>
    public static string DescribeHttpFailure(HttpStatusCode status, string? responseBody = null)
    {
        var code = (int)status;
        var reason = code switch
        {
            400 => "请求格式不正确（HTTP 400），请检查模型名或接口地址",
            401 => "API Key 无效或已过期（HTTP 401），请检查 Key 是否填写正确",
            402 => "API 账户余额不足（HTTP 402），请到提供方控制台充值",
            403 => "没有权限访问该接口（HTTP 403），请检查 Key 的权限",
            404 => "接口地址或模型名不存在（HTTP 404），请检查 API Base URL 和模型名",
            408 => "请求超时（HTTP 408），请稍后再试",
            413 => "请求内容过大（HTTP 413）",
            422 => "请求参数不被支持（HTTP 422），请检查模型名或接口地址",
            429 => "请求过于频繁或额度不足（HTTP 429），请稍后再试",
            >= 500 and <= 599 => $"API 服务暂时不可用（HTTP {code}），请稍后再试",
            _ => $"API 请求失败（HTTP {code}）"
        };
        var detail = RedactSecret(ExtractApiErrorMessage(responseBody), null);
        if (!string.IsNullOrWhiteSpace(detail)) reason += "；服务端说明：" + detail;
        return reason;
    }

    public static string ShortMessage(Exception ex)
    {
        var msg = ex is AggregateException agg && agg.InnerException is not null ? agg.InnerException.Message : ex.Message;
        return msg.Length > 200 ? msg[..200] : msg;
    }

    // =========================================================================
    // 测试连接（最小请求：GET {base}/models）
    // =========================================================================

    /// <summary>
    /// 用当前填写的 Base URL / 模型名 / Key 发一次 GET /models 做连通性与鉴权测试（15 秒超时）。
    /// 失败时返回中文原因；任何日志/返回值都不包含完整 Key。
    /// </summary>
    public static async Task<AiConnectionTestResult> TestConnectionAsync(string? baseUrl, string? model, string? apiKey,
        CancellationToken ct = default)
    {
        static AiConnectionTestResult Fail(string message) => new() { Success = false, Message = message };

        if (!ValidateBaseUrl(baseUrl, out var urlError)) return Fail(urlError);
        var key = (apiKey ?? "").Trim();
        if (key.Length == 0) return Fail("请先填写 API Key");
        var endpoint = BuildEndpoint(baseUrl, "/models");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri)) return Fail("API Base URL 格式不正确");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpointUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Headers.Accept.ParseAdd("application/json");
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TestTimeout);
            using var response = await TestHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var reason = DescribeHttpFailure(response.StatusCode, body);
                Log.Warn("DeepSeek API 测试连接失败：" + RedactSecret(reason, key));
                return Fail(reason);
            }

            var wanted = (model ?? "").Trim();
            var found = true;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("data", out var data)
                    && data.ValueKind == JsonValueKind.Array
                    && wanted.Length > 0)
                {
                    found = data.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Object
                                                           && e.TryGetProperty("id", out var id)
                                                           && string.Equals(id.GetString(), wanted, StringComparison.OrdinalIgnoreCase));
                }
            }
            catch (JsonException)
            {
                // 有些兼容网关返回非标准 JSON：HTTP 200 即视为连通
            }

            if (!found)
            {
                return new AiConnectionTestResult
                {
                    Success = true,
                    Message = $"连接成功，API Key 可用；但模型列表里没有“{wanted}”，请确认模型名是否正确"
                };
            }
            return new AiConnectionTestResult { Success = true, Message = "连接成功，API Key 可用" };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Log.Warn("DeepSeek API 测试连接超时");
            return Fail($"连接超时（{TestTimeout.TotalSeconds:0} 秒内没有响应），请检查网络或 API Base URL");
        }
        catch (OperationCanceledException)
        {
            return Fail("已取消测试连接");
        }
        catch (HttpRequestException ex)
        {
            var message = "网络错误：" + RedactSecret(ShortMessage(ex), key);
            Log.Warn("DeepSeek API 测试连接网络错误：" + RedactSecret(ShortMessage(ex), key));
            return Fail(message);
        }
        catch (Exception ex)
        {
            var message = "测试失败：" + RedactSecret(ShortMessage(ex), key);
            Log.Warn("DeepSeek API 测试连接异常：" + RedactSecret(ShortMessage(ex), key));
            return Fail(message);
        }
    }

    // =========================================================================
    // DPAPI P/Invoke（不新增 NuGet 包）
    // =========================================================================

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob pDataIn,
        [MarshalAs(UnmanagedType.LPWStr)] string? szDataDescr, ref DataBlob pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob pDataIn, IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
