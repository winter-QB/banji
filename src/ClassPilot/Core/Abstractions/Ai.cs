using ClassPilot.Core.Settings;

namespace ClassPilot.Core.Abstractions;

// ============================================================================
// v1.2.0 端侧 AI 契约（Lead 冻结）
// ============================================================================

public enum AiModelStatus
{
    /// <summary>还没下载/选择模型。</summary>
    NotInstalled = 0,
    /// <summary>正在加载到内存。</summary>
    Loading = 1,
    /// <summary>已就绪，可对话/生成台词。</summary>
    Ready = 2,
    /// <summary>加载或推理失败。</summary>
    Failed = 3
}

public enum AiChatRole
{
    System = 0,
    User = 1,
    Assistant = 2
}

public sealed class AiChatMessage
{
    public AiChatRole Role { get; init; }
    public string Content { get; init; } = "";
    public DateTime Time { get; init; } = DateTime.Now;
}

/// <summary>可下载的端侧模型（GGUF）。</summary>
public sealed class AiModelOption
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public long SizeBytes { get; init; }
    /// <summary>下载地址（默认 hf-mirror 国内镜像）。</summary>
    public string Url { get; init; } = "";
    public string FileName { get; init; } = "";
    public bool Recommended { get; init; }

    public string SizeText => SizeBytes <= 0 ? "未知" : $"{SizeBytes / 1024.0 / 1024.0:0} MB";
}

public sealed class AiDownloadProgress
{
    public long BytesReceived { get; init; }
    public long TotalBytes { get; init; }
    public string Phase { get; init; } = "";
    public double Percent => TotalBytes <= 0 ? 0 : Math.Clamp(BytesReceived * 100.0 / TotalBytes, 0, 100);
}

/// <summary>v1.15：模型下载的最终结果（把“下载成功”和“下载后自动加载成功”分开）。</summary>
public enum AiDownloadOutcome
{
    Failed = 0,
    /// <summary>文件已下载并通过校验，但自动加载失败（可手动点「加载」重试）。</summary>
    DownloadedButLoadFailed = 1,
    /// <summary>文件已下载并通过校验，且已自动加载就绪。</summary>
    DownloadedAndLoaded = 2,
    /// <summary>用户取消下载（保留 .part 供断点续传）。</summary>
    Canceled = 3
}

/// <summary>v1.15：<see cref="IAiService.DownloadModelWithResultAsync"/> 的返回值。</summary>
public sealed class AiDownloadResult
{
    public AiDownloadOutcome Outcome { get; init; } = AiDownloadOutcome.Failed;
    /// <summary>中文结果说明（UI 可直接显示）。</summary>
    public string Message { get; init; } = "";
    /// <summary>目标模型文件路径（校验通过后才有值）。</summary>
    public string? ModelPath { get; init; }
    public bool DownloadSucceeded =>
        Outcome == AiDownloadOutcome.DownloadedAndLoaded || Outcome == AiDownloadOutcome.DownloadedButLoadFailed;
    public bool Loaded => Outcome == AiDownloadOutcome.DownloadedAndLoaded;
}

/// <summary>
/// 端侧生成式 AI：模型管理（下载/加载/卸载）、聊天生成、宠物台词生成。
/// 不需要联网才能聊天；只有下载模型时需要网络。模型加载在后台线程，不阻塞 UI。
/// </summary>
public interface IAiService
{
    AiModelStatus Status { get; }
    bool IsModelLoaded { get; }
    string? LoadedModelName { get; }
    string? LoadedModelPath { get; }
    string ModelDirectory { get; }
    IReadOnlyList<AiModelOption> ModelOptions { get; }
    event EventHandler? StatusChanged;
    /// <summary>下载进度（0~100），仅下载期间触发。</summary>
    event EventHandler<AiDownloadProgress>? DownloadProgress;

    /// <summary>后台加载 GGUF 模型；返回是否成功。</summary>
    Task<bool> LoadModelAsync(string modelPath, CancellationToken cancellationToken = default);
    /// <summary>卸载并释放内存。</summary>
    void Unload();
    /// <summary>启动时若设置里已有模型路径，自动尝试加载（后台，失败不弹窗）。</summary>
    void TryAutoLoad();

    /// <summary>下载模型到 %APPDATA%\ClassPilot\models，并写入设置、自动加载。</summary>
    Task<bool> DownloadModelAsync(AiModelOption option, CancellationToken cancellationToken = default);

    /// <summary>
    /// v1.15：下载模型并区分“下载完成并已加载 / 下载完成但自动加载失败 / 失败 / 取消”。
    /// 原 <see cref="DownloadModelAsync"/> 保留，等价于本方法结果的 <see cref="AiDownloadResult.DownloadSucceeded"/>。
    /// </summary>
    Task<AiDownloadResult> DownloadModelWithResultAsync(AiModelOption option, CancellationToken cancellationToken = default);

    /// <summary>
    /// v1.15：等待已卸载权重的后台释放完成（正在推理时会等这次推理结束）。
    /// 删除/覆盖模型文件前调用，避免“文件正被占用”。不会抛出异常。
    /// </summary>
    Task WaitForWeightsReleaseAsync();

    /// <summary>v1.15：清理模型目录里超过 <paramref name="maxAge"/> 的残留 .part，返回删除数量。</summary>
    int CleanupStaleParts(TimeSpan maxAge);

    /// <summary>
    /// 生成聊天回复。onDelta 会在生成过程中收到增量文本（可在 UI 线程外调用）。
    /// 未加载模型时返回 null。
    /// </summary>
    Task<string?> GenerateChatReplyAsync(IReadOnlyList<AiChatMessage> history,
        Action<string>? onDelta, CancellationToken cancellationToken = default);

    /// <summary>v1.10.0：用自定义 system/user 提示词直接生成（供 AI 指令/结构化动作规划使用）。</summary>
    Task<string?> GenerateRawAsync(string systemPrompt, string userPrompt, int maxTokens = 256,
        double? temperature = null, CancellationToken cancellationToken = default);

    /// <summary>生成一句宠物台词（短句）。未就绪返回 null，调用方回退本地台词生成器。</summary>
    Task<string?> TryGenerateQuipAsync(string? contextHint = null, CancellationToken cancellationToken = default);

    /// <summary>生成一条“与课堂/科目相关”的短闲聊，供聊天窗口快捷开场。</summary>
    Task<string?> TryGenerateGreetingAsync(CancellationToken cancellationToken = default);
}
