using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Settings;

namespace ClassPilot.Core.Updates;

/// <summary>
/// 可用的更新包信息。Digest 为 GitHub Release asset 的 digest 字段（形如 "sha256:..."），
/// 旧版 Release 可能没有该字段（null），此时退回“大小 ≥10MB 且与 API size 一致”的校验。
/// </summary>
public sealed record UpdateInfo(
    string Tag,
    SemVer Version,
    string Notes,
    string AssetName,
    string DownloadUrl,
    long Size,
    string? Digest = null);

/// <summary>
/// v1.8.0 自动更新：每次启动检查 GitHub 最新正式版（不可关闭），用户可选择
/// 立即更新 / 明天提醒 / 跳过此版本；下载官方安装包后由独立 PowerShell 脚本
/// 等待ClassPilot退出、静默覆盖安装并重新启动。
/// </summary>
public sealed class AutoUpdateService : IDisposable
{
    private const string ReleasesApi = "https://api.github.com/repos/winter-QB/ClassPilot/releases?per_page=30";

    /// <summary>更新包最小合理体积（10MB）：GitHub 未提供 digest 时的兜底校验。</summary>
    public const long MinimumPackageBytes = 10 * 1024 * 1024;

    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    public AutoUpdateService()
    {
        try { _http.DefaultRequestHeaders.UserAgent.ParseAdd("ClassPilot-AutoUpdate/1.0"); } catch { /* ignore */ }
    }

    public void Dispose()
    {
        try { _http.Dispose(); } catch { /* ignore */ }
    }

    public static string CurrentVersionRaw
    {
        get
        {
            try
            {
                var attr = Assembly.GetExecutingAssembly()
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if (!string.IsNullOrWhiteSpace(attr))
                {
                    var plus = attr.IndexOf('+');
                    return plus >= 0 ? attr[..plus] : attr;
                }
                return Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
            }
            catch
            {
                return "0.0.0";
            }
        }
    }

    public static SemVer CurrentVersion =>
        SemVer.TryParse(CurrentVersionRaw, out var v) ? v : SemVer.Zero;

