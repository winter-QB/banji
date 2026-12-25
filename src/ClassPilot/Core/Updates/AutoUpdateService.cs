using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Settings;

namespace ClassPilot.Core.Updates;

public sealed record UpdateInfo(
    string Tag,
    SemVer Version,
    string Notes,
    string AssetName,
    string DownloadUrl,
    long Size);

/// <summary>
/// v1.8.0 自动更新：每次启动检查 GitHub 最新正式版（不可关闭），用户可选择
/// 立即更新 / 明天提醒 / 跳过此版本；下载官方安装包后由独立 PowerShell 脚本
/// 等待ClassPilot退出、静默覆盖安装并重新启动。
/// </summary>
public sealed class AutoUpdateService : IDisposable
{
    private const string ReleasesApi = "https://api.github.com/repos/winter-QB/ClassPilot/releases?per_page=30";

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
                    if (isNew)
                    {
                        url = assetUrl; name = assetName; size = assetSize;
                        break;
                    }
                    if (legacyUrl is null)
                    {
                        // 兼容旧命名的安装包（仅在上传了别名资产时使用；优先选择新命名 ClassPilot-Setup-*）。
                        legacyUrl = assetUrl; legacyName = assetName; legacySize = assetSize;
                    }
                }
                if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(legacyUrl))
                {
                    url = legacyUrl; name = legacyName; size = legacySize;
                }
                if (string.IsNullOrWhiteSpace(url)) continue;
                var notes = release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
                var info = new UpdateInfo(tag, version, notes, name!, url, size);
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

    /// <summary>下载安装包到临时目录，返回文件路径。</summary>
    public async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken token = default)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ClassPilotUpdates");
        Directory.CreateDirectory(dir);
        var fileName = string.IsNullOrWhiteSpace(info.AssetName) ? "ClassPilot-Setup-Update.exe" : info.AssetName;
        var target = Path.Combine(dir, fileName);
        if (File.Exists(target)) File.Delete(target);
        using var response = await _http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? info.Size;
        await using var input = await response.Content.ReadAsStreamAsync(token);
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[1024 * 1024];
        long done = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, token)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), token);
            done += read;
            if (total > 0) progress?.Report(Math.Min(0.99, done * 1.0 / total));
        }
        progress?.Report(1.0);
        if (done < 10 * 1024 * 1024) throw new InvalidOperationException("更新包大小异常，下载可能不完整");
        Log.Info($"自动更新安装包已下载：{target}（{done / 1024 / 1024}MB）");
        return target;
    }

    /// <summary>启动独立更新脚本（等待ClassPilot退出 → 静默安装 → 重新启动），随后调用方应退出应用。</summary>
    public static void LaunchUpdater(string setupPath, string installDir)
    {
        if (!File.Exists(setupPath)) throw new FileNotFoundException("更新安装包不存在", setupPath);
        var scriptPath = Path.Combine(Path.GetTempPath(), "ClassPilotUpdates", "apply-update.ps1");
        var script = """
param([string]$Setup, [string]$InstallDir, [int]$WaitPid)
$ErrorActionPreference = "SilentlyContinue"
try { Wait-Process -Id $WaitPid -Timeout 45 -ErrorAction SilentlyContinue } catch { }
Start-Sleep -Seconds 1
try {
    $arguments = @('/S', "/D=$InstallDir")
    $p = Start-Process -FilePath $Setup -ArgumentList $arguments -PassThru -Wait
    Start-Sleep -Seconds 1
    $exe = Join-Path $InstallDir 'ClassPilot.exe'
    if (Test-Path $exe) { Start-Process -FilePath $exe }
} catch { }
""";
        File.WriteAllText(scriptPath, script, new UTF8Encoding(true));
        var ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(ps)) ps = "powershell.exe";
        var arguments = $"-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{scriptPath}\" -Setup \"{setupPath}\" -InstallDir \"{installDir}\" -WaitPid {Environment.ProcessId}";
        Process.Start(new ProcessStartInfo
        {
            FileName = ps,
            Arguments = arguments,
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
    }
}
