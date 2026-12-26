using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;

namespace ClassPilot.Views;

/// <summary>
/// 课堂时段设置：每节起止时间/名称可编辑（精确到秒），午休/课间可编辑，支持新增/删除节次、
/// “从当前课表自动推算”，保存前做结束 &gt; 开始、时间不重叠的中文校验。
/// </summary>
public partial class PeriodSettingsWindow : Window
{
    private static readonly Brush SuccessBrush = MakeBrush("#22A06B");
    private static readonly Brush ErrorBrush = MakeBrush("#FF3030");
    private static readonly Brush NormalBrush = MakeBrush("#6B7280");

    private readonly ITimetableService _timetable;
    private readonly ObservableCollection<PeriodEditRow> _periods = new();
    private readonly ObservableCollection<BreakEditRow> _breaks = new();

    public PeriodSettingsWindow()
    {
        InitializeComponent();
        _timetable = AppServices.Current.Timetable;

        PeriodGrid.ItemsSource = _periods;
        BreakGrid.ItemsSource = _breaks;
        Loaded += (_, _) => ReloadFromService();
    }

    // =========================================================================
    // 载入 / 放弃修改
    // =========================================================================

    private void ReloadFromService()
    {
        var timetable = _timetable.Current;
        _periods.Clear();
        _breaks.Clear();

        var source = timetable.Periods.Count > 0 ? timetable.Periods : WeekTimetable.CreateDefault().Periods;
        foreach (var period in source)
        {
            _periods.Add(new PeriodEditRow
            {
                OriginalIndex = period.Index,
                Name = string.IsNullOrWhiteSpace(period.Name) ? $"第{period.Index}节" : period.Name,
                StartText = DayPeriodsMath.FormatTime(period.Start),
                EndText = DayPeriodsMath.FormatTime(period.End)
            });
        }

        // v1.15.0：Breaks 与 Periods 分别判断是否存在（旧代码用 Periods.Count 判断 Breaks，
        // 会让“只有课间数据”的课表丢失自定义课间，也会让空时段课表误用默认值）。
        var breaks = timetable.Breaks.Count > 0 ? timetable.Breaks : WeekTimetable.CreateDefault().Breaks;
        foreach (var segment in breaks)
        {
            _breaks.Add(new BreakEditRow
            {
                Name = segment.Name,
                StartText = DayPeriodsMath.FormatTime(segment.Start),
                EndText = DayPeriodsMath.FormatTime(segment.End)
            });
        }

        PeriodHint.Text = $"共 {_periods.Count} 节，最后一节 {(_periods.Count > 0 ? _periods[^1].EndText : "-")} 结束";
        SetStatus("已加载当前课表时段，修改后点击“保存”生效。", false);
    }

