using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.IO;
using ClassPilot.Core.Models;

namespace ClassPilot.Core.Backup;

/// <summary>
/// 一键备份/恢复全部本地数据（第二轮新增）。
/// 备份文件本质是 zip：manifest.json + settings/rosters/timetable/overrides/pick-history/pet-growth。
/// 恢复后数据文件被覆盖，需要重启应用生效（UI 会提示）。
/// <para>根目录与时间可注入，便于单测在不碰真实 %APPDATA% 的情况下做导出→修改→恢复 round-trip。</para>
/// </summary>
public sealed class BackupService : IBackupService
{
    /// <summary>备份文件扩展名。</summary>
    public const string Extension = ".classpilot";
    /// <summary>v1.14.0：旧版扩展名，仅用于兼容读取旧备份文件。</summary>
    public const string LegacyExtension = ".banji";
    /// <summary>当前 manifest.json 格式版本。旧包没有 manifestVersion 字段（按旧格式兼容读取）；更高版本会提示但仍尝试读取。</summary>
    public const int CurrentManifestVersion = 1;

    private static readonly string[] DataFiles =
    {
        "settings.json",
        "rosters.json",
        "timetable.json",
        "overrides.json",
        "pick-history.json",
        "pet-growth.json",
        "duty.json",
        "remote-keys.json"
    };

    private readonly string _rootDir;
    private readonly Func<DateTime> _now;

    public string? LastError { get; private set; }
    /// <summary>v1.15：读取/恢复成功但需要提醒用户的问题（例如备份来自更新版本的 ClassPilot）。</summary>
    public string? LastWarning { get; private set; }

    /// <summary>生产用：真实数据目录 + 真实时间。</summary>
    public BackupService() : this(null, null)
    {
    }

    /// <summary>测试/便携用：可注入数据根目录与时间源。</summary>
    public BackupService(string? rootDir, Func<DateTime>? now = null)
    {
        _rootDir = string.IsNullOrWhiteSpace(rootDir) ? AppPaths.Root : rootDir;
        _now = now ?? (() => DateTime.Now);
    }

    /// <summary>当前备份涉及的数据文件名（只读副本，供 UI/测试展示）。</summary>
    public static IReadOnlyList<string> DataFileNames => DataFiles;

    public static string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    /// <summary>建议的默认备份文件名，如“ClassPilot 备份-20261106-1200.classpilot”。</summary>
    public string SuggestFileName() => $"ClassPilot 备份-{_now():yyyyMMdd-HHmm}{Extension}";

