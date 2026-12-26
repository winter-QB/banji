using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.IO;
using ClassPilot.Core.Models;

namespace ClassPilot.Core.Growth;

/// <summary>
/// 宠物陪伴养成服务（第二轮新增）：陪伴天数/摸头/抽签/分组/提示统计 + 成就解锁，纯本地。
/// 数据文件：%APPDATA%\ClassPilot\pet-growth.json
/// DaysUsed 的口径是“累计陪伴自然日”：首次使用到最后一次使用之间的自然日天数（不是实际打开窗口的天数，
/// 也不是连续登录天数；例如隔了 3 天再打开会把中间没打开的自然日一并计入）。界面文案统一为“累计陪伴自然日”。
/// 成就解锁时间：PetGrowthStats.Achievements 里保存为 “成就Id@解锁时间(ISO 8601)”；旧数据的纯 Id 仍可识别
/// （此时 UnlockedAt 为 default，因为旧版没有记录时间）。
/// </summary>
public sealed class PetGrowthService : IPetGrowthService
{
    private const char AchievementTimeSeparator = '@';

    private readonly string _path;
    private readonly Func<DateTime> _now;
    private PetGrowthStats _stats;

    public static readonly IReadOnlyList<(string Id, string Title, string Description, Func<PetGrowthStats, bool> Condition)> Definitions =
        new List<(string, string, string, Func<PetGrowthStats, bool>)>
        {
            ("first_day", "初次见面", "ClassPilot 第一次陪伴你上课", s => s.DaysUsed >= 1),
            ("pat_10", "摸头 10 次", "你是不是把它当猫了", s => s.PatCount >= 10),
            ("pat_100", "摸头 100 次", "它已经习惯被你摸了", s => s.PatCount >= 100),
            ("pick_10", "抽签新手", "累计抽签 10 次", s => s.PickCount >= 10),
            ("pick_100", "课堂气氛组", "累计抽签 100 次", s => s.PickCount >= 100),
            ("group_5", "分组小能手", "累计分组 5 次", s => s.GroupCount >= 5),
            ("days_7", "一周陪伴", "累计陪伴自然日达到 7 天（按首次到最后一次使用的自然日跨度计算，不要求连续打开）", s => s.DaysUsed >= 7),
            ("days_30", "满月纪念", "累计陪伴自然日达到 30 天（不要求连续打开）", s => s.DaysUsed >= 30),
            ("days_100", "老朋友", "累计陪伴自然日达到 100 天（不要求连续打开）", s => s.DaysUsed >= 100),
            ("notice_50", "上下课喇叭", "见证 50 次上下课", s => s.NoticeCount >= 50)
        };

    public PetGrowthService() : this(null, null) { }

    public PetGrowthService(string? filePath, Func<DateTime>? now)
    {
        _path = filePath ?? Path.Combine(AppPaths.Root, "pet-growth.json");
        _now = now ?? (() => DateTime.Now);

        var existed = File.Exists(_path);
        _stats = SafeJsonStore.Load(_path, () => new PetGrowthStats());
        _stats.Normalize();
        _stats.Achievements = NormalizeAchievementEntries(_stats.Achievements);

        // PetGrowthStats 的默认日期来自真实 DateTime.Now；测试/预览用注入时钟时会不一致
        // （例如在 11/6 用注入时钟首次启动，默认 LastUseDate 却是真实今天 11/7，跨天永远不加）。
        // 这里对“新建数据文件”用注入时钟重新初始化，保证与服务时钟一致。
        if (!existed)
        {
            var today = DateOnly.FromDateTime(_now());
            _stats.FirstUseDate = today;
            _stats.LastUseDate = today;
            _stats.DaysUsed = 1;
        }
    }

    public PetGrowthStats Stats => _stats;
    public event EventHandler? Changed;

    public IReadOnlyList<Achievement> Achievements
    {
        get
        {
            var unlocked = new List<Achievement>();
            foreach (var def in Definitions)
            {
                if (!IsUnlocked(def.Id)) continue;
                unlocked.Add(new Achievement
                {
                    Id = def.Id,
                    Title = def.Title,
                    Description = def.Description,
                    UnlockedAt = UnlockedAtOf(def.Id)
                });
            }
            return unlocked;
        }
    }