    private void OnReloadClick(object sender, RoutedEventArgs e)
    {
        ReloadFromService();
        SetStatus("已放弃未保存的修改。", false);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    // =========================================================================
    // 新增 / 删除
    // =========================================================================

    private void OnAddPeriodClick(object sender, RoutedEventArgs e)
    {
        var duration = TimeSpan.FromMinutes(45);
        var gap = TimeSpan.FromMinutes(10);
        TimeSpan start;
        TimeSpan end;

        if (_periods.Count == 0)
        {
            start = new TimeSpan(8, 0, 0);
            end = start + duration;
        }
        else if (DayPeriodsMath.TryParseTime(_periods[^1].StartText, out var lastStart) &&
                 DayPeriodsMath.TryParseTime(_periods[^1].EndText, out var lastEnd) && lastEnd > lastStart)
        {
            duration = lastEnd - lastStart;
            start = lastEnd + gap;
            end = start + duration;
        }
        else
        {
            start = new TimeSpan(8, 0, 0);
            end = start + duration;
        }

        var row = new PeriodEditRow
        {
            // 新增节次的索引必须唯一且大于现有索引：用“行数+1”在删过中间节次后会与保留的原索引撞车。
            OriginalIndex = _periods.Count == 0 ? 1 : Math.Max(_periods.Max(r => r.OriginalIndex), _periods.Count) + 1,
            Name = $"第{_periods.Count + 1}节",
            StartText = DayPeriodsMath.FormatTime(start),
            EndText = DayPeriodsMath.FormatTime(end)
        };
        _periods.Add(row);
        PeriodHint.Text = $"共 {_periods.Count} 节";
        PeriodGrid.SelectedItem = row;
        PeriodGrid.ScrollIntoView(row);
        SetStatus("已新增一节课，请填写名称与起止时间后保存。", false);
    }

    private void OnDeletePeriodClick(object sender, RoutedEventArgs e)
    {
        if (PeriodGrid.SelectedItem is not PeriodEditRow row)
        {
            SetStatus("请先在左侧表格中选中要删除的节次。", true);
            return;
        }
        _periods.Remove(row);
        RenumberDefaultPeriodNames();
        PeriodHint.Text = $"共 {_periods.Count} 节";
        SetStatus("已删除选中的节次（保存后生效）。", false);
    }

    private void RenumberDefaultPeriodNames()
    {
        for (var i = 0; i < _periods.Count; i++)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(_periods[i].Name ?? "", @"^第\s*\d+\s*节$"))
                _periods[i].Name = $"第{i + 1}节";
        }
    }

    private void OnAddBreakClick(object sender, RoutedEventArgs e)
    {
        var row = new BreakEditRow
        {
            Name = _breaks.Any(b => b.Name.Contains('午')) ? "大课间" : "午休",
            StartText = "09:40",
            EndText = "10:00"
        };
        _breaks.Add(row);
        BreakGrid.SelectedItem = row;
        BreakGrid.ScrollIntoView(row);
        SetStatus("已新增一个午休/课间时间段，请填写名称与起止时间。", false);
    }

    private void OnDeleteBreakClick(object sender, RoutedEventArgs e)
    {
        if (BreakGrid.SelectedItem is not BreakEditRow row)
        {
            SetStatus("请先在右侧表格中选中要删除的午休/课间。", true);
            return;
        }
        _breaks.Remove(row);
        SetStatus("已删除选中的午休/课间（保存后生效）。", false);
    }

    // =========================================================================
    // 保存（中文校验）
    // =========================================================================

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (!TryBuildPeriods(out var periods, out var indexMap, out var periodError))
        {
            SetStatus(periodError, true);
            return;
        }
        if (!TryBuildBreaks(out var breaks, out var breakError))
        {
            SetStatus(breakError, true);
            return;
        }

        try
        {
            _timetable.SetPeriods(periods);
            _timetable.SetBreaks(breaks);
            // v1.15.0：节次编号被 SetPeriods 按开始时间重排后，当日覆盖（换课/取消/临时时间表）也要按同一映射迁移，
            // 否则覆盖会落到别的节次上或被误丢。
            RemapOverrides(indexMap);
            ReloadFromService();
            SetStatus("保存成功！课堂时段与午休/课间已立即生效（含抽签窗口与上下课提示）。", false, success: true);
        }
        catch (Exception ex)
        {
            Log.Error("保存课堂时段失败", ex);
            SetStatus($"保存失败：{ex.Message}", true);
        }
    }

    /// <summary>重映射所有当日覆盖（内容没变的不写回，避免无谓刷新 UpdatedAt）。</summary>
    private void RemapOverrides(IReadOnlyDictionary<int, int> indexMap)
    {
        foreach (var existing in _timetable.Overrides.ToList())
        {
            var remapped = PeriodSettingsMath.RemapOverride(existing, indexMap);
            if (!PeriodSettingsMath.OverrideContentEquals(existing, remapped))
                _timetable.SetOverride(remapped);
        }
    }

    /// <summary>
    /// 校验并生成保存用的课堂时段。v1.15.0：每行以 OriginalIndex 作为“旧编号”（行身份），
    /// <paramref name="indexMap"/> 输出 旧编号→保存后新编号（按开始时间排序 1..N）；
    /// 传给 <see cref="ITimetableService.SetPeriods"/> 的 ClassPeriod.Index 仍是旧编号，
    /// 由 SetPeriods 用它建立“旧编号→新编号”映射并迁移课程（单双周条目一并保留）。
    /// </summary>
    private bool TryBuildPeriods(out List<ClassPeriod> periods, out Dictionary<int, int> indexMap, out string error)
    {
        periods = new List<ClassPeriod>();
        indexMap = new Dictionary<int, int>();
        error = "";
        if (_periods.Count == 0)
        {
            error = "至少需要保留一节课，请点击“新增一节”添加。";
            return false;
        }

        // 新增/自动推算出来的行可能没有编号或编号重复：先补成唯一旧编号（缺编号的行填最小未用编号，
        // 这样“空表自动补回 N 节”仍能继承原 1..N 的课程与单双周条目）。
        PeriodSettingsMath.EnsureUniqueOriginalIndexes(_periods);

        var drafts = new List<(PeriodEditRow Row, TimeSpan Start, TimeSpan End)>();
        for (var i = 0; i < _periods.Count; i++)
        {
            var row = _periods[i];
            var label = string.IsNullOrWhiteSpace(row.Name) ? $"第{i + 1}行" : row.Name;
            if (!DayPeriodsMath.TryParseTime(row.StartText, out var start))
            {
                error = $"{label}：开始时间“{row.StartText}”格式不正确，请填写 HH:mm 或 HH:mm:ss。";
                return false;
            }
            if (!DayPeriodsMath.TryParseTime(row.EndText, out var end))
            {
                error = $"{label}：结束时间“{row.EndText}”格式不正确，请填写 HH:mm 或 HH:mm:ss。";
                return false;
            }
            if (end <= start)
            {
                error = $"{label}：结束时间（{row.EndText}）必须晚于开始时间（{row.StartText}），请调整。";
                return false;
            }
            drafts.Add((row, start, end));
        }

        drafts.Sort((a, b) =>
        {
            var byStart = a.Start.CompareTo(b.Start);
            return byStart != 0 ? byStart : a.Row.OriginalIndex.CompareTo(b.Row.OriginalIndex);
        });
        for (var i = 1; i < drafts.Count; i++)
        {
            var prev = drafts[i - 1];
            var cur = drafts[i];
            if (cur.Start < prev.End)
            {
                error = $"“{Label(prev.Row)}”（{prev.Row.StartText}-{prev.Row.EndText}）与“{Label(cur.Row)}”（{cur.Row.StartText}-{cur.Row.EndText}）时间重叠，请调整。";
                return false;
            }
        }

        for (var i = 0; i < drafts.Count; i++)
        {
            var draft = drafts[i];
            var newIndex = i + 1;
            var oldIndex = draft.Row.OriginalIndex;
            indexMap[oldIndex] = newIndex;
            periods.Add(new ClassPeriod
            {
                // 这里保留“旧编号”（行身份），SetPeriods 会按开始时间把它规范为 1..N 并同步迁移课程
                Index = oldIndex,
                Name = string.IsNullOrWhiteSpace(draft.Row.Name) ? $"第{newIndex}节" : draft.Row.Name.Trim(),
                Start = draft.Start,
                End = draft.End
            });
        }
        return true;
    }

    private bool TryBuildBreaks(out List<BreakSegment> breaks, out string error)
    {
        breaks = new List<BreakSegment>();
        error = "";

        var drafts = new List<(BreakEditRow Row, TimeSpan Start, TimeSpan End)>();
        for (var i = 0; i < _breaks.Count; i++)
        {
            var row = _breaks[i];
            var label = string.IsNullOrWhiteSpace(row.Name) ? $"第{i + 1}行" : row.Name;
            if (!DayPeriodsMath.TryParseTime(row.StartText, out var start))
            {
                error = $"{label}：开始时间“{row.StartText}”格式不正确，请填写 HH:mm 或 HH:mm:ss。";
                return false;
            }
            if (!DayPeriodsMath.TryParseTime(row.EndText, out var end))
            {
                error = $"{label}：结束时间“{row.EndText}”格式不正确，请填写 HH:mm 或 HH:mm:ss。";
                return false;
            }
            if (end <= start)
            {
                error = $"{label}：结束时间（{row.EndText}）必须晚于开始时间（{row.StartText}），请调整。";
                return false;
            }
            drafts.Add((row, start, end));
        }

        drafts.Sort((a, b) => a.Start.CompareTo(b.Start));
        for (var i = 1; i < drafts.Count; i++)
        {
            if (drafts[i].Start < drafts[i - 1].End)
            {
                error = $"午休/课间“{Label(drafts[i - 1].Row)}”与“{Label(drafts[i].Row)}”时间重叠，请调整。";
                return false;
            }
        }

        foreach (var draft in drafts)
        {
            breaks.Add(new BreakSegment
            {
                Name = string.IsNullOrWhiteSpace(draft.Row.Name) ? "课间" : draft.Row.Name.Trim(),
                Start = draft.Start,
                End = draft.End
            });
        }
        return true;
    }

    // =========================================================================
    // 从当前课表自动推算
    // =========================================================================

    private void OnAutoInferClick(object sender, RoutedEventArgs e)
    {
        var timetable = _timetable.Current;
        // v1.15.0：全部从“当前表格文本”（含未保存修改）推算；表格缺失/无法解析时才回退已保存课表或默认值。
        var fallbackPeriods = timetable.Periods.Count > 0
            ? timetable.Periods
            : WeekTimetable.CreateDefault().Periods;
        var fallbackBreaks = timetable.Breaks.Count > 0
            ? timetable.Breaks
            : timetable.Periods.Count == 0 ? WeekTimetable.CreateDefault().Breaks : new List<BreakSegment>();
        var infer = PeriodSettingsMath.InferSchedule(
            _periods.Select(r => new PeriodInferRow { Name = r.Name, StartText = r.StartText, EndText = r.EndText }).ToList(),
            _breaks.Select(r => new PeriodInferRow { Name = r.Name, StartText = r.StartText, EndText = r.EndText }).ToList(),
            fallbackPeriods, fallbackBreaks);
        var rebuilt = infer.Periods;
        var count = infer.Count;

        for (var i = 0; i < _periods.Count && i < rebuilt.Count; i++)
        {
            _periods[i].StartText = DayPeriodsMath.FormatTime(rebuilt[i].Start);
            _periods[i].EndText = DayPeriodsMath.FormatTime(rebuilt[i].End);
        }
        while (_periods.Count < rebuilt.Count)
        {
            var i = _periods.Count;
            _periods.Add(new PeriodEditRow
            {
                Name = $"第{i + 1}节",
                StartText = DayPeriodsMath.FormatTime(rebuilt[i].Start),
                EndText = DayPeriodsMath.FormatTime(rebuilt[i].End)
            });
        }
        // 新增行没有原编号：按“最小未用编号”补唯一编号，保存时 SetPeriods 才能把旧课程正确重映射过来
        PeriodSettingsMath.EnsureUniqueOriginalIndexes(_periods);

        var lunchNote = infer.LunchEnd is { } lunchEnd
            ? $"；上午 {infer.MorningCount} 节，下午 {count - infer.MorningCount} 节从 {DayPeriodsMath.FormatTime(lunchEnd)} 开始"
            : "";
        SetStatus($"已按当前课表推算：每节 {(int)Math.Round(infer.Duration.TotalMinutes)} 分钟、课间 {(int)Math.Round(infer.Gap.TotalMinutes)} 分钟，共 {count} 节{lunchNote}。请检查后点击“保存”。", false, success: true);
    }

    // =========================================================================
    // 辅助
    // =========================================================================

    private static string Label(PeriodEditRow row) => string.IsNullOrWhiteSpace(row.Name) ? "未命名" : row.Name;

    private static string Label(BreakEditRow row) => string.IsNullOrWhiteSpace(row.Name) ? "课间" : row.Name;

    private void SetStatus(string message, bool isError, bool success = false)
    {
        StatusText.Text = message;
        StatusText.Foreground = isError ? ErrorBrush : success ? SuccessBrush : NormalBrush;
    }

    private static Brush MakeBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}

