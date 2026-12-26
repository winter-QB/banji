using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Core.IO;

/// <summary>
/// 原子 JSON 存储：写 .tmp → 备份旧文件 → File.Replace / Move。
/// v1.15：只有 JSON 格式损坏（JsonException / 空内容 / 反序列化为 null）才隔离坏文件；
/// 短暂占用、权限不足等 IO 错误只记日志并尝试读取 .bak，绝不改名正常文件。
/// 原文件损坏且 .bak 可读时，优先回退 .bak 并用它恢复正式文件。
/// </summary>
public static class SafeJsonStore
{
    private static readonly object Gate = new();

    /// <summary>陈旧 .tmp 的默认清理阈值：超过该时间未修改的 *.tmp 才会被清理，避免误删正在进行的写入。</summary>
    public static readonly TimeSpan StaleTempAge = TimeSpan.FromHours(1);

    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static T Load<T>(string path, Func<T> fallback)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            CleanupStaleTempFiles(dir);
        }
        catch { /* 清理失败不影响读取 */ }

        string json;
        try
        {
            if (!File.Exists(path)) return fallback();
            json = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 短暂占用/权限问题不是文件损坏：原文件保持不动，只记日志并尝试从 .bak 读。
            Log.Error($"读取失败（原文件保留，不隔离）: {path}", ex);
            if (TryReadBackup<T>(path, out var backupValue, out _)) return backupValue;
            return fallback();
        }
        catch (Exception ex)
        {
            Log.Error($"读取失败: {path}", ex);
            return fallback();
        }

        try
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                Log.Warn($"JSON 文件内容为空，按损坏处理: {path}");
                return RecoverFromCorruption(path, fallback);
            }
            var value = JsonSerializer.Deserialize<T>(json, Options);
            if (value is null)
            {
                Log.Warn($"JSON 文件内容为 null，按损坏处理: {path}");
                return RecoverFromCorruption(path, fallback);
            }
            return value;
        }
        catch (JsonException ex)
        {
            Log.Error($"反序列化失败（内容损坏）: {path}", ex);
            return RecoverFromCorruption(path, fallback);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or FormatException)
        {
            // 转换器/类型不匹配等同样属于内容格式问题，按损坏处理。
            Log.Error($"反序列化失败（内容格式不兼容）: {path}", ex);
            return RecoverFromCorruption(path, fallback);
        }
    }

    /// <summary>损坏回退：优先使用可读的 .bak（并恢复正式文件），否则隔离坏文件后返回默认值。</summary>
    private static T RecoverFromCorruption<T>(string path, Func<T> fallback)
    {
        if (TryReadBackup<T>(path, out var value, out var backupJson) && backupJson is not null)
        {
            // 保留损坏原件（改名为 .corrupt-*），再用 .bak 的内容恢复正式文件。
            TryQuarantine(path);
            var tmp = path + ".restore-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, backupJson, new UTF8Encoding(false));
                File.Move(tmp, path, overwrite: true);
                Log.Info($"已从 .bak 恢复 JSON 文件: {path}");
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
                Log.Warn($"用 .bak 恢复正式文件失败（本次仍使用备份数据）: {path} :: {ex.Message}");
            }
            return value;
        }

        TryQuarantine(path);
        return fallback();
    }

    /// <summary>只读尝试读取 .bak：不修改正式文件，供 IO 占用/权限失败路径安全回退。</summary>
    private static bool TryReadBackup<T>(string path, out T value, out string? backupJson)
    {
        value = default!;
        backupJson = null;
        try
        {
            var bak = path + ".bak";
            if (!File.Exists(bak)) return false;
            var json = File.ReadAllText(bak, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json)) return false;
            var parsed = JsonSerializer.Deserialize<T>(json, Options);
            if (parsed is null) return false;
            value = parsed;
            backupJson = json;
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"读取备份文件失败（不影响原文件）: {path}.bak :: {ex.Message}");
            return false;
        }
    }

    public static void Save<T>(string path, T value)
    {
        _ = TrySave(path, value);
    }

    /// <summary>
    /// v1.15：原子保存并返回是否成功（调用方关键路径可据此提示用户）。
    /// 失败时保留原文件、记 Error、清理本次 .tmp；成功后旧内容保留在 .bak。
    /// </summary>
    public static bool TrySave<T>(string path, T value)
    {
        lock (Gate)
        {
            string? tmp = null;
            try
            {
                var fullPath = Path.GetFullPath(path);
                var dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                CleanupStaleTempFiles(dir);

                var json = JsonSerializer.Serialize(value, Options);
                tmp = fullPath + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));

                if (File.Exists(fullPath))
                {
                    var bak = fullPath + ".bak";
                    try
                    {
                        File.Replace(tmp, fullPath, bak, ignoreMetadataErrors: true);
                    }
                    catch
                    {
                        // 某些文件系统/杀毒软件不接受 File.Replace：先保留一份 .bak，再用原子覆盖移动替换。
                        try { File.Copy(fullPath, bak, overwrite: true); } catch { /* .bak 更新失败不阻断保存 */ }
                        File.Move(tmp, fullPath, overwrite: true);
                    }
                    tmp = null;
                }
                else
                {
                    File.Move(tmp, fullPath);
                    tmp = null;
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Error($"保存失败（原文件已保留）: {path}", ex);
                return false;
            }
            finally
            {
                if (tmp is not null)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
                }
            }
        }
    }

    /// <summary>
    /// 清理目录下陈旧的 *.tmp（Save/Load 时尽力调用）。只删超过 maxAge（默认 1 小时）未修改的文件，
    /// 不会碰正式文件、.bak、.corrupt-*；返回删除数量，永不抛出。
    /// </summary>
    public static int CleanupStaleTempFiles(string? directory, TimeSpan? maxAge = null, DateTime? nowUtc = null)
    {
        var deleted = 0;
        try
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return 0;
            var age = maxAge ?? StaleTempAge;
            var current = nowUtc ?? DateTime.UtcNow;
            foreach (var file in Directory.EnumerateFiles(directory, "*.tmp", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if (current - File.GetLastWriteTimeUtc(file) < age) continue;
                    File.Delete(file);
                    deleted++;
                }
                catch { /* 单个文件清理失败不影响其它文件 */ }
            }
            if (deleted > 0) Log.Info($"已清理陈旧临时文件 {deleted} 个: {directory}");
        }
        catch { /* 目录枚举失败忽略 */ }
        return deleted;
    }

    /// <summary>异步防抖保存（用于高频设置更改）。</summary>
    public static IDisposable DebouncedSave<T>(string path, Func<T> valueFactory, TimeSpan delay)
    {
        return new DebouncedSaver<T>(path, valueFactory, delay);
    }

    private static void TryQuarantine(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var target = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Move(path, target, overwrite: true);
            Log.Warn($"损坏文件已隔离: {target}");
        }
        catch
        {
            // ignore
        }
    }

    private sealed class DebouncedSaver<T> : IDisposable
    {
        private readonly string _path;
        private readonly Func<T> _factory;
        private readonly TimeSpan _delay;
        private readonly object _gate = new();
        private Timer? _timer;
        private bool _disposed;

        public DebouncedSaver(string path, Func<T> factory, TimeSpan delay)
        {
            _path = path;
            _factory = factory;
            _delay = delay;
        }

        public void Schedule()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _timer?.Dispose();
                _timer = new Timer(_ => Flush(), null, _delay, Timeout.InfiniteTimeSpan);
            }
        }

        public void Flush()
        {
            lock (_gate)
            {
                if (_disposed) return;
                Timer? timer = _timer;
                _timer = null;
                timer?.Dispose();
            }
            try
            {
                _ = TrySave(_path, _factory());
            }
            catch (Exception ex)
            {
                Log.Error("防抖保存失败", ex);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _timer?.Dispose();
                _timer = null;
            }
        }
    }
}