    public void RecordSessionStart()
    {
        var today = DateOnly.FromDateTime(_now());
        if (today > _stats.LastUseDate)
        {
            _stats.DaysUsed += today.DayNumber - _stats.LastUseDate.DayNumber;
            _stats.LastUseDate = today;
        }
        else if (today < _stats.FirstUseDate)
        {
            _stats.FirstUseDate = today;
        }
        _stats.SessionCount++;
        // 第一次启动也应立刻解锁“初次见面”这类按天数的成就。
        Touch();
    }

    public void RecordPat() { _stats.PatCount++; Touch(); }

    public void RecordPick() { _stats.PickCount++; Touch(); }

    public void RecordGroup() { _stats.GroupCount++; Touch(); }

    public void RecordNotice() { _stats.NoticeCount++; Touch(); }

    public void Reset()
    {
        var today = DateOnly.FromDateTime(_now());
        _stats = new PetGrowthStats
        {
            FirstUseDate = today,
            LastUseDate = today,
            DaysUsed = 1
        };
        _stats.Normalize();
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Touch()
    {
        var newlyUnlocked = new List<Achievement>();
        // 同一次 Touch 解锁的成就共用同一个时间戳
        var unlockedAt = _now();
        foreach (var def in Definitions)
        {
            if (IsUnlocked(def.Id)) continue;
            bool ok;
            try { ok = def.Condition(_stats); } catch { ok = false; }
            if (!ok) continue;
            // 解锁时间随成就 Id 一起写入 pet-growth.json（旧版纯 Id 仍能识别）
            _stats.Achievements.Add(def.Id + AchievementTimeSeparator + unlockedAt.ToString("O", CultureInfo.InvariantCulture));
            newlyUnlocked.Add(new Achievement
            {
                Id = def.Id,
                Title = def.Title,
                Description = def.Description,
                UnlockedAt = unlockedAt
            });
        }
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
        if (newlyUnlocked.Count > 0)
            Log.Info("解锁成就: " + string.Join("、", newlyUnlocked.Select(a => a.Title)));
    }

    // =========================================================================
    // 成就条目解析（“Id” 或 “Id@解锁时间”）
    // =========================================================================

    private static string AchievementIdOf(string? entry)
    {
        if (string.IsNullOrWhiteSpace(entry)) return "";
        var text = entry.Trim();
        var at = text.IndexOf(AchievementTimeSeparator);
        return (at >= 0 ? text[..at] : text).Trim();
    }

    private bool IsUnlocked(string id)
        => _stats.Achievements.Any(entry => string.Equals(AchievementIdOf(entry), id, StringComparison.Ordinal));

    private DateTime UnlockedAtOf(string id)
    {
        foreach (var entry in _stats.Achievements)
        {
            if (!string.Equals(AchievementIdOf(entry), id, StringComparison.Ordinal)) continue;
            var text = (entry ?? "").Trim();
            var at = text.IndexOf(AchievementTimeSeparator);
            if (at < 0) return default; // 旧版数据没有记录解锁时间
            return DateTime.TryParse(text[(at + 1)..], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time)
                ? time
                : default;
        }
        return default;
    }

    /// <summary>清理成就条目：去空、去重（同一 Id 只留一条；优先保留带解锁时间的条目）。</summary>
    private static List<string> NormalizeAchievementEntries(IEnumerable<string>? entries)
    {
        var order = new List<string>();
        var byId = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in entries ?? Enumerable.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var text = raw.Trim();
            var id = AchievementIdOf(text);
            if (id.Length == 0) continue;
            var hasTime = text.IndexOf(AchievementTimeSeparator) >= 0;
            if (byId.TryGetValue(id, out var existing))
            {
                // 已有条目没有时间、而当前条目有时间 → 用带时间的替换
                if (hasTime && existing.IndexOf(AchievementTimeSeparator) < 0) byId[id] = text;
                continue;
            }
            order.Add(id);
            byId[id] = text;
        }
        return order.Select(id => byId[id]).ToList();
    }

    private void Save() => SafeJsonStore.Save(_path, _stats);
}