/// <summary>自动推算用的编辑行文本快照（不依赖 WPF 控件，便于单测）。</summary>
public sealed class PeriodInferRow
{
    public string Name { get; set; } = "";
    public string StartText { get; set; } = "";
    public string EndText { get; set; } = "";
}

/// <summary>
/// v1.15.0 课堂时段设置窗口的纯函数逻辑：自动推算、行旧编号规范化、
/// 以及节次重排后当日覆盖（换课/取消/临时时间表）的重映射。
/// </summary>
public static class PeriodSettingsMath
{
    public sealed class InferResult
    {
        public List<(TimeSpan Start, TimeSpan End)> Periods { get; init; } = new();
        public int Count { get; init; }
        public int MorningCount { get; init; }
        public TimeSpan Duration { get; init; }
        public TimeSpan Gap { get; init; }
        public TimeSpan? LunchEnd { get; init; }
    }

    /// <summary>
    /// 从当前表格文本重新推算所有节次起止：时长/课间取表格里有效行的中位数，
    /// 第一节开始时间取表格第一行，午休取表格里名称含“午”且时间有效的行；
    /// 表格缺省（空/无法解析）时才回退 <paramref name="fallbackPeriods"/> / <paramref name="fallbackBreaks"/>，再缺省用 45/10 分钟与 08:00。
    /// </summary>
    public static InferResult InferSchedule(
        IReadOnlyList<PeriodInferRow>? tablePeriods,
        IReadOnlyList<PeriodInferRow>? tableBreaks,
        IReadOnlyList<ClassPeriod>? fallbackPeriods,
        IReadOnlyList<BreakSegment>? fallbackBreaks)
    {
        tablePeriods ??= Array.Empty<PeriodInferRow>();
        tableBreaks ??= Array.Empty<PeriodInferRow>();
        fallbackPeriods ??= Array.Empty<ClassPeriod>();
        fallbackBreaks ??= Array.Empty<BreakSegment>();

        var count = tablePeriods.Count > 0 ? tablePeriods.Count : Math.Max(1, fallbackPeriods.Count);
        var saved = fallbackPeriods.Where(p => p is not null && p.End > p.Start).OrderBy(p => p.Start).ThenBy(p => p.Index).ToList();

        // 1) 统计当前表格里的典型节次时长与课间间隔（只使用表格文本，不混入已保存值）
        var durations = new List<TimeSpan>();
        var gaps = new List<TimeSpan>();
        TimeSpan? previousEnd = null;
        foreach (var row in tablePeriods)
        {
            if (row is null) continue;
            if (!DayPeriodsMath.TryParseTime(row.StartText, out var start) || !DayPeriodsMath.TryParseTime(row.EndText, out var end)) continue;
            if (end > start) durations.Add(end - start);
            if (previousEnd is not null && start > previousEnd.Value)
            {
                var between = start - previousEnd.Value;
                if (between >= TimeSpan.FromMinutes(1) && between <= TimeSpan.FromHours(2)) gaps.Add(between);
            }
            previousEnd = end;
        }

        // 2) 缺省回退：表格里没有可用时长/课间时，才用已保存课表统计
        if (durations.Count == 0)
            durations.AddRange(saved.Select(p => p.End - p.Start));
        if (gaps.Count == 0)
        {
            for (var i = 1; i < saved.Count; i++)
            {
                var between = saved[i].Start - saved[i - 1].End;
                if (between >= TimeSpan.FromMinutes(1) && between <= TimeSpan.FromHours(2)) gaps.Add(between);
            }
        }
        var duration = Median(durations) ?? TimeSpan.FromMinutes(45);
        var gap = Median(gaps) ?? TimeSpan.FromMinutes(10);

        // 3) 第一节开始时间：优先表格第一行；表空/首行解析失败才回退已保存/默认 08:00
        var firstStart = new TimeSpan(8, 0, 0);
        if (tablePeriods.Count > 0 && tablePeriods[0] is not null && DayPeriodsMath.TryParseTime(tablePeriods[0].StartText, out var tableFirst))
            firstStart = tableFirst;
        else if (saved.Count > 0)
            firstStart = saved[0].Start;

        // 4) 午休：优先当前表格文本，缺省时回退已保存课表（仅在仍有课表数据时；默认课表见调用方传入的 fallback）
        var lunch = ParseLunch(tableBreaks) ??
                    fallbackBreaks.Where(b => b is not null && b.End > b.Start && IsLunchName(b.Name))
                        .OrderBy(b => b.Start).FirstOrDefault();

        var morningCount = lunch is not null && count >= 6 ? (count + 1) / 2 : count;
        var rebuilt = new List<(TimeSpan Start, TimeSpan End)>();
        var cursor = firstStart;
        for (var i = 0; i < count; i++)
        {
            if (i == morningCount && lunch is not null && lunch.End > cursor) cursor = lunch.End;
            var end = cursor + duration;
            rebuilt.Add((cursor, end));
            cursor = end + gap;
        }

        return new InferResult
        {
            Periods = rebuilt,
            Count = count,
            MorningCount = morningCount,
            Duration = duration,
            Gap = gap,
            LunchEnd = lunch?.End
        };
    }