    public long ExportTo(string filePath)
    {
        LastError = null;
        LastWarning = null;
        string? tmpPath = null;
        try
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("备份路径为空。");
            var fullPath = Path.GetFullPath(filePath);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (Directory.Exists(fullPath)) throw new IOException("备份路径指向一个文件夹，请换一个文件名。");

            // v1.15：先写同目录临时文件，导出全部成功后再原子覆盖目标；失败时旧备份原样保留。
            tmpPath = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
            var included = new List<string>();
            using (var zip = ZipFile.Open(tmpPath, ZipArchiveMode.Create))
            {
                foreach (var name in DataFiles)
                {
                    var source = Path.Combine(_rootDir, name);
                    if (!File.Exists(source)) continue;
                    zip.CreateEntryFromFile(source, name, CompressionLevel.Optimal);
                    included.Add(name);
                }

                var (rosterCount, studentCount) = ReadRosterCounts(Path.Combine(_rootDir, "rosters.json"));
                var manifest = new ManifestDto
                {
                    ManifestVersion = CurrentManifestVersion,
                    CreatedAt = _now(),
                    AppVersion = AppVersion,
                    RosterCount = rosterCount,
                    StudentCount = studentCount,
                    HasTimetable = included.Contains("timetable.json"),
                    HasSettings = included.Contains("settings.json"),
                    Files = included
                };
                var entry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
                using var stream = entry.Open();
                using var writer = new StreamWriter(stream);
                writer.Write(JsonSerializer.Serialize(manifest, SafeJsonStore.Options));
            }
            File.Move(tmpPath, fullPath, overwrite: true);
            tmpPath = null;
            return new FileInfo(fullPath).Length;
        }
        catch (Exception ex)
        {
            if (tmpPath is not null)
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* ignore */ }
            }
            LastError = "备份失败：" + Friendly(ex);
            Log.Error("导出备份失败", ex);
            throw new InvalidOperationException(LastError, ex);
        }
    }

    public BackupInfo Inspect(string filePath)
    {
        LastError = null;
        LastWarning = null;
        try
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("备份文件路径为空。");
            if (!File.Exists(filePath)) throw new FileNotFoundException("备份文件不存在。", filePath);
            using var zip = ZipFile.OpenRead(filePath);

            var manifestEntry = zip.GetEntry("manifest.json");
            if (manifestEntry is not null)
            {
                using var stream = manifestEntry.Open();
                using var reader = new StreamReader(stream);
                var json = reader.ReadToEnd();
                var manifest = JsonSerializer.Deserialize<ManifestDto>(json, SafeJsonStore.Options);
                if (manifest is not null)
                {
                    CheckManifestVersion(manifest.ManifestVersion, filePath);
                    return manifest.ToInfo();
                }
            }

            // 兼容：没有 manifest 的旧包，按包内文件清单/花名册内容推断
            var rostersEntry = zip.GetEntry("rosters.json");
            int rosterCount = 0;
            int studentCount = 0;
            if (rostersEntry is not null)
            {
                try
                {
                    using var stream = rostersEntry.Open();
                    using var reader = new StreamReader(stream);
                    var json = reader.ReadToEnd();
                    var rosters = JsonSerializer.Deserialize<List<Roster>>(json, SafeJsonStore.Options);
                    if (rosters is not null)
                    {
                        rosterCount = rosters.Count;
                        studentCount = rosters.Sum(r => r.Students.Count);
                    }
                }
                catch
                {
                    // 清单可读性优先：单个文件损坏不影响整体预览
                }
            }

            // 目录项的 Name 为空（FullName 以 / 结尾），不应出现在可恢复文件清单里。
            var files = zip.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .Select(e => e.FullName)
                .ToList();
            return new BackupInfo
            {
                CreatedAt = File.GetLastWriteTime(filePath),
                AppVersion = "未知",
                RosterCount = rosterCount,
                StudentCount = studentCount,
                HasTimetable = files.Contains("timetable.json"),
                HasSettings = files.Contains("settings.json"),
                Files = files
            };
        }
        catch (Exception ex)
        {
            LastError = "读取备份失败：" + Friendly(ex);
            Log.Error("读取备份信息失败", ex);
            throw new InvalidOperationException(LastError, ex);
        }
    }

    public void RestoreFrom(string filePath)
    {
        LastError = null;
        LastWarning = null;
        try
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("备份文件路径为空。");
            if (!File.Exists(filePath)) throw new FileNotFoundException("备份文件不存在。", filePath);
            using var zip = ZipFile.OpenRead(filePath);
            // 不认识的 manifest 版本仍尝试恢复，但先把提示留给调用方/日志。
            var manifestEntry = zip.GetEntry("manifest.json");
            if (manifestEntry is not null)
            {
                try
                {
                    using var manifestStream = manifestEntry.Open();
                    using var manifestReader = new StreamReader(manifestStream);
                    var manifest = JsonSerializer.Deserialize<ManifestDto>(manifestReader.ReadToEnd(), SafeJsonStore.Options);
                    if (manifest is not null) CheckManifestVersion(manifest.ManifestVersion, filePath);
                }
                catch (JsonException ex)
                {
                    LastWarning = "备份清单（manifest.json）无法解析，已按包内文件继续尝试恢复。";
                    Log.Warn(LastWarning + " " + ex.Message);
                }
            }
            Directory.CreateDirectory(_rootDir);
            var restored = new List<string>();
            foreach (var entry in zip.Entries)
            {
                // 只接受根级数据文件，避免路径穿越
                if (string.IsNullOrEmpty(entry.Name) || entry.FullName != entry.Name) continue;
                if (Array.IndexOf(DataFiles, entry.FullName) < 0) continue;
                var target = Path.Combine(_rootDir, entry.FullName);
                entry.ExtractToFile(target, overwrite: true);
                restored.Add(entry.FullName);
            }
            if (restored.Count == 0)
                throw new InvalidDataException("备份包里没有可恢复的数据文件。");
            Log.Info("已恢复备份文件: " + string.Join(", ", restored));
        }
        catch (Exception ex)
        {
            LastError = "恢复失败：" + Friendly(ex);
            Log.Error("恢复备份失败", ex);
            throw new InvalidOperationException(LastError, ex);
        }
    }

    // =========================================================================
    // 辅助
    // =========================================================================

    /// <summary>备份清单 DTO：在旧 BackupInfo 字段基础上新增 manifestVersion（不修改共享模型文件）。</summary>
    private sealed class ManifestDto
    {
        public int ManifestVersion { get; init; }
        public DateTime CreatedAt { get; init; }
        public string AppVersion { get; init; } = "";
        public int RosterCount { get; init; }
        public int StudentCount { get; init; }
        public bool HasTimetable { get; init; }
        public bool HasSettings { get; init; }
        public IReadOnlyList<string>? Files { get; init; }

        public BackupInfo ToInfo() => new()
        {
            CreatedAt = CreatedAt,
            AppVersion = AppVersion ?? "",
            RosterCount = RosterCount,
            StudentCount = StudentCount,
            HasTimetable = HasTimetable,
            HasSettings = HasSettings,
            Files = Files ?? Array.Empty<string>()
        };
    }

    /// <summary>manifestVersion 缺失（0）视为旧包，不提示；其它非当前版本提示“仍会尝试”。</summary>
    private void CheckManifestVersion(int version, string filePath)
    {
        if (version == 0 || version == CurrentManifestVersion) return;
        LastWarning = $"备份清单版本为 {version}（当前程序支持 {CurrentManifestVersion}），可能由更新版本的 ClassPilot 创建；仍会尝试读取/恢复，若数据异常请先升级程序。";
        Log.Warn(LastWarning + " 文件：" + filePath);
    }

    private static (int RosterCount, int StudentCount) ReadRosterCounts(string path)
    {
        try
        {
            if (!File.Exists(path)) return (0, 0);
            var rosters = SafeJsonStore.Load(path, () => new List<Roster>());
            return (rosters.Count, rosters.Sum(r => r.Students.Count));
        }
        catch
        {
            return (0, 0);
        }
    }

    /// <summary>把常见英文异常翻译成用户可读的中文提示。</summary>
    private static string Friendly(Exception ex) => ex switch
    {
        FileNotFoundException => "找不到文件。",
        DirectoryNotFoundException => "找不到目标文件夹。",
        UnauthorizedAccessException => "没有权限访问该文件，请检查路径或改用其它位置。",
        IOException io => string.IsNullOrWhiteSpace(io.Message) ? "文件读写失败，可能被占用。" : io.Message,
        JsonException => "文件内容不是有效的 JSON 数据。",
        InvalidDataException => ex.Message,
        _ => ex.Message
    };
}