    /// <summary>检查 GitHub 最新正式版（忽略 draft / prerelease）。网络错误返回 null。</summary>
    public async Task<UpdateInfo?> CheckAsync(CancellationToken token = default)
    {
        try
        {
            using var response = await _http.GetAsync(ReleasesApi, token);
            if (!response.IsSuccessStatusCode)
            {
                Log.Warn($"自动更新检查失败：GitHub 返回 {(int)response.StatusCode}");
                return null;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            if (!SemVer.TryParse(CurrentVersionRaw, out var current)) return null;

            UpdateInfo? best = null;
            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
                if (release.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) continue;
                if (!release.TryGetProperty("tag_name", out var tagEl)) continue;
                var tag = tagEl.GetString() ?? "";
                if (!SemVer.TryParse(tag, out var version)) continue;
                if (version.CompareTo(current) <= 0) continue;
                if (!release.TryGetProperty("assets", out var assets)) continue;
                string? url = null;
                string? name = null;
                long size = 0;
                string? legacyUrl = null;
                string? legacyName = null;
                long legacySize = 0;
                string? digest = null;
                string? legacyDigest = null;
                foreach (var asset in assets.EnumerateArray())
                {
                    var assetName = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (!assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    var isNew = assetName.StartsWith("ClassPilot-Setup-", StringComparison.OrdinalIgnoreCase);
                    var isLegacy = assetName.StartsWith("Banji-Setup-", StringComparison.OrdinalIgnoreCase);
                    if (!isNew && !isLegacy) continue;
                    var assetUrl = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    long assetSize = 0;
                    if (asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var sizeValue)) assetSize = sizeValue;
                    var assetDigest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
                        ? d.GetString()
                        : null;
                    if (isNew)
                    {
                        url = assetUrl; name = assetName; size = assetSize; digest = assetDigest;
                        break;
                    }
                    if (legacyUrl is null)
                    {
                        // 兼容旧命名的安装包（仅在上传了别名资产时使用；优先选择新命名 ClassPilot-Setup-*）。
                        legacyUrl = assetUrl; legacyName = assetName; legacySize = assetSize; legacyDigest = assetDigest;
                    }
                }
                if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(legacyUrl))
                {
                    url = legacyUrl; name = legacyName; size = legacySize; digest = legacyDigest;
                }
                if (string.IsNullOrWhiteSpace(url)) continue;
                var notes = release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
                var info = new UpdateInfo(tag, version, notes, name!, url, size, digest);
                if (best is null || info.Version.CompareTo(best.Version) > 0) best = info;
            }
            return best;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            Log.Warn($"自动更新检查失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>是否需要向用户弹窗（考虑“跳过此版本”和“明天提醒”）。</summary>
    public static bool ShouldPrompt(UpdateInfo info, AppSettings settings, DateOnly today)
    {
        if (!string.IsNullOrWhiteSpace(settings.UpdateSkippedVersion)
            && SemVer.TryParse(settings.UpdateSkippedVersion, out var skipped)
            && info.Version.CompareTo(skipped) <= 0)
            return false;
        if (settings.UpdateSnoozeUntil is { } until && until > today) return false;
        return true;
    }

    /// <summary>
    /// v1.15：下载安装包到 D 盘更新目录（AppPaths.UpdateDir），返回文件路径。
    /// 先写入 .part 临时文件，校验 SHA256 / 大小通过后才替换正式文件；失败、取消或校验失败都会清理 .part。
    /// <paramref name="targetDirectory"/> 仅供测试注入临时目录，正式调用留空。
    /// </summary>
    public async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken token = default,
        string? targetDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(targetDirectory) ? AppPaths.UpdateDir : targetDirectory;
        Directory.CreateDirectory(dir);
        CleanupStaleDownloadFiles(dir);
        // 只取文件名，避免 AssetName 带路径时写到更新目录之外。
        var fileName = Path.GetFileName(string.IsNullOrWhiteSpace(info.AssetName) ? "ClassPilot-Setup-Update.exe" : info.AssetName);
        if (string.IsNullOrWhiteSpace(fileName)) fileName = "ClassPilot-Setup-Update.exe";
        var target = Path.Combine(dir, fileName);
        var part = target + ".part-" + Guid.NewGuid().ToString("N");
        try
        {
            using var response = await _http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? info.Size;
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[1024 * 1024];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    done += read;
                    if (total > 0) progress?.Report(Math.Min(0.99, done * 1.0 / total));
                }
            }
            // 校验通过后才替换正式文件；校验失败时抛出中文错误，旧文件不受影响。
            ValidateDownloadedPackage(part, info);
            File.Move(part, target, overwrite: true);
            progress?.Report(1.0);
            Log.Info($"自动更新安装包已下载并通过校验：{target}（{new FileInfo(target).Length / 1024 / 1024}MB）");
            return target;
        }
        catch (OperationCanceledException)
        {
            Log.Info("自动更新下载已取消，残留文件已清理");
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"自动更新下载失败：{ex.Message}");
            throw;
        }
        finally
        {
            // 成功时 .part 已被 Move 走；失败/取消/校验失败时在这里删除残留。
            TryDeleteFile(part);
        }
    }

    /// <summary>校验下载完成的更新包（公开以便回归测试直接覆盖纯逻辑）。失败时抛出中文 InvalidOperationException。</summary>
    public static void ValidateDownloadedPackage(string filePath, UpdateInfo info)
        => ValidatePackage(filePath, info.Digest, info.Size, MinimumPackageBytes);

    /// <summary>
    /// 校验更新包：API 提供 size 时必须与实际大小完全一致；Digest 为 "sha256:..." 时计算文件 SHA256 并比对；
    /// Digest 缺失（旧版 Release）时必须提供 API size，且实际大小 ≥ <paramref name="minimumBytes"/>。
    /// </summary>
    public static void ValidatePackage(string filePath, string? expectedDigest, long expectedSize,
        long minimumBytes = MinimumPackageBytes)
    {
        if (!File.Exists(filePath)) throw new InvalidOperationException("更新包下载失败：文件不存在，请重试。");
        var actual = new FileInfo(filePath).Length;
        var digest = NormalizeSha256Digest(expectedDigest);
        if (expectedSize > 0 && actual != expectedSize)
            throw new InvalidOperationException($"更新包大小与发布信息不一致（应为 {expectedSize} 字节，实际 {actual} 字节），下载可能不完整，请重试。");

        if (digest is null)
        {
            // 兼容旧版 Release：GitHub 没有 digest 字段时，至少要求 API 提供了 size，且大小 ≥ 10MB。
            if (expectedSize <= 0)
                throw new InvalidOperationException("更新包缺少校验信息（发布方未提供 SHA256 摘要与文件大小），无法确认下载完整，已取消更新。");
            if (minimumBytes > 0 && actual < minimumBytes)
                throw new InvalidOperationException($"更新包大小异常（{actual / 1024.0 / 1024.0:0.0}MB），下载可能不完整，请重试。");
            return;
        }

        // 有摘要时以 SHA256 为准：摘要一致即证明文件完整（不再额外要求 ≥10MB，便于小体积测试包）。
        string actualHash;
        using (var stream = File.OpenRead(filePath))
            actualHash = Convert.ToHexString(SHA256.HashData(stream));
        if (!string.Equals(actualHash, digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("更新包 SHA256 校验失败：文件可能已损坏或被篡改，已删除下载文件，请重试。");
    }

    /// <summary>把 "sha256:ABC..." 规范化为 64 位十六进制；缺失返回 null，格式错误抛出中文错误。</summary>
    public static string? NormalizeSha256Digest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest)) return null;
        var text = digest.Trim();
        if (text.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) text = text[7..].Trim();
        if (text.Length != 64 || !text.All(Uri.IsHexDigit))
            throw new InvalidOperationException("更新包摘要（digest）格式无法识别，已取消更新，请稍后重试。");
        return text;
    }

    /// <summary>清理更新目录里超过 1 天的下载残留（.part-*）与旧更新脚本，不碰正式安装包。</summary>
    private static void CleanupStaleDownloadFiles(string dir)
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(file);
                var isPart = name.Contains(".part-", StringComparison.OrdinalIgnoreCase);
                var isOldScript = name.StartsWith("apply-update", StringComparison.OrdinalIgnoreCase)
                                  && name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
                if (!isPart && !isOldScript) continue;
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file);
                }
                catch { /* 单个残留文件清理失败不影响下载 */ }
            }
        }
        catch { /* 目录枚举失败不影响下载 */ }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }

    /// <summary>更新脚本路径：位于 D 盘更新目录，便于安装失败时查看日志。</summary>
    public static string UpdaterLogPath => Path.Combine(AppPaths.UpdateDir, "apply-update.log");

    /// <summary>
    /// v1.15：更新脚本正文（独立公开便于测试/审查）。等待主进程退出(最多 45 秒，超时则不安装并提示)
    /// → 静默安装 → 检查安装程序退出码 → 成功才重新启动；失败时写日志并弹窗提示，返回非 0 退出码。
    /// </summary>
    public static string BuildUpdaterScript() => """
param([string]$Setup, [string]$InstallDir, [int]$WaitPid, [string]$LogPath = "")

$ErrorActionPreference = "Stop"
if (-not $LogPath) { $LogPath = Join-Path $PSScriptRoot "apply-update.log" }
function Write-Log([string]$text) {
    try { Add-Content -LiteralPath $LogPath -Value ("[{0}] {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $text) -Encoding UTF8 } catch { }
}
function Show-Error([string]$text) {
    try {
        Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue
        [System.Windows.Forms.MessageBox]::Show($text, "ClassPilot 自动更新", [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Warning) | Out-Null
    } catch { }
}

try {
    Write-Log "更新脚本启动：Setup=$Setup InstallDir=$InstallDir WaitPid=$WaitPid"

    # 1. 等待主程序退出（最多 45 秒）；超时就不强行安装，避免覆盖正在运行的程序文件。
    $exited = $true
    try {
        $proc = Get-Process -Id $WaitPid -ErrorAction SilentlyContinue
        if ($null -ne $proc) { $exited = $proc.WaitForExit(45000) }
    } catch { $exited = $true }
    if (-not $exited) {
        Write-Log "主进程 $WaitPid 在 45 秒内未退出，已放弃安装"
        Show-Error "更新未执行：ClassPilot 未能在 45 秒内退出。`n`n请先手动退出 ClassPilot，然后再次点击“立即更新”，或到 GitHub Releases 手动下载安装包。"
        exit 2
    }
    Start-Sleep -Seconds 1

    if (-not (Test-Path -LiteralPath $Setup)) {
        Write-Log "找不到安装包：$Setup"
        Show-Error "更新失败：找不到已下载的安装包。`n`n$Setup`n`n请再次点击“立即更新”，或到 GitHub Releases 手动下载安装包。"
        exit 3
    }

    # 2. 静默安装并检查退出码（Inno Setup：0 成功，非 0 失败）
    Write-Log "开始静默安装：$Setup -> $InstallDir"
    $arguments = @('/S', "/D=`"$InstallDir`"")
    $p = Start-Process -FilePath $Setup -ArgumentList $arguments -PassThru -Wait
    $code = $p.ExitCode
    Write-Log "安装程序退出码：$code"

    $exe = Join-Path $InstallDir 'ClassPilot.exe'
    if ($code -ne 0) {
        Write-Log "安装失败（退出码 $code）"
        Show-Error "ClassPilot 更新安装失败（安装程序退出码 $code）。`n`n当前版本仍可使用；请稍后重试，或到 GitHub Releases 手动下载安装包。`n`n日志：$LogPath"
        if (Test-Path -LiteralPath $exe) { try { Start-Process -FilePath $exe } catch { } }
        exit 4
    }
    if (-not (Test-Path -LiteralPath $exe)) {
        Write-Log "安装程序返回成功，但找不到：$exe"
        Show-Error "ClassPilot 更新后找不到程序文件：`n$exe`n`n请到 GitHub Releases 手动下载安装包重新安装。`n`n日志：$LogPath"
        exit 5
    }
    Start-Sleep -Seconds 1
    Start-Process -FilePath $exe
    Write-Log "更新完成，已重新启动 ClassPilot"
    exit 0
}
catch {
    Write-Log ("更新异常：" + $_.Exception.Message)
    Show-Error ("ClassPilot 自动更新失败：" + $_.Exception.Message + "`n`n请稍后重试，或到 GitHub Releases 手动下载安装包。`n`n日志：" + $LogPath)
    exit 1
}
""";

    /// <summary>
    /// 启动独立更新脚本（等待ClassPilot退出 → 静默安装 → 检查退出码 → 重新启动），随后调用方应退出应用。
    /// 脚本与日志都放在 D 盘更新目录（AppPaths.UpdateDir），不再使用 %TEMP%。
    /// </summary>
    public static void LaunchUpdater(string setupPath, string installDir)
    {
        if (!File.Exists(setupPath)) throw new FileNotFoundException("更新安装包不存在", setupPath);
        var dir = AppPaths.UpdateDir;
        Directory.CreateDirectory(dir);
        var scriptPath = Path.Combine(dir, $"apply-update-{Environment.ProcessId}.ps1");
        // 脚本含中文提示，必须带 UTF-8 BOM，Windows PowerShell 5.1 才不会乱码。
        File.WriteAllText(scriptPath, BuildUpdaterScript(), new UTF8Encoding(true));
        var ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(ps)) ps = "powershell.exe";
        var logPath = UpdaterLogPath;
        var arguments = $"-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{scriptPath}\" -Setup \"{setupPath}\" -InstallDir \"{installDir}\" -WaitPid {Environment.ProcessId} -LogPath \"{logPath}\"";
        Process.Start(new ProcessStartInfo
        {
            FileName = ps,
            Arguments = arguments,
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
    }
}