    private static BreakSegment? ParseLunch(IReadOnlyList<PeriodInferRow> rows)
    {
        foreach (var row in rows)
        {
            if (row is null || !IsLunchName(row.Name)) continue;
            if (!DayPeriodsMath.TryParseTime(row.StartText, out var start) || !DayPeriodsMath.TryParseTime(row.EndText, out var end)) continue;
            if (end <= start) continue;
            return new BreakSegment { Name = row.Name.Trim(), Start = start, End = end };
        }
        return null;
    }

    private static bool IsLunchName(string? name)
        => !string.IsNullOrWhiteSpace(name) && name.Contains('午');

    private static TimeSpan? Median(List<TimeSpan> values)
    {
        if (values.Count == 0) return null;
        var sorted = values.OrderBy(v => v).ToList();
        return sorted[sorted.Count / 2];
    }

    /// <summary>
    /// 为缺编号（&lt;=0）或重复编号的行补上唯一旧编号：优先填最小未用正整数（让新行继承被删/空位的旧编号），
    /// 已有效的编号保持不变。这样传给 SetPeriods 的旧编号唯一，旧编号→新编号映射不会撞车。
    /// </summary>
    public static void EnsureUniqueOriginalIndexes(IList<PeriodEditRow>? rows)
    {
        if (rows is null) return;
        var used = new HashSet<int>();
        var next = 1;
        foreach (var row in rows)
        {
            if (row is null) continue;
            if (row.OriginalIndex > 0 && used.Add(row.OriginalIndex)) continue;
            while (used.Contains(next)) next++;
            row.OriginalIndex = next;
            used.Add(next);
        }
    }

