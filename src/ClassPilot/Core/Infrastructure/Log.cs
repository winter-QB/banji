using System.Text;
using System.Text.RegularExpressions;

namespace ClassPilot.Core.Infrastructure;

/// <summary>
/// 极简文件日志：%APPDATA%\ClassPilot\logs\app-yyyyMMdd.log。线程安全，永不抛出。
/// v1.15：单文件超过 20MB 滚动到 app-yyyyMMdd.N.log；启动后首次写入（或跨天首次写入）清理超过 14 天的 app-*.log。
/// </summary>
public static class Log
{
    private static readonly object Gate = new();

    /// <summary>日志保留天数：超过该天数的 app-yyyyMMdd[.N].log 会在启动/跨天首次写入时清理。</summary>
    public const int RetentionDays = 14;

    /// <summary>单个日志文件大小上限（20MB），达到后滚动到下一个编号文件。</summary>
    public const long MaxFileBytes = 20 * 1024 * 1024;

    /// <summary>只匹配本应用的按天日志（含滚动编号），绝不误删其他日志。</summary>
    private static readonly Regex LogNamePattern = new(@"^app-\d{8}(\.\d+)?\.log$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string? _lastCleanupDay;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? ex = null)
        => Write("ERROR", ex is null ? message : $"{message} :: {ex.GetType().Name}: {ex.Message}\n{ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var now = DateTime.Now;
                var dir = AppPaths.LogsDir;
                var day = now.ToString("yyyyMMdd");
                if (!string.Equals(_lastCleanupDay, day, StringComparison.Ordinal))
                {
                    // 启动后第一次写入（或跨天后的第一次写入）清理超期日志；同一天只清理一次。
                    _ = CleanupOldLogs(dir, now, RetentionDays);
                    _lastCleanupDay = day;
                }
                var file = ResolveLogFile(dir, now, MaxFileBytes);
                var line = $"{now:HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(file, line, Encoding.UTF8);
            }
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }

    /// <summary>
    /// v1.15（纯辅助，便于测试）：计算本次应写入的日志文件。当天 app-yyyyMMdd.log 未达到阈值就继续用它；
    /// 达到/超过阈值后滚动到下一个未满的 app-yyyyMMdd.N.log（N 从 1 递增，已有未满的编号则复用）。
    /// </summary>
    public static string ResolveLogFile(string dir, DateTime now, long maxBytes = MaxFileBytes)
    {
        var baseName = $"app-{now:yyyyMMdd}";
        var active = Path.Combine(dir, baseName + ".log");
        if (maxBytes <= 0) return active;
        try
        {
            var info = new FileInfo(active);
            if (!info.Exists || info.Length < maxBytes) return active;
            for (var i = 1; i < 10000; i++)
            {
                var candidate = Path.Combine(dir, $"{baseName}.{i}.log");
                var c = new FileInfo(candidate);
                if (!c.Exists || c.Length < maxBytes) return candidate;
            }
        }
        catch
        {
            // 读取大小失败时退回当天基础文件
        }
        return active;
    }

    /// <summary>
    /// v1.15（纯辅助，便于测试）：删除目录中最后写入时间早于 <paramref name="now"/> - retentionDays 的
    /// app-yyyyMMdd[.N].log；只匹配本应用的日志命名，不碰其他日志/备份/隔离文件。返回删除数量，永不抛出。
    /// </summary>
    public static int CleanupOldLogs(string dir, DateTime now, int retentionDays = RetentionDays)
    {
        var deleted = 0;
        try
        {
            if (retentionDays <= 0 || string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return 0;
            var cutoff = now.AddDays(-retentionDays);
            foreach (var file in Directory.EnumerateFiles(dir, "app-*.log", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if (!LogNamePattern.IsMatch(Path.GetFileName(file))) continue;
                    if (File.GetLastWriteTime(file) >= cutoff) continue;
                    File.Delete(file);
                    deleted++;
                }
                catch { /* 单个文件清理失败忽略 */ }
            }
        }
        catch { /* 目录枚举失败忽略 */ }
        return deleted;
    }
}
