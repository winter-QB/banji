namespace ClassPilot.Core.Remote;

/// <summary>配对失败的性质：只有主端明确说“这个码无效”才清远端保存的永久密钥；其余都按暂时不可用处理。</summary>
public enum RemotePairFailureKind
{
    None = 0,
    /// <summary>主端明确拒绝（401 + ok=false + reason=pair_invalid 或旧版“配对码无效或已过期”文案）。</summary>
    ExplicitRejection = 1,
    /// <summary>主端暂时不可用（503/504/429、非 JSON 错误页、网络异常、401 但没有明确失效标记）。</summary>
    Transient = 2
}

/// <summary>
/// v1.15（R9）：解析 /api/pair 的失败响应（纯逻辑，便于单测）。
/// 背景：中继在房间 agent 离线时返回 503（JSON 或旧版纯文本）、超时返回 504，主端重启时也可能短暂 401；
/// 远端自动重连绝不能因此清空保存的永久密钥，只有主端明确拒绝该码时才清。
/// 本文件同时被 ClassPilot.Remote 以链接方式编译（远端单文件程序不引用主端程序集）。
/// </summary>
public static class RemotePairReply
{
    public static RemotePairFailureKind ClassifyFailure(int statusCode, bool isJsonObject, bool okFalse, string? reason, string? error)
    {
        if (!isJsonObject || !okFalse) return RemotePairFailureKind.Transient;
        if (statusCode != 401) return RemotePairFailureKind.Transient; // 503/504/429/500 等：服务或中继暂时不可用
        if (string.Equals(reason, "pair_invalid", StringComparison.OrdinalIgnoreCase)) return RemotePairFailureKind.ExplicitRejection;
        // 兼容旧版主端（没有 reason 字段，但 /api/pair 的拒绝文案固定为“配对码无效或已过期…”）。
        // 必须同时出现“配对码/永久码”与“无效/过期/失效”，避免把“未配对或登录已过期”这类会话类 401 误判为永久码被拒。
        if (!string.IsNullOrEmpty(error) &&
            (error.Contains("配对码") || error.Contains("永久")) &&
            (error.Contains("无效") || error.Contains("过期") || error.Contains("失效")))
            return RemotePairFailureKind.ExplicitRejection;
        return RemotePairFailureKind.Transient;
    }

    /// <summary>把非 JSON/错误响应正文压成一行摘要（最多 100 字），用于状态栏显示 HTTP 状态与文本内容。</summary>
    public static string SummarizeBody(string? body)
    {
        var text = string.Join(" ", (body ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (text.Length == 0) return "网络响应异常（空响应）";
        return text.Length <= 100 ? text : text[..100] + "…";
    }
}