    /// <summary>
    /// 按“旧编号→新编号”映射重写某天的临时覆盖：换课、课程取消、时段取消、临时时间表逐项迁移；
    /// 指向已删除节次（不在映射里）的条目丢弃，临时时间表被丢空时置 null。
    /// </summary>
    public static DayOverride RemapOverride(DayOverride source, IReadOnlyDictionary<int, int> indexMap)
    {
        var result = new DayOverride
        {
            Date = source.Date,
            Note = source.Note,
            UpdatedAt = source.UpdatedAt
        };
        foreach (var (oldIndex, course) in source.CourseReplacements)
            if (indexMap.TryGetValue(oldIndex, out var newIndex)) result.CourseReplacements[newIndex] = course;
        foreach (var oldIndex in source.CancelledPeriods)
            if (indexMap.TryGetValue(oldIndex, out var newIndex)) result.CancelledPeriods.Add(newIndex);
        if (source.CancelledPeriodIndexes is not null)
        {
            result.CancelledPeriodIndexes = new HashSet<int>();
            foreach (var oldIndex in source.CancelledPeriodIndexes)
                if (indexMap.TryGetValue(oldIndex, out var newIndex)) result.CancelledPeriodIndexes.Add(newIndex);
        }
        if (source.PeriodsOverride is not null)
        {
            var periods = new List<ClassPeriod>();
            foreach (var period in source.PeriodsOverride)
            {
                if (period is null) continue;
                if (!indexMap.TryGetValue(period.Index, out var newIndex)) continue;
                var clone = period.Clone();
                clone.Index = newIndex;
                periods.Add(clone);
            }
            result.PeriodsOverride = periods.Count > 0 ? periods : null;
        }
        return result;
    }

