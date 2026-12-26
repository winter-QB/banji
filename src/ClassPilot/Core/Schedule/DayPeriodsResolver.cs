using ClassPilot.Core.Models;

namespace ClassPilot.Core.Schedule;

/// <summary>
/// v1.7.0「当天临时时间表覆盖」的纯函数解析/归一化：
/// 当天优先使用 <see cref="DayOverride.PeriodsOverride"/>（按开始时间排序，保留节次原始 Index，
/// 取消的节次不写入列表、由 <see cref="DayOverride.CancelledPeriodIndexes"/> 显式记录），
/// 否则使用周课表的 <see cref="WeekTimetable.Periods"/>；覆盖只在对应日期生效（按日期 key，次日自动恢复）。
/// 供 ScheduleService 与 TimetableService 共用，便于单测。
/// </summary>
public static class DayPeriodsResolver
{
    /// <summary>该覆盖是否包含有效的当天时段覆盖（null/空列表/只有非法时段 = 无覆盖）。</summary>
    public static bool HasPeriodsOverride(DayOverride? dayOverride)
        => Normalize(dayOverride?.PeriodsOverride).Count > 0;

    /// <summary>
    /// 解析某天实际使用的课堂时段（返回副本，不修改原始数据）：
    /// 覆盖时段优先（过滤非法时间、按 Start 排序、保留原始 Index）；否则用周课表时段（同样排序、保留 Index）。
    /// v1.15.0：不再把 Index 重编号为 1..N —— DayOverride 的课程替换/取消都按原始 Index 关联，
    /// 一旦重编号会让“取消第 2、4 节”之类的映射整体错位。
    /// </summary>
    public static List<ClassPeriod> Resolve(WeekTimetable? timetable, DayOverride? dayOverride)
    {
        var overridden = Normalize(dayOverride?.PeriodsOverride);
        if (overridden.Count > 0) return overridden;
        return Normalize(timetable?.Periods);
    }

    /// <summary>
    /// 归一化一组时段：剔除 null/Index&lt;=0/结束不晚于开始的行，按开始时间排序（同一 Index 重复时保留最早一节），
    /// 保留原始 Index 与自定义名称（名称缺省补“第Index节”）。返回空列表表示没有可用时段。
    /// </summary>
    public static List<ClassPeriod> Normalize(IEnumerable<ClassPeriod>? periods)
    {
        var result = new List<ClassPeriod>();
        if (periods is null) return result;

        foreach (var period in periods)
        {
            if (period is null) continue;
            if (period.Index <= 0) continue;
            if (period.End <= period.Start) continue;
            result.Add(period.Clone());
        }
        result.Sort((a, b) =>
        {
            var byStart = a.Start.CompareTo(b.Start);
            return byStart != 0 ? byStart : a.Index.CompareTo(b.Index);
        });
        var deduped = new List<ClassPeriod>(result.Count);
        var seenIndexes = new HashSet<int>();
        foreach (var period in result)
        {
            if (!seenIndexes.Add(period.Index)) continue;
            if (string.IsNullOrWhiteSpace(period.Name)) period.Name = $"第{period.Index}节";
            deduped.Add(period);
        }
        return deduped;
    }

    /// <summary>
    /// 归一化“覆盖时段”字段：null/空列表 → null（表示无覆盖），否则返回归一化后的新列表。
    /// </summary>
    public static List<ClassPeriod>? NormalizeOverrideField(List<ClassPeriod>? periods)
    {
        var normalized = Normalize(periods);
        return normalized.Count == 0 ? null : normalized;
    }

    /// <summary>某节次（按当天解析后的编号）是否落在当天时段范围内。</summary>
    public static bool ContainsIndex(IReadOnlyList<ClassPeriod> periods, int index)
        => periods.Any(p => p.Index == index);
}