    /// <summary>比较两个临时覆盖内容是否一致（忽略 UpdatedAt；null 与空集合视为等价）。</summary>
    public static bool OverrideContentEquals(DayOverride? a, DayOverride? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.Date != b.Date) return false;
        if (!string.Equals(a.Note, b.Note, StringComparison.Ordinal)) return false;
        if (a.CourseReplacements.Count != b.CourseReplacements.Count) return false;
        foreach (var (key, value) in a.CourseReplacements)
            if (!b.CourseReplacements.TryGetValue(key, out var other) || !string.Equals(value, other, StringComparison.Ordinal)) return false;
        if (!a.CancelledPeriods.SetEquals(b.CancelledPeriods)) return false;
        var aCancelled = a.CancelledPeriodIndexes ?? new HashSet<int>();
        var bCancelled = b.CancelledPeriodIndexes ?? new HashSet<int>();
        if (!aCancelled.SetEquals(bCancelled)) return false;

        var aPeriods = a.PeriodsOverride ?? new List<ClassPeriod>();
        var bPeriods = b.PeriodsOverride ?? new List<ClassPeriod>();
        if (aPeriods.Count != bPeriods.Count) return false;
        for (var i = 0; i < aPeriods.Count; i++)
        {
            if (aPeriods[i].Index != bPeriods[i].Index
                || !string.Equals(aPeriods[i].Name, bPeriods[i].Name, StringComparison.Ordinal)
                || aPeriods[i].Start != bPeriods[i].Start
                || aPeriods[i].End != bPeriods[i].End) return false;
        }
        return true;
    }
}

/// <summary>课堂时段表格行（可编辑）。</summary>
public sealed class PeriodEditRow : INotifyPropertyChanged
{
    private string _name = "";
    private string _startText = "";
    private string _endText = "";

    public int OriginalIndex { get; set; }

    public string Name
    {
        get => _name;
        set { if (_name == value) return; _name = value; OnPropertyChanged(); }
    }

    public string StartText
    {
        get => _startText;
        set { if (_startText == value) return; _startText = value; OnPropertyChanged(); }
    }

    public string EndText
    {
        get => _endText;
        set { if (_endText == value) return; _endText = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>午休/课间表格行（可编辑）。</summary>
public sealed class BreakEditRow : INotifyPropertyChanged
{
    private string _name = "";
    private string _startText = "";
    private string _endText = "";

    public string Name
    {
        get => _name;
        set { if (_name == value) return; _name = value; OnPropertyChanged(); }
    }

    public string StartText
    {
        get => _startText;
        set { if (_startText == value) return; _startText = value; OnPropertyChanged(); }
    }

    public string EndText
    {
        get => _endText;
        set { if (_endText == value) return; _endText = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
