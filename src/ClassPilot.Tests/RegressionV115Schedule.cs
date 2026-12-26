using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Models;
using ClassPilot.Core.Notices;
using ClassPilot.Core.Schedule;
using ClassPilot.Core.Timetable;
using ClassPilot.Core.WeekParityEngine;
using ClassPilot.Views;

namespace ClassPilot.Tests;

/// <summary>
/// v1.15.0 回归测试（B1：课表/时段/时间引擎/提醒）：D1、D2、D3、D4、D5、D6、D22、D23、D24、U15、S18。
/// </summary>
public static class RegressionV115Schedule
{
    // 2026-11-02 是周一。
    private static readonly DateTime Monday = new(2026, 11, 2);
    private static readonly DateOnly MondayDate = new(2026, 11, 2);

    private static DateTime At(int hour, int minute, int second = 0)
        => Monday.AddHours(hour).AddMinutes(minute).AddSeconds(second);

    private static (TimetableService Service, string TimetablePath, string OverridesPath) TempService()
    {
        var dir = TestFileBuilder.TempDir();
        var timetablePath = Path.Combine(dir, "timetable.json");
        var overridesPath = Path.Combine(dir, "overrides.json");
        return (new TimetableService(timetablePath, overridesPath), timetablePath, overridesPath);
    }

    /// <summary>5 节自定义名称的课表（周一有课），用于 D1 取消中间节次。</summary>
    private static WeekTimetable FivePeriodWeek()
    {
        var names = new[] { "早读", "第一节", "第二节", "第三节", "第四节" };
        var times = new (int Sh, int Sm, int Eh, int Em)[]
        {
            (8, 0, 8, 45), (8, 50, 9, 35), (9, 40, 10, 25), (10, 30, 11, 15), (11, 20, 12, 5)
        };
        var namesOut = names;
        var tt = new WeekTimetable { SourceFile = "v115.csv" };
        for (var i = 0; i < 5; i++)
        {
            tt.Periods.Add(new ClassPeriod
            {
                Index = i + 1,
                Name = namesOut[i],
                Start = new TimeSpan(times[i].Sh, times[i].Sm, 0),
                End = new TimeSpan(times[i].Eh, times[i].Em, 0)
            });
        }
        var courses = new[] { "语文", "数学", "英语", "物理", "化学" };
        tt.Days[DayOfWeek.Monday] = courses.Select((c, i) => new TimetableEntry { PeriodIndex = i + 1, Course = c }).ToList();
        tt.Breaks.Add(new BreakSegment { Name = "午休", Start = new TimeSpan(12, 5, 0), End = new TimeSpan(14, 0, 0) });
        return tt;
    }

    // =========================================================================
    // D1：临时时间表取消中间节次，保留原 Index 与自定义名称
    // =========================================================================

    [ClassPilotTest(Name = "v1.15 D1 取消第2、4节→保存→重新载入仍取消2、4且保留Index/名称/秒")]
    public static void D1_取消中间节次_保存重载仍正确()
    {
        var (service, timetablePath, overridesPath) = TempService();
        service.SetTimetable(FivePeriodWeek());

        // 首次打开：5 行，全未取消，名称/编号来自周课表
        var edits = DayPeriodsMath.BuildEditList(service.Current.Periods, null, null);
        Assert.Equal(5, edits.Count);
        Assert.Equal("1,2,3,4,5", string.Join(",", edits.Select(e => e.Index)));
        Assert.Equal("早读,第一节,第二节,第三节,第四节", string.Join(",", edits.Select(e => e.Name)));
        Assert.True(edits.All(e => !e.Cancelled));

        // 缩短第 1 节到 08:30:30（保留秒），取消第 2、4 节
        edits[0].EndText = "08:30:30";
        edits[1].Cancelled = true;
        edits[3].Cancelled = true;

        Assert.True(DayPeriodsMath.TryBuildPeriods(edits, out var periods, out var cancelled, out var error), error ?? "");
        Assert.Null(error);
        Assert.Equal(3, periods!.Count);
        Assert.Equal("1,3,5", string.Join(",", periods.Select(p => p.Index)), "保留原始 Index，不重排为 1..N");
        Assert.Equal("早读,第二节,第四节", string.Join(",", periods.Select(p => p.Name)), "保留自定义名称");
        Assert.Equal(new TimeSpan(8, 30, 30), periods[0].End, "保存到 Model 的 TimeSpan 保留秒");
        Assert.True(cancelled.SetEquals(new[] { 2, 4 }), "取消信息用显式集合表示");

        service.SetOverride(new DayOverride
        {
            Date = MondayDate,
            PeriodsOverride = periods,
            CancelledPeriodIndexes = cancelled,
            CourseReplacements = { [3] = "竞赛" }
        });

        // 模拟重启：重新从磁盘载入
        var reloaded = new TimetableService(timetablePath, overridesPath);
        var loaded = reloaded.GetOverride(MondayDate);
        Assert.NotNull(loaded);
        Assert.NotNull(loaded!.PeriodsOverride);
        Assert.Equal("1,3,5", string.Join(",", loaded.PeriodsOverride!.Select(p => p.Index)));
        Assert.Equal("早读,第二节,第四节", string.Join(",", loaded.PeriodsOverride!.Select(p => p.Name)));
        Assert.Equal(new TimeSpan(8, 30, 30), loaded.PeriodsOverride![0].End);
        Assert.NotNull(loaded.CancelledPeriodIndexes);
        Assert.True(loaded.CancelledPeriodIndexes!.SetEquals(new[] { 2, 4 }));
        Assert.Equal("竞赛", loaded.CourseReplacements[3]);

        // 再次打开编辑窗口：仍取消 2、4，其余保持原名/原 Index/原时间（第 1 节保留秒）
        var reopened = DayPeriodsMath.BuildEditList(reloaded.Current.Periods, loaded.PeriodsOverride, loaded.CancelledPeriodIndexes);
        Assert.Equal(5, reopened.Count);
        Assert.Equal("1,2,3,4,5", string.Join(",", reopened.Select(e => e.Index)));
        Assert.Equal("早读,第一节,第二节,第三节,第四节", string.Join(",", reopened.Select(e => e.Name)));
        Assert.Equal("2,4", string.Join(",", reopened.Where(e => e.Cancelled).Select(e => e.Index)));
        Assert.Equal("08:30:30", reopened[0].EndText);
        Assert.Equal("09:35", reopened[1].EndText);

        // 时间引擎：取消的节次不生成课次；替换优先于周课表；课程按原 Index 关联
        var schedule = new ScheduleService(reloaded, new ScheduleFakeSettingsService());
        var snap = schedule.SnapshotAt(At(9, 40));
        Assert.Equal(SchedulePhase.InClass, snap.Phase);
        Assert.Equal("1,3,5", string.Join(",", snap.Today.Select(o => o.PeriodIndex)));
        Assert.Equal("语文,竞赛,化学", string.Join(",", snap.Today.Select(o => o.Course)));
        Assert.Equal("早读,第二节,第四节", string.Join(",", snap.Today.Select(o => o.PeriodName)));

        // 8:45 落在被取消的第 2 节时段内 → 视为课间，下一节是第 3 节
        var cancelledSlot = schedule.SnapshotAt(At(8, 45));
        Assert.Equal(SchedulePhase.Break, cancelledSlot.Phase);
        Assert.Equal(3, cancelledSlot.Next!.PeriodIndex);
        Assert.Equal("竞赛", cancelledSlot.Next!.Course);
    }

    [ClassPilotTest(Name = "v1.15 D1 全部取消被拒绝且不生成覆盖")]
    public static void D1_全部取消被拒绝()
    {
        var edits = new List<DayPeriodEdit>
        {
            new() { Index = 1, Name = "早读", StartText = "08:00", EndText = "08:45", Cancelled = true },
            new() { Index = 2, Name = "第一节", StartText = "08:50", EndText = "09:35", Cancelled = true }
        };
        Assert.False(DayPeriodsMath.TryBuildPeriods(edits, out var periods, out var cancelled, out var error));
        Assert.Null(periods);
        Assert.True((error ?? "").Contains("至少要保留"), "全部取消应返回中文提示：" + error);
        Assert.Equal(0, cancelled.Count);

        // 空列表同样拒绝
        Assert.False(DayPeriodsMath.TryBuildPeriods(new List<DayPeriodEdit>(), out _, out _, out var emptyError));
        Assert.True((emptyError ?? "").Contains("没有"));
    }

    [ClassPilotTest(Name = "v1.15 D1 旧版“缺失即取消”仅用于兼容读取，显式集合优先")]
    public static void D1_旧数据兼容与显式取消()
    {
        var week = FivePeriodWeek();
        var basePeriods = week.Periods;
        // 旧版保存：只剩 1、3、5 节，且被重排成 1、3、5 之外的编号（这里模拟缺 2、4 的旧数据）
        var legacyOverride = new List<ClassPeriod>
        {
            new() { Index = 1, Name = "早读（旧）", Start = new TimeSpan(8, 0, 0), End = new TimeSpan(8, 30, 0) },
            new() { Index = 3, Name = "第二节（旧）", Start = new TimeSpan(9, 0, 0), End = new TimeSpan(9, 30, 0) },
            new() { Index = 5, Name = "第四节（旧）", Start = new TimeSpan(10, 0, 0), End = new TimeSpan(10, 30, 0) }
        };

        // 旧数据（CancelledPeriodIndexes 为 null）：缺失的 2、4 仍按取消显示，旧自定义名称保留
        var legacyEdits = DayPeriodsMath.BuildEditList(basePeriods, legacyOverride, null);
        Assert.Equal(5, legacyEdits.Count);
        Assert.Equal("2,4", string.Join(",", legacyEdits.Where(e => e.Cancelled).Select(e => e.Index)));
        Assert.Equal("早读（旧）", legacyEdits[0].Name);
        Assert.False(legacyEdits[0].Cancelled);
        Assert.Equal("08:30", legacyEdits[0].EndText);

        // 新版显式集合（即使为空）：不再把“缺失”当取消；未出现在覆盖里的节次沿用周课表时间
        var explicitEdits = DayPeriodsMath.BuildEditList(basePeriods, legacyOverride, Array.Empty<int>());
        Assert.Equal(5, explicitEdits.Count);
        Assert.True(explicitEdits.All(e => !e.Cancelled), "显式空集合 = 今天没有取消任何节次");
        Assert.Equal("09:35", explicitEdits[1].EndText, "未覆盖的节次回退到周课表");
        Assert.Equal("第一节", explicitEdits[1].Name);

        // 显式集合只认集合里的编号
        var explicitCancelled = DayPeriodsMath.BuildEditList(basePeriods, legacyOverride, new[] { 2 });
        Assert.Equal("2", string.Join(",", explicitCancelled.Where(e => e.Cancelled).Select(e => e.Index)));
        Assert.False(explicitCancelled[3].Cancelled, "显式集合下缺失的第 4 节不再被当作取消");

        // 清除时段时也要清掉“时段取消”集合，否则残留的取消记录会让整天覆盖删不掉
        var withPeriodCancel = new DayOverride { Date = MondayDate, CancelledPeriodIndexes = new HashSet<int> { 2 } };
        Assert.False(DayPeriodsMath.ShouldRemoveOverrideAfterClearingPeriods(withPeriodCancel));
        withPeriodCancel.PeriodsOverride = null;
        withPeriodCancel.CancelledPeriodIndexes = null;
        Assert.True(DayPeriodsMath.ShouldRemoveOverrideAfterClearingPeriods(withPeriodCancel));
    }

    [ClassPilotTest(Name = "v1.15 D1 两类取消与替换优先级：取消 > 替换 > 单双周 > 通用")]
    public static void D1_两类取消与替换优先级()
    {
        var week = FivePeriodWeek();
        // 第 3 节同时有单周专用与替换：替换优先；第 5 节仅单周专用；第 1 节课被课程取消；第 2 节被时段取消
        week.Days[DayOfWeek.Monday].Add(new TimetableEntry { PeriodIndex = 3, Course = "单周英语提高", Weeks = WeekType.Odd });
        week.Days[DayOfWeek.Monday].Add(new TimetableEntry { PeriodIndex = 5, Course = "单周化学实验", Weeks = WeekType.Odd });
        var timetable = new FakeTimetableService { Current = week };
        var settings = new ScheduleFakeSettingsService();
        settings.Current.EnableWeekParity = true;
        settings.Current.SemesterFirstWeekMonday = MondayDate;
        settings.Current.FirstWeekIsOdd = true;
        var parity = new WeekParityService(settings, () => Monday.AddHours(8));
        var schedule = new ScheduleService(timetable, settings);
        var scheduleParity = new ScheduleService(timetable, settings, parity);

        timetable.SetOverride(new DayOverride
        {
            Date = MondayDate,
            CourseReplacements = { [3] = "竞赛" },
            CancelledPeriods = { 1 },
            CancelledPeriodIndexes = new HashSet<int> { 2 }
        });

        var snap = scheduleParity.SnapshotAt(At(9, 40));
        Assert.Equal("3,4,5", string.Join(",", snap.Today.Select(o => o.PeriodIndex)));
        Assert.Equal("竞赛", snap.Today[0].Course, "替换优先于单双周专用");
        Assert.Equal("物理", snap.Today[1].Course);
        // 第 5 节无替换，注入单双周后看到单周专用“单周化学实验”
        Assert.Equal("单周化学实验", snap.Today[2].Course);

        // 只含通用条目的 ScheduleService（未注入单双周）看不到单周专用，回落到通用“化学”
        var odd = schedule.SnapshotAt(At(9, 40));
        Assert.Equal("3,4,5", string.Join(",", odd.Today.Select(o => o.PeriodIndex)));
        Assert.Equal("竞赛", odd.Today[0].Course);
        Assert.Equal("物理", odd.Today[1].Course);
        Assert.Equal("化学", odd.Today[2].Course);

        // 同时，显式时段取消不会写入课程取消集合（清除时段后课程取消仍保留，反之亦然）
        var ov = timetable.GetOverride(MondayDate)!;
        Assert.True(ov.CancelledPeriods.SetEquals(new[] { 1 }));
        Assert.True(ov.CancelledPeriodIndexes!.SetEquals(new[] { 2 }));
    }

    // =========================================================================
    // D2：时间解析/格式化统一（点/时/分/全角冒号/可选秒；非零秒保留显示）
    // =========================================================================

    [ClassPilotTest(Name = "v1.15 D2 统一时间解析与格式化：点/时/分/全角冒号/秒保留")]
    public static void D2_时间解析与格式化()
    {
        static TimeSpan Parse(string text)
        {
            Assert.True(DayPeriodsMath.TryParseTime(text, out var value), $"应能解析“{text}”");
            return value;
        }

        Assert.Equal(new TimeSpan(8, 30, 0), Parse("8点30分"));
        Assert.Equal(new TimeSpan(8, 5,0), Parse("8时5分"));
        Assert.Equal(new TimeSpan(8, 0, 0), Parse("8点"));
        Assert.Equal(new TimeSpan(8, 0, 0), Parse("8时"));
        Assert.Equal(new TimeSpan(8, 30, 0), Parse(" 08：30 "));
        Assert.Equal(new TimeSpan(8, 30, 15), Parse("8点30分15秒"));
        Assert.Equal(new TimeSpan(8, 30, 15), Parse("08:30:15"));
        Assert.Equal(new TimeSpan(23, 59, 59), Parse("23:59:59"));
        Assert.Equal(new TimeSpan(8, 0, 0), Parse("8:00"));

        Assert.False(DayPeriodsMath.TryParseTime(null, out _));
        Assert.False(DayPeriodsMath.TryParseTime("", out _));
        Assert.False(DayPeriodsMath.TryParseTime("8", out _), "裸数字不接受");
        Assert.False(DayPeriodsMath.TryParseTime("abc", out _));
        Assert.False(DayPeriodsMath.TryParseTime("24:00", out _));
        Assert.False(DayPeriodsMath.TryParseTime("08:60", out _));
        Assert.False(DayPeriodsMath.TryParseTime("08:00:60", out _));
        Assert.False(DayPeriodsMath.TryParseTime("08:00:1:2", out _));

        Assert.Equal("08:00", DayPeriodsMath.FormatTime(new TimeSpan(8, 0, 0)));
        Assert.Equal("08:30", DayPeriodsMath.FormatTime(new TimeSpan(8, 30, 0)));
        Assert.Equal("08:30:15", DayPeriodsMath.FormatTime(new TimeSpan(8, 30, 15)), "秒非零时保留显示");
        Assert.Equal("14:05:12", DayPeriodsMath.FormatTime(new TimeSpan(14, 5, 12)));

        // 保存到 Model 的 TimeSpan 保留秒；格式错误/结束不晚于开始继续给中文提示
        var edits = new List<DayPeriodEdit>
        {
            new() { Index = 1, Name = "早读", StartText = "8点00分20秒", EndText = "8点30分40秒" },
            new() { Index = 2, Name = "第一节", StartText = "08：40", EndText = "09:20" }
        };
        Assert.True(DayPeriodsMath.TryBuildPeriods(edits, out var periods, out _, out var error), error ?? "");
        Assert.Equal(new TimeSpan(8, 0, 20), periods![0].Start);
        Assert.Equal(new TimeSpan(8, 30, 40), periods[0].End);
        Assert.Equal("08:00:20", DayPeriodsMath.FormatTime(periods[0].Start));
        Assert.Equal("08:30:40", DayPeriodsMath.FormatTime(periods[0].End));
        Assert.Equal("08:40", DayPeriodsMath.FormatTime(periods[1].Start));

        Assert.False(DayPeriodsMath.TryBuildPeriods(new List<DayPeriodEdit>
        {
            new() { Index = 1, Name = "早读", StartText = "8点30分", EndText = "8点20分" }
        }, out _, out _, out var backwards));
        Assert.True((backwards ?? "").Contains("晚于开始"));
    }

    // =========================================================================
    // D3：PeriodSettingsWindow 自动推算/课间来源/保存索引与当日覆盖重映射
    // =========================================================================

    [ClassPilotTest(Name = "v1.15 D3 自动推算全部取当前表格文本（未被保存值污染）")]
    public static void D3_自动推算取当前表格文本()
    {
        // 已保存：08:00 开始、45 分钟、课间 10 分钟、午休 11:40-14:00
        var saved = FivePeriodWeek();
        var savedBreaks = new List<BreakSegment> { new() { Name = "午休", Start = new TimeSpan(11, 40, 0), End = new TimeSpan(14, 0, 0) } };

        // 表格（未保存）：08:10 开始、40 分钟、课间 15 分钟、午休 11:50-13:30
        var table = new List<PeriodInferRow>();
        var cursor = new TimeSpan(8, 10, 0);
        for (var i = 0; i < 6; i++)
        {
            table.Add(new PeriodInferRow { Name = $"第{i + 1}节", StartText = cursor.ToString(@"hh\:mm"), EndText = (cursor + TimeSpan.FromMinutes(40)).ToString(@"hh\:mm") });
            cursor += TimeSpan.FromMinutes(55);
        }
        var breaks = new List<PeriodInferRow> { new() { Name = "午休", StartText = "11:50", EndText = "13:30" } };

        var result = PeriodSettingsMath.InferSchedule(table, breaks, saved.Periods, savedBreaks);
        Assert.Equal(6, result.Count);
        Assert.Equal(TimeSpan.FromMinutes(40), result.Duration);
        Assert.Equal(TimeSpan.FromMinutes(15), result.Gap);
        Assert.Equal(3, result.MorningCount);
        Assert.Equal(new TimeSpan(8, 10, 0), result.Periods[0].Start, "第一节开始时间取当前表格第一行，而不是已保存的 08:00");
        Assert.Equal(new TimeSpan(8, 50, 0), result.Periods[0].End);
        // 下午第一节课从“表格里的午休结束 13:30”开始，而不是已保存的 14:00
        Assert.Equal(new TimeSpan(13, 30, 0), result.Periods[3].Start);
        Assert.Equal(new TimeSpan(14, 10, 0), result.Periods[3].End);
        Assert.Equal(new TimeSpan(13, 30, 0), result.LunchEnd);

        // 表格里把午休结束改成 13:00（未保存）→ 下午从 13:00 开始
        breaks[0].EndText = "13:00";
        var changed = PeriodSettingsMath.InferSchedule(table, breaks, saved.Periods, savedBreaks);
        Assert.Equal(new TimeSpan(13, 0, 0), changed.Periods[3].Start);
    }

    [ClassPilotTest(Name = "v1.15 D3 自动推算缺省时回退已保存/默认值")]
    public static void D3_自动推算缺省回退()
    {
        var saved = new List<ClassPeriod>
        {
            new() { Index = 1, Name = "第1节", Start = new TimeSpan(8, 0, 0), End = new TimeSpan(8, 45, 0) },
            new() { Index = 2, Name = "第2节", Start = new TimeSpan(8, 55, 0), End = new TimeSpan(9, 40, 0) },
            new() { Index = 3, Name = "第3节", Start = new TimeSpan(9, 50, 0), End = new TimeSpan(10, 35, 0) }
        };
        // 表格为空 → 用已保存的 3 节推算（45 分钟、课间 10 分钟、08:00 开始）
        var fallback = PeriodSettingsMath.InferSchedule(
            Array.Empty<PeriodInferRow>(), Array.Empty<PeriodInferRow>(), saved, Array.Empty<BreakSegment>());
        Assert.Equal(3, fallback.Count);
        Assert.Equal(TimeSpan.FromMinutes(45), fallback.Duration);
        Assert.Equal(TimeSpan.FromMinutes(10), fallback.Gap);
        Assert.Equal(new TimeSpan(8, 0, 0), fallback.Periods[0].Start);
        Assert.Equal(new TimeSpan(8, 55, 0), fallback.Periods[1].Start);
        Assert.Equal(new TimeSpan(9, 50, 0), fallback.Periods[2].Start);

        // 表格行存在但时间都无法解析 → 同样回退已保存统计；但首行开始时间仍回退已保存 08:00
        var badTable = new List<PeriodInferRow>
        {
            new() { Name = "第1节", StartText = "oops", EndText = "oops" },
            new() { Name = "第2节", StartText = "oops", EndText = "oops" }
        };
        var bad = PeriodSettingsMath.InferSchedule(badTable, Array.Empty<PeriodInferRow>(), saved, Array.Empty<BreakSegment>());
        Assert.Equal(2, bad.Count);
        Assert.Equal(TimeSpan.FromMinutes(45), bad.Duration);
        Assert.Equal(TimeSpan.FromMinutes(10), bad.Gap);
        Assert.Equal(new TimeSpan(8, 0, 0), bad.Periods[0].Start);

        // 既无表格也无已保存 → 默认 1 节、08:00-08:45
        var defaults = PeriodSettingsMath.InferSchedule(null, null, null, null);
        Assert.Equal(1, defaults.Count);
        Assert.Equal(TimeSpan.FromMinutes(45), defaults.Duration);
        Assert.Equal(TimeSpan.FromMinutes(10), defaults.Gap);
        Assert.Equal(new TimeSpan(8, 0, 0), defaults.Periods[0].Start);
        Assert.Equal(new TimeSpan(8, 45, 0), defaults.Periods[0].End);
    }

    [ClassPilotTest(Name = "v1.15 D3 行旧编号规范化：缺编号填最小未用、重复编号错开、保留原编号")]
    public static void D3_行旧编号规范化()
    {
        static PeriodEditRow Row(int original) => new() { OriginalIndex = original, Name = "x", StartText = "08:00", EndText = "08:45" };

        var rows = new List<PeriodEditRow> { Row(0), Row(0), Row(3), Row(3), Row(0) };
        PeriodSettingsMath.EnsureUniqueOriginalIndexes(rows);
        Assert.Equal("1,2,3,4,5", string.Join(",", rows.Select(r => r.OriginalIndex)));

        // 已有编号优先保留，缺编号行填最小未用（让新行继承被删/空位的旧编号）
        var keep = new List<PeriodEditRow> { Row(2), Row(0), Row(0) };
        PeriodSettingsMath.EnsureUniqueOriginalIndexes(keep);
        Assert.Equal("2,1,3", string.Join(",", keep.Select(r => r.OriginalIndex)));
        // 再次调用保持幂等
        PeriodSettingsMath.EnsureUniqueOriginalIndexes(keep);
        Assert.Equal("2,1,3", string.Join(",", keep.Select(r => r.OriginalIndex)));
    }

    [ClassPilotTest(Name = "v1.15 D3 当日覆盖重映射：换课/取消/临时时间表按同一映射迁移，被删节次丢弃")]
    public static void D3_当日覆盖重映射()
    {
        var date = MondayDate;
        var source = new DayOverride
        {
            Date = date,
            Note = "活动",
            CourseReplacements = { [1] = "语文阅读", [2] = "数学竞赛", [3] = null },
            CancelledPeriods = { 1, 2 },
            CancelledPeriodIndexes = new HashSet<int> { 2, 4 },
            PeriodsOverride = new List<ClassPeriod>
            {
                new() { Index = 1, Name = "第一节", Start = new TimeSpan(8, 0, 0), End = new TimeSpan(8, 30, 0) },
                new() { Index = 2, Name = "第二节", Start = new TimeSpan(8, 40, 0), End = new TimeSpan(9, 10, 0) },
                new() { Index = 4, Name = "第四节", Start = new TimeSpan(10, 0, 0), End = new TimeSpan(10, 30, 0) }
            }
        };
        // 旧编号 2 被删；1→1、3→2、4→3
        var map = new Dictionary<int, int> { [1] = 1, [3] = 2, [4] = 3 };
        var remapped = PeriodSettingsMath.RemapOverride(source, map);

        Assert.Equal("活动", remapped.Note);
        Assert.Equal(date, remapped.Date);
        Assert.Equal("语文阅读", remapped.CourseReplacements[1]);
        Assert.Equal(2, remapped.CourseReplacements.Count, "原第 2 节（被删）的换课应丢弃，只保留原 1、3 两条");
        Assert.False(remapped.CourseReplacements.Values.Contains("数学竞赛"), "被删节次的换课值不应残留/错位");
        Assert.True(remapped.CourseReplacements.ContainsKey(2) && remapped.CourseReplacements[2] is null);
        // 原第 3 节的“空课替换”（null）迁移到新第 2 节
        Assert.True(remapped.CancelledPeriods.SetEquals(new[] { 1 }), "原 1、2 取消：2 被删 → 只剩 1");
        Assert.True(remapped.CancelledPeriodIndexes!.SetEquals(new[] { 3 }), "时段取消原 2、4：2 被删丢弃、4→3");
        Assert.Equal("1,3", string.Join(",", remapped.PeriodsOverride!.Select(p => p.Index)));
        Assert.Equal("第一节,第四节", string.Join(",", remapped.PeriodsOverride!.Select(p => p.Name)));
        Assert.Equal(new TimeSpan(8, 0, 0), remapped.PeriodsOverride![0].Start);

        // 只有被删节次的覆盖 → 重映射后为空
        var onlyDeleted = new DayOverride
        {
            Date = date,
            CourseReplacements = { [2] = "数学竞赛" },
            CancelledPeriods = { 2 },
            CancelledPeriodIndexes = new HashSet<int> { 2 },
            PeriodsOverride = new List<ClassPeriod> { new() { Index = 2, Start = new TimeSpan(8, 0, 0), End = new TimeSpan(8, 30, 0) } }
        };
        var empty = PeriodSettingsMath.RemapOverride(onlyDeleted, map);
        Assert.True(empty.IsEmpty, "全部指向被删节次的覆盖重映射后应为空（随后被 SetOverride 删除）");
        Assert.Null(empty.PeriodsOverride);

        // 内容比较忽略 UpdatedAt，null 与空集合视为等价
        Assert.True(PeriodSettingsMath.OverrideContentEquals(
            new DayOverride { Date = date, CancelledPeriodIndexes = null },
            new DayOverride { Date = date, CancelledPeriodIndexes = new HashSet<int>() }));
        Assert.False(PeriodSettingsMath.OverrideContentEquals(source, remapped));
    }

    [ClassPilotTest(Name = "v1.15 D3 保存（SetPeriods）后索引规范为 1..N，单双周与当日覆盖随节次迁移")]
    public static void D3_保存重排不丢单双周与当日覆盖()
    {
        var (service, timetablePath, overridesPath) = TempService();
        var week = FivePeriodWeek();
        week.Days[DayOfWeek.Monday].Add(new TimetableEntry { PeriodIndex = 2, Course = "数学提高", Weeks = WeekType.Odd });
        service.SetTimetable(week);
        service.SetOverride(new DayOverride
        {
            Date = MondayDate,
            Note = "有覆盖",
            CourseReplacements = { [2] = "数学竞赛", [4] = "物理实验" },
            CancelledPeriodIndexes = new HashSet<int> { 4 },
            PeriodsOverride = new List<ClassPeriod>
            {
                new() { Index = 2, Name = "第一节", Start = new TimeSpan(7, 30, 0), End = new TimeSpan(8, 0, 0) },
                new() { Index = 4, Name = "第三节", Start = new TimeSpan(10, 0, 0), End = new TimeSpan(10, 30, 0) }
            }
        });

        // 模拟 PeriodSettingsWindow：行旧编号 1,2,4,5（删除第 3 节），并把原第 2 节调到最前
        var rows = new List<PeriodEditRow>
        {
            new() { OriginalIndex = 1, Name = "早读", StartText = "08:10", EndText = "08:50" },
            new() { OriginalIndex = 2, Name = "第一节", StartText = "07:30", EndText = "08:00" },
            new() { OriginalIndex = 4, Name = "第三节", StartText = "10:00", EndText = "10:40" },
            new() { OriginalIndex = 5, Name = "第四节", StartText = "10:50", EndText = "11:30" }
        };
        PeriodSettingsMath.EnsureUniqueOriginalIndexes(rows);

        // 与窗口 TryBuildPeriods 相同的产出：ClassPeriod.Index = 旧编号（行身份），列表按开始时间排序
        var sorted = rows.OrderBy(r => DayPeriodsMath.TryParseTime(r.StartText, out var s) ? s : TimeSpan.Zero).ToList();
        var periods = new List<ClassPeriod>();
        var map = new Dictionary<int, int>();
        for (var i = 0; i < sorted.Count; i++)
        {
            DayPeriodsMath.TryParseTime(sorted[i].StartText, out var s);
            DayPeriodsMath.TryParseTime(sorted[i].EndText, out var e);
            periods.Add(new ClassPeriod { Index = sorted[i].OriginalIndex, Name = sorted[i].Name, Start = s, End = e });
            map[sorted[i].OriginalIndex] = i + 1;
        }
        Assert.Equal("2,1,4,5", string.Join(",", periods.Select(p => p.Index)), "传给 SetPeriods 的是旧编号（行身份）");
        Assert.Equal(1, map[2]);
        Assert.Equal(2, map[1]);
        Assert.Equal(3, map[4]);
        Assert.Equal(4, map[5]);

        service.SetPeriods(periods);
        var after = service.Current;
        Assert.Equal("1,2,3,4", string.Join(",", after.Periods.Select(p => p.Index)), "SetPeriods 按开始时间规范为 1..N");
        Assert.Equal("07:30,08:10,10:00,10:50", string.Join(",", after.Periods.Select(p => DayPeriodsMath.FormatTime(p.Start))));
        Assert.Equal("第一节,早读,第三节,第四节", string.Join(",", after.Periods.Select(p => p.Name)));

        // 课程跟随节次身份迁移：原 2（数学）→ 新 1；原 1（语文）→ 新 2；原 4（物理）→ 新 3；原 5（化学）→ 新 4；原 3（英语，已删）丢弃
        Assert.Equal("数学", after.EntryAt(DayOfWeek.Monday, 1, WeekType.All)?.Course);
        Assert.Equal("数学提高", after.CourseAt(DayOfWeek.Monday, 1, WeekParity.Odd));
        Assert.Equal("数学提高", after.EntryAt(DayOfWeek.Monday, 1, WeekType.Odd)?.Course, "单周专用条目随原第 2 节迁移到新第 1 节");
        Assert.Equal("语文", after.EntryAt(DayOfWeek.Monday, 2, WeekType.All)?.Course);
        Assert.Equal("物理", after.EntryAt(DayOfWeek.Monday, 3, WeekType.All)?.Course, "原第 4 节（物理）→ 新第 3 节");
        Assert.Equal("化学", after.EntryAt(DayOfWeek.Monday, 4, WeekType.All)?.Course, "原第 5 节（化学）→ 新第 4 节");
        Assert.False(after.Days[DayOfWeek.Monday].Any(e => e.Course == "英语"), "被删的第 3 节课程不应残留/错位");

        // 当日覆盖按同一映射迁移并持久化
        var existing = service.GetOverride(MondayDate)!;
        var remapped = PeriodSettingsMath.RemapOverride(existing, map);
        service.SetOverride(remapped);
        var reloaded = new TimetableService(timetablePath, overridesPath);
        var loaded = reloaded.GetOverride(MondayDate)!;
        Assert.NotNull(loaded);
        Assert.Equal("数学竞赛", loaded.CourseReplacements[1], "原第 2 节换课 → 新第 1 节");
        Assert.Equal("物理实验", loaded.CourseReplacements[3], "原第 4 节换课 → 新第 3 节");
        Assert.True(loaded.CancelledPeriodIndexes!.SetEquals(new[] { 3 }), "原第 4 节时段取消 → 新第 3 节");
        Assert.Equal("1,3", string.Join(",", loaded.PeriodsOverride!.Select(p => p.Index)));
        Assert.Equal("第一节,第三节", string.Join(",", loaded.PeriodsOverride!.Select(p => p.Name)));
        Assert.Equal(new TimeSpan(7, 30, 0), loaded.PeriodsOverride![0].Start);
        Assert.Equal("有覆盖", loaded.Note);

        // 时间引擎按迁移后的覆盖生效：新第 1 节 07:30 被替换为“数学竞赛”，新第 3 节被时段取消
        var schedule = new ScheduleService(reloaded, new ScheduleFakeSettingsService());
        var snap = schedule.SnapshotAt(Monday.AddHours(7).AddMinutes(40));
        Assert.Equal(SchedulePhase.InClass, snap.Phase);
        Assert.Equal(1, snap.Current!.PeriodIndex);
        Assert.Equal("数学竞赛", snap.Current!.Course);
        Assert.Equal("第一节", snap.Current!.PeriodName);
        Assert.Equal("1", string.Join(",", snap.Today.Select(o => o.PeriodIndex)),
            "临时时间表覆盖只含迁移后的新第 1、3 节；新第 3 节（原第 4 节）被取消，其余节次不在覆盖里不生成课次");
    }

    // =========================================================================
    // D4：周视图今日有临时覆盖的格禁止内联编辑
    // =========================================================================

    [ClassPilotTest(Name = "v1.15 D4 今日覆盖格判定（课程取消/时段取消/替换含空课），未覆盖格可编辑")]
    public static void D4_今日覆盖格判定()
    {
        Assert.False(TimetableWindow.IsCellOverriddenToday(null, 1), "无覆盖 → 可正常编辑");

        var onlyNote = new DayOverride { Date = MondayDate, Note = "备注" };
        Assert.False(TimetableWindow.IsCellOverriddenToday(onlyNote, 1), "只有备注不算该格被覆盖");

        var byCourseCancel = new DayOverride { Date = MondayDate, CancelledPeriods = { 2 } };
        Assert.True(TimetableWindow.IsCellOverriddenToday(byCourseCancel, 2), "临时换课面板的取消 → 禁止内联编辑");
        Assert.False(TimetableWindow.IsCellOverriddenToday(byCourseCancel, 1), "今日未覆盖的格仍可编辑");

        var byPeriodCancel = new DayOverride { Date = MondayDate, CancelledPeriodIndexes = new HashSet<int> { 4 } };
        Assert.True(TimetableWindow.IsCellOverriddenToday(byPeriodCancel, 4), "临时时间表的取消 → 禁止内联编辑");
        Assert.False(TimetableWindow.IsCellOverriddenToday(byPeriodCancel, 3), "今日未覆盖的格仍可编辑");

        var byReplace = new DayOverride { Date = MondayDate, CourseReplacements = { [3] = "数学竞赛" } };
        Assert.True(TimetableWindow.IsCellOverriddenToday(byReplace, 3));
        Assert.False(TimetableWindow.IsCellOverriddenToday(byReplace, 2));

        var byEmptyReplace = new DayOverride { Date = MondayDate, CourseReplacements = { [5] = null } };
        Assert.True(TimetableWindow.IsCellOverriddenToday(byEmptyReplace, 5), "替换成空课（值 null）也算覆盖");
    }

    // =========================================================================
    // D6：导入窗口统一走服务预览重载 + 确认前校验预览与当前文件/工作表一致
    // =========================================================================

    [ClassPilotTest(Name = "v1.15 D6 服务带工作表预览重载（不改冻结接口）与确认前一致性校验")]
    public static void D6_服务预览重载与一致性校验()
    {
        var sheetA = new XlsxSheet { Name = "表A" };
        sheetA.Row("星期", "第1节", "第2节");
        sheetA.Row("周一", "语文", "数学");
        sheetA.Row("周二", "数学", "英语");
        var sheetB = new XlsxSheet { Name = "表B" };
        sheetB.Row("星期", "第1节", "第2节");
        sheetB.Row("周一", "物理", "化学");
        sheetB.Row("周三", "英语", "历史");
        var path = TestFileBuilder.WriteXlsx("v115-two-sheets.xlsx", sheetA, sheetB);

        var (service, _, _) = TempService();
        ITimetableService svc = service;
        // 自动选择最佳工作表（表头 + 两天课程，表A/表B 同分时按遍历顺序取第一个）
        var auto = svc.PreviewImport(path, null);
        Assert.NotNull(auto.Candidate);
        Assert.Equal(2, auto.Sheets.Count);
        Assert.True(auto.Sheets.Contains("表A") && auto.Sheets.Contains("表B"));
        Assert.NotNull(auto.SuggestedSheet);

        // 切换工作表：同一服务入口按 sheet 精确解析
        var previewA = svc.PreviewImport(path, "表A");
        Assert.Equal("表A", previewA.SuggestedSheet);
        Assert.Equal("语文", previewA.Candidate!.CourseAt(DayOfWeek.Monday, 1));
        Assert.True(string.IsNullOrEmpty(previewA.Candidate!.CourseAt(DayOfWeek.Wednesday, 1)));

        var previewB = svc.PreviewImport(path, "表B");
        Assert.Equal("表B", previewB.SuggestedSheet);
        Assert.Equal("物理", previewB.Candidate!.CourseAt(DayOfWeek.Monday, 1));
        Assert.Equal("历史", previewB.Candidate!.CourseAt(DayOfWeek.Wednesday, 2));
        Assert.True(string.IsNullOrEmpty(previewB.Candidate!.CourseAt(DayOfWeek.Tuesday, 1)));

        // 不存在的工作表：没有 Candidate + 中文 warning
        var missing = svc.PreviewImport(path, "不存在的工作表");
        Assert.Null(missing.Candidate);
        Assert.True(missing.Warnings.Any(w => w.Contains("不存在")), string.Join(" / ", missing.Warnings));

        // 确认导入使用与预览一致的 path+sheet，落盘结果与预览一致
        var imported = service.Import(path, previewB.SuggestedSheet);
        Assert.Equal("物理", imported.CourseAt(DayOfWeek.Monday, 1));
        Assert.Equal("历史", imported.CourseAt(DayOfWeek.Wednesday, 2));
        Assert.False(imported.Days.ContainsKey(DayOfWeek.Tuesday));

        // 一致性校验：路径（规范化后，忽略大小写）、文件修改时间、工作表任一不一致都需重新解析
        var writeTime = File.GetLastWriteTimeUtc(path);
        Assert.True(TimetableImportWindow.PreviewSourceMatches(path, writeTime, path, writeTime));
        Assert.True(TimetableImportWindow.PreviewSourceMatches(path, writeTime, path.ToUpperInvariant(), writeTime), "Windows 路径忽略大小写");
        Assert.False(TimetableImportWindow.PreviewSourceMatches(path, writeTime, path + ".other", writeTime), "路径变了");
        Assert.False(TimetableImportWindow.PreviewSourceMatches(path, writeTime, path, writeTime.AddSeconds(1)), "文件被改写");
        Assert.True(TimetableImportWindow.PreviewSheetMatches("表B", "表B"));
        Assert.False(TimetableImportWindow.PreviewSheetMatches("表B", "表A"), "切换了工作表");
        Assert.False(TimetableImportWindow.PreviewSheetMatches("表B", null), "下拉未选工作表");
    }

    // =========================================================================
    // D22：TimetableImporter 周次列优先、25 分钟自动课间阈值、占位行/上午下午
    // =========================================================================

    [ClassPilotTest(Name = "v1.15 D22 周次列优先于课程名后缀，冲突按列值并给 warning")]
    public static void D22_周次列优先于课程名后缀()
    {
        var sheet = new XlsxSheet { Name = "周次二义性" };
        sheet.Row("星期", "节次", "课程", "周次");
        sheet.Row("周一", "第1节", "语文（双）", "单周");   // 冲突：列优先 → 单周
        sheet.Row("周二", "第2节", "数学（单）", "双周");   // 冲突：列优先 → 双周
        sheet.Row("周三", "第3节", "英语（单）", "");       // 列为空 → 用后缀 → 单周
        sheet.Row("周四", "第4节", "物理（双）", "通用");   // 列=通用 → 用后缀 → 双周
        sheet.Row("周五", "第5节", "化学", "单周");         // 无后缀 → 用列 → 单周
        sheet.Row("周六", "第6节", "生物", "双周");         // 无后缀 → 用列 → 双周
        var path = TestFileBuilder.WriteXlsx("v115-weektype.xlsx", sheet);

        var preview = TimetableImporter.Preview(path);
        Assert.NotNull(preview.Candidate, string.Join(" / ", preview.Warnings));
        var tt = preview.Candidate!;

        WeekType WeeksOf(DayOfWeek day, int index)
            => tt.EntriesFor(day).First(e => e.PeriodIndex == index).Weeks;
        Assert.Equal(WeekType.Odd, WeeksOf(DayOfWeek.Monday, 1), "列=单周、后缀=双周 → 列优先");
        Assert.Equal(WeekType.Even, WeeksOf(DayOfWeek.Tuesday, 2), "列=双周、后缀=单周 → 列优先");
        Assert.Equal(WeekType.Odd, WeeksOf(DayOfWeek.Wednesday, 3), "列为空 → 回退后缀");
        Assert.Equal(WeekType.Even, WeeksOf(DayOfWeek.Thursday, 4), "列=通用 → 回退后缀");
        Assert.Equal(WeekType.Odd, WeeksOf(DayOfWeek.Friday, 5), "无后缀 → 用列");
        Assert.Equal(WeekType.Even, WeeksOf(DayOfWeek.Saturday, 6), "无后缀 → 用列");
        // 课程名去掉后缀
        Assert.Equal("语文", tt.EntriesFor(DayOfWeek.Monday).First(e => e.PeriodIndex == 1).Course);
        Assert.Equal("数学", tt.EntriesFor(DayOfWeek.Tuesday).First(e => e.PeriodIndex == 2).Course);

        // 两处冲突各给一条 warning，说明“已按周次列处理”
        var conflicts = preview.Warnings.Where(w => w.Contains("周次列与 (单)/(双) 后缀不一致")).ToList();
        Assert.Equal(2, conflicts.Count, string.Join(" / ", preview.Warnings));
        Assert.True(conflicts.All(w => w.Contains("已按周次列处理")));
    }

    private static string PreviewGap(int gapMinutes, out TimetableImportPreview preview)
    {
        var firstEnd = new TimeSpan(8, 45, 0);
        var secondStart = firstEnd + TimeSpan.FromMinutes(gapMinutes);
        var secondEnd = secondStart + TimeSpan.FromMinutes(45);
        string Range(TimeSpan s, TimeSpan e) => $"{s:hh\\:mm}-{e:hh\\:mm}";
        var sheet = new XlsxSheet { Name = $"间隔{gapMinutes}" };
        sheet.Row("", Range(new TimeSpan(8, 0, 0), firstEnd), Range(secondStart, secondEnd));
        sheet.Row("周一", "语文", "数学");
        var path = TestFileBuilder.WriteXlsx($"v115-gap-{gapMinutes}.xlsx", sheet);
        preview = TimetableImporter.Preview(path);
        Assert.NotNull(preview.Candidate, string.Join(" / ", preview.Warnings));
        return path;
    }

    [ClassPilotTest(Name = "v1.15 D22 自动课间阈值 25 分钟：24 不生成、25 生成、26 生成")]
    public static void D22_自动大课间阈值25分钟()
    {
        // 24 分钟：不自动生成课间
        PreviewGap(24, out var p24);
        Assert.Equal(0, p24.Candidate!.Breaks.Count, "间隔 24 分钟（<25）不应自动识别为课间");
        Assert.False(p24.Warnings.Any(w => w.Contains("已自动识别为")));

        // 25 分钟：恰好达到阈值 → 大课间 08:45-09:10
        PreviewGap(25, out var p25);
        var b25 = p25.Candidate!.Breaks;
        Assert.Equal(1, b25.Count, "间隔 25 分钟（==25）应自动识别为课间");
        Assert.Equal("大课间", b25[0].Name);
        Assert.Equal(new TimeSpan(8, 45, 0), b25[0].Start);
        Assert.Equal(new TimeSpan(9, 10, 0), b25[0].End);
        Assert.True(p25.Warnings.Any(w => w.Contains("间隔 25 分钟") && w.Contains("已自动识别为“大课间”")), string.Join(" / ", p25.Warnings));

        // 26 分钟：大课间 08:45-09:11
        PreviewGap(26, out var p26);
        var b26 = p26.Candidate!.Breaks;
        Assert.Equal(1, b26.Count);
        Assert.Equal("大课间", b26[0].Name);
        Assert.Equal(new TimeSpan(8, 45, 0), b26[0].Start);
        Assert.Equal(new TimeSpan(9, 11, 0), b26[0].End);
        Assert.Equal(2, p26.Candidate!.Periods.Count, "两节课仍然保留");
    }

    [ClassPilotTest(Name = "v1.15 D22 上午/下午占位行与“—”分隔行不生成幽灵节次，也不丢课")]
    public static void D22_占位行与上午下午不生成幽灵节次()
    {
        var sheet = new XlsxSheet { Name = "占位行" };
        sheet.Row("节次", "周一", "周二", "周三", "周四", "周五");
        sheet.Row("上午", "上午", "上午", "上午", "上午", "上午");
        sheet.Row("第1节", "语文", "数学", "英语", "物理", "化学");
        sheet.Row("第2节", "数学", "英语", "语文", "生物", "历史");
        sheet.Row("午休", "午休", "午休", "午休", "午休", "午休");
        sheet.Row("下午", "下午", "下午", "下午", "下午", "下午");
        sheet.Row("第3节", "英语", "语文", "数学", "化学", "物理");
        sheet.Row("—", "—", "—", "—", "—", "—");
        sheet.Row("", "—", "—", "—", "—", "—");
        var path = TestFileBuilder.WriteXlsx("v115-placeholder.xlsx", sheet);

        var preview = TimetableImporter.Preview(path);
        Assert.NotNull(preview.Candidate, string.Join(" / ", preview.Warnings));
        var tt = preview.Candidate!;

        // 只有 3 个真正的节次；“上午/下午”占位行与末尾“—”分隔行不产生额外节次
        Assert.Equal(3, tt.Periods.Count, "占位行不应生成幽灵节次：" + string.Join(",", tt.Periods.Select(p => $"{p.Index}:{p.TimeText}")));
        Assert.Equal("08:00-08:45,08:55-09:40,09:50-10:35", string.Join(",", tt.Periods.Select(p => p.TimeText)));
        Assert.Equal(15, tt.Days.Values.Sum(d => d.Count), "3 节 × 5 天课程都应保留");
        Assert.Equal("语文", tt.CourseAt(DayOfWeek.Monday, 1));
        Assert.Equal("数学", tt.CourseAt(DayOfWeek.Monday, 2));
        Assert.Equal("英语", tt.CourseAt(DayOfWeek.Monday, 3));
        Assert.Equal("物理", tt.CourseAt(DayOfWeek.Friday, 3));
        // “午休”行仍然识别为课间（第 2 节之后到第 3 节之前）
        Assert.True(tt.Breaks.Any(b => b.Name == "午休" && b.Start == new TimeSpan(9, 40, 0) && b.End == new TimeSpan(9, 50, 0)),
            "应保留午休：" + string.Join("，", tt.Breaks.Select(b => $"{b.Name} {b.TimeText}")));
    }

    // =========================================================================
    // D23：HasPeriodsOverride 只看有效归一化结果；只有非法时段覆盖的周末仍是无课日
    // =========================================================================

    [ClassPilotTest(Name = "v1.15 D23 有效时段覆盖判定与周末上课日判定")]
    public static void D23_有效覆盖与周末判定()
    {
        static ClassPeriod P(int index, int sh, int sm, int eh, int em)
            => new() { Index = index, Name = $"第{index}节", Start = new TimeSpan(sh, sm, 0), End = new TimeSpan(eh, em, 0) };

        // 解析器：null / 空 / 只有非法时段（End<=Start、Index<=0）都 = 无有效覆盖
        Assert.False(DayPeriodsResolver.HasPeriodsOverride(null));
        Assert.False(DayPeriodsResolver.HasPeriodsOverride(new DayOverride()));
        Assert.False(DayPeriodsResolver.HasPeriodsOverride(new DayOverride { PeriodsOverride = new List<ClassPeriod>() }));
        Assert.False(DayPeriodsResolver.HasPeriodsOverride(new DayOverride { PeriodsOverride = new List<ClassPeriod> { P(1, 9, 0, 8, 0) } }), "结束不晚于开始 = 非法");
        Assert.False(DayPeriodsResolver.HasPeriodsOverride(new DayOverride { PeriodsOverride = new List<ClassPeriod> { P(0, 8, 0, 8, 45) } }), "Index<=0 = 非法");
        Assert.False(DayPeriodsResolver.HasPeriodsOverride(new DayOverride { PeriodsOverride = new List<ClassPeriod> { P(1, 8, 0, 8, 0) } }), "开始=结束 = 非法");
        Assert.True(DayPeriodsResolver.HasPeriodsOverride(new DayOverride { PeriodsOverride = new List<ClassPeriod> { P(1, 8, 0, 8, 45) } }));
        // 混合合法与非法：只要归一化后非空即有效
        Assert.True(DayPeriodsResolver.HasPeriodsOverride(new DayOverride
        {
            PeriodsOverride = new List<ClassPeriod> { P(1, 9, 0, 8, 0), P(2, 8, 0, 8, 45) }
        }));

        // 周末：只含非法时段覆盖 / 空覆盖 / 无覆盖 → NoTimetable；只有合法覆盖才当上课日
        var (svc, tt, _) = ScheduleTestData.Create();
        var saturday = DateOnly.FromDateTime(ScheduleTestData.Saturday); // 2026-10-31 周六，周课表无课
        Assert.Equal(SchedulePhase.NoTimetable, svc.SnapshotAt(ScheduleTestData.AtSat(8, 10)).Phase);

        tt.SetOverride(new DayOverride { Date = saturday, Note = "坏数据", PeriodsOverride = new List<ClassPeriod> { P(1, 9, 0, 8, 0) } });
        var bad = svc.SnapshotAt(ScheduleTestData.AtSat(8, 10));
        Assert.Equal(SchedulePhase.NoTimetable, bad.Phase, "只有非法时段覆盖的周末不应被当成上课日");
        Assert.Equal(0, bad.Today.Count);

        tt.SetOverride(new DayOverride
        {
            Date = saturday,
            PeriodsOverride = new List<ClassPeriod> { P(1, 8, 0, 8, 45), P(2, 8, 55, 9, 40) },
            CourseReplacements = { [1] = "补课数学" }
        });
        var valid = svc.SnapshotAt(ScheduleTestData.AtSat(8, 10));
        Assert.Equal(SchedulePhase.InClass, valid.Phase, "含合法时段覆盖的周末才按调休补课上课日处理");
        Assert.Equal("补课数学", valid.Current!.Course);
        Assert.Equal(2, valid.Today.Count);
    }

    // =========================================================================
    // D24：ClassClock 跨午夜补发前一天的最后边界；BreakStarted 时间取真实边界
    // =========================================================================

    private static WeekTimetable CrossMidnightWeek()
    {
        // 一节晚自习：23:10:00-23:59:59（TimeSpan 不能表示 24:00:00，所以结束边界取 23:59:59）
        var week = new WeekTimetable();
        week.Periods.Add(new ClassPeriod { Index = 1, Name = "晚自习", Start = new TimeSpan(23, 10, 0), End = new TimeSpan(23, 59, 59) });
        week.Days[DayOfWeek.Monday] = new List<TimetableEntry> { new() { PeriodIndex = 1, Course = "语文" } };
        week.Days[DayOfWeek.Tuesday] = new List<TimetableEntry> { new() { PeriodIndex = 1, Course = "数学" } };
        return week;
    }

    [ClassPilotTest(Name = "v1.15 D24 跨午夜：23:59:58 仍在上课，00:00 之后补发 23:59:59 的下课/放学；休眠>5s只补最近状态")]
    public static void D24_跨午夜补发下课与放学()
    {
        var week = CrossMidnightWeek();
        var tt = new FakeTimetableService { Current = week };
        var settings = new ScheduleFakeSettingsService();
        var schedule = new ScheduleService(tt, settings);
        var beforeMidnight = new DateTime(2026, 11, 2, 23, 59, 58);
        var boundary = new DateTime(2026, 11, 2, 23, 59, 59);
        var afterMidnight = new DateTime(2026, 11, 3, 0, 0, 1);

        // 场景 A：正常 3 秒跨午夜（≤5s 容差）→ 同时补发 ClassEnded 与 SchoolEnded，时间都是前一天的 23:59:59
        var clock = new ClassClock(schedule, () => beforeMidnight);
        var events = new List<ClassTransitionEventArgs>();
        clock.Transition += (_, e) => events.Add(e);
        clock.PulseAt(beforeMidnight);
        Assert.Equal(SchedulePhase.InClass, clock.Current.Phase);
        Assert.Equal("语文", clock.Current.Current!.Course);
        clock.PulseAt(afterMidnight);
        clock.PulseAt(new DateTime(2026, 11, 3, 0, 0, 2)); // 之后不再重复

        var ended = events.Where(e => e.Kind == ClassTransitionKind.ClassEnded).ToList();
        var schools = events.Where(e => e.Kind == ClassTransitionKind.SchoolEnded).ToList();
        Assert.Equal(1, ended.Count);
        Assert.Equal(1, schools.Count);
        Assert.Equal(boundary, ended[0].Time, "跨午夜后应补发前一天最后一节 23:59:59 的下课");
        Assert.Equal("语文", ended[0].Current!.Course);
        Assert.Equal(1, ended[0].Current!.PeriodIndex);
        Assert.Null(ended[0].Next);
        Assert.Equal(boundary, schools[0].Time, "放学时间同样应为真实的结束边界");
        Assert.Equal(boundary, schools[0].Snapshot.SchoolEnd, "前一天的事件上下文应使用前一天快照（放学时间/节数正确）");
        Assert.Equal(1, schools[0].Snapshot.Today.Count);

        var endedToast = NoticeToastText.ForTransition(ended[0], 7000);
        var schoolToast = NoticeToastText.ForTransition(schools[0], 7000);
        Assert.Equal("放学", endedToast.Title);
        Assert.Equal("放学", schoolToast.Title);
        Assert.Equal(endedToast.Message, schoolToast.Message, "两条“放学”气泡文案相同，交给 U15 同刻去重");
        Assert.True(endedToast.Message.Contains("23:59"), endedToast.Message);

        // 场景 B：23:59:58 → 00:01:00（>5s 视为休眠恢复）→ 只补最近一个状态（放学），不补放积压
        var clockSleep = new ClassClock(schedule, () => beforeMidnight);
        var sleepEvents = new List<ClassTransitionEventArgs>();
        clockSleep.Transition += (_, e) => sleepEvents.Add(e);
        clockSleep.PulseAt(beforeMidnight);
        clockSleep.PulseAt(new DateTime(2026, 11, 3, 0, 1, 0));
        Assert.Equal(1, sleepEvents.Count, "休眠恢复只处理最近状态");
        Assert.Equal(ClassTransitionKind.SchoolEnded, sleepEvents[0].Kind);
        Assert.Equal(boundary, sleepEvents[0].Time);
        Assert.Equal(boundary, sleepEvents[0].Snapshot.SchoolEnd);
        Assert.Equal("放学", NoticeToastText.ForTransition(sleepEvents[0], 7000).Title);

        // 场景 C：更长的休眠（23:50:30 在上课 → 00:10）同样只补一条最近的“放学”
        var clockLongSleep = new ClassClock(schedule, () => new DateTime(2026, 11, 2, 23, 50, 30));
        var longSleepEvents = new List<ClassTransitionEventArgs>();
        clockLongSleep.Transition += (_, e) => longSleepEvents.Add(e);
        clockLongSleep.PulseAt(new DateTime(2026, 11, 2, 23, 50, 30));
        clockLongSleep.PulseAt(new DateTime(2026, 11, 3, 0, 10, 0));
        Assert.Equal(1, longSleepEvents.Count);
        Assert.Equal(ClassTransitionKind.SchoolEnded, longSleepEvents[0].Kind);
        Assert.Equal(boundary, longSleepEvents[0].Time);
    }

    [ClassPilotTest(Name = "v1.15 D24 BreakStarted.Time 取真实边界（采样抖动/跨秒不漂移；午休边界准确）")]
    public static void D24_休息边界时间准确()
    {
        var (svc, _, _) = ScheduleTestData.Create();

        // 正常 1 秒采样：08:44:59 → 08:45:00
        var clock = new ClassClock(svc, () => ScheduleTestData.At(8, 44, 59));
        var events = new List<ClassTransitionEventArgs>();
        clock.Transition += (_, e) => events.Add(e);
        clock.PulseAt(ScheduleTestData.At(8, 44, 59));
        clock.PulseAt(ScheduleTestData.At(8, 45, 0));
        var brk = events.First(e => e.Kind == ClassTransitionKind.BreakStarted);
        Assert.Equal(ScheduleTestData.At(8, 45, 0), brk.Time);
        Assert.Equal(ScheduleTestData.At(8, 45, 0), events.First(e => e.Kind == ClassTransitionKind.ClassEnded).Time);

        // 3 秒采样抖动：08:44:59 → 08:45:02，进入休息的真实边界仍是 08:45:00，而不是采样时刻 08:45:02
        var clockJitter = new ClassClock(svc, () => ScheduleTestData.At(8, 44, 59));
        var jitterEvents = new List<ClassTransitionEventArgs>();
        clockJitter.Transition += (_, e) => jitterEvents.Add(e);
        clockJitter.PulseAt(ScheduleTestData.At(8, 44, 59));
        clockJitter.PulseAt(ScheduleTestData.At(8, 45, 2));
        var jitterBreak = jitterEvents.First(e => e.Kind == ClassTransitionKind.BreakStarted);
        Assert.Equal(ScheduleTestData.At(8, 45, 0), jitterBreak.Time, "BreakStarted.Time 应为上一节结束的真实边界，而非采样时刻");
        Assert.Equal(jitterEvents.First(e => e.Kind == ClassTransitionKind.ClassEnded).Time, jitterBreak.Time);

        // 午休边界：11:39:59 → 11:40:02，边界 11:40:00，气泡标题“午休”
        var clockLunch = new ClassClock(svc, () => ScheduleTestData.At(11, 39, 59));
        var lunchEvents = new List<ClassTransitionEventArgs>();
        clockLunch.Transition += (_, e) => lunchEvents.Add(e);
        clockLunch.PulseAt(ScheduleTestData.At(11, 39, 59));
        clockLunch.PulseAt(ScheduleTestData.At(11, 40, 2));
        Assert.Equal(SchedulePhase.LunchBreak, clockLunch.Current.Phase);
        var lunch = lunchEvents.First(e => e.Kind == ClassTransitionKind.BreakStarted);
        Assert.Equal(ScheduleTestData.At(11, 40, 0), lunch.Time, "午休边界应为 11:40:00");
        Assert.Equal("午休", NoticeToastText.ForTransition(lunch, 7000).Title);
        Assert.Equal(4, lunchEvents.First(e => e.Kind == ClassTransitionKind.ClassEnded).Current!.PeriodIndex);
    }

    // =========================================================================
    // U15：同刻 ClassEnded + SchoolEnded 生成两条相同“放学”气泡 → NotificationService 去重
    // =========================================================================

    [ClassPilotTest(Name = "v1.15 U15 同一时刻相同“放学”气泡只展示一次；独立提醒/不同文案不受影响")]
    public static void U15_同刻放学气泡去重()
    {
        var (svc, _, _) = ScheduleTestData.Create();
        var snapshot = svc.SnapshotAt(ScheduleTestData.At(17, 30, 0));
        Assert.Equal(SchedulePhase.AfterSchool, snapshot.Phase);
        var lastOccurrence = snapshot.Today[^1];
        var classEnded = new ClassTransitionEventArgs
        {
            Kind = ClassTransitionKind.ClassEnded,
            Time = ScheduleTestData.At(17, 30, 0),
            Current = lastOccurrence,
            Next = null,
            Snapshot = snapshot
        };
        var schoolEnded = new ClassTransitionEventArgs
        {
            Kind = ClassTransitionKind.SchoolEnded,
            Time = ScheduleTestData.At(17, 30, 0),
            Current = lastOccurrence,
            Next = null,
            Snapshot = snapshot
        };
        var classEndedToast = NoticeToastText.ForTransition(classEnded, 7000);
        var schoolEndedToast = NoticeToastText.ForTransition(schoolEnded, 7000);
        Assert.Equal("放学", classEndedToast.Title);
        Assert.Equal(classEndedToast.Title, schoolEndedToast.Title);
        Assert.Equal(classEndedToast.Message, schoolEndedToast.Message);

        var now = new DateTime(2026, 11, 2, 17, 30, 0);
        var notices = new NotificationService(() => now);
        var toasts = new List<NoticeToast>();
        var dismissedCount = 0;
        notices.ToastRequested += (_, toast) => toasts.Add(toast);
        notices.ToastDismissed += (_, _) => dismissedCount++;

        // 第一条“放学”正常展示（会先收回旧气泡）
        notices.ShowClassEnd(classEnded);
        Assert.Equal(1, toasts.Count);
        Assert.Equal("放学", toasts[0].Title);
        Assert.Equal(1, dismissedCount);

        // 同一时刻紧跟着的 SchoolEnded 生成完全相同的气泡 → 去重：不展示、也不先收回正在显示的气泡
        notices.ShowClassEnd(schoolEnded);
        Assert.Equal(1, toasts.Count, "同一时刻相同的“放学”气泡只展示一次");
        Assert.Equal(1, dismissedCount, "被去重的重复项不应先收回正在显示的气泡");

        // 不同文案（普通下课）不受去重影响
        var midClassSnapshot = svc.SnapshotAt(ScheduleTestData.At(8, 45, 0));
        var normalEnd = new ClassTransitionEventArgs
        {
            Kind = ClassTransitionKind.ClassEnded,
            Time = ScheduleTestData.At(8, 45, 0),
            Current = midClassSnapshot.Today[0],
            Next = midClassSnapshot.Next,
            Snapshot = midClassSnapshot
        };
        notices.ShowClassEnd(normalEnd);
        Assert.Equal(2, toasts.Count, "不同 Title/Message 的提醒不受同刻去重影响");
        Assert.Equal("下课", toasts[1].Title);
        // 相同普通下课在同一时刻重复 → 去重
        notices.ShowClassEnd(normalEnd);
        Assert.Equal(2, toasts.Count);

        // 超过时间窗后，相同“放学”可以再次独立提醒
        now = now.Add(NotificationService.DuplicateToastWindow).Add(TimeSpan.FromMilliseconds(1));
        notices.ShowClassEnd(schoolEnded);
        Assert.Equal(3, toasts.Count, "超过去重时间窗后的独立提醒应正常展示");

        // 通用 ShowToast 不参与上下课同刻去重（用户连续操作/预览不受影响）
        var generic = new NoticeToast { Title = "提醒", Message = "已保存", HoldMilliseconds = 2000 };
        notices.ShowToast(generic);
        notices.ShowToast(generic);
        Assert.Equal(5, toasts.Count, "普通 ShowToast 的两次独立提醒不应被合并");
    }

    // =========================================================================
    // S18：UpcomingBoundaries 扫描上限 60 天、按最终结果凑满 count（稀疏课表/长假期）
    // =========================================================================

    private static WeekTimetable SinglePeriodWeek()
    {
        var week = new WeekTimetable();
        week.Periods.Add(new ClassPeriod { Index = 1, Name = "第1节", Start = new TimeSpan(8, 0, 0), End = new TimeSpan(8, 45, 0) });
        foreach (var day in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
            week.Days[day] = new List<TimetableEntry> { new() { PeriodIndex = 1, Course = "语文" } };
        return week;
    }

    [ClassPilotTest(Name = "v1.15 S18 稀疏课表请求满 count（40/60 条跨越多周，不受旧 9 天/raw*4 限制）")]
    public static void S18_稀疏课表请求满count()
    {
        var (svc, tt, _) = ScheduleTestData.Create();
        tt.Current = SinglePeriodWeek();
        var from = ScheduleTestData.At(7, 0);

        // 每天只有 1 节：2 个边界/工作日（08:00 上课、08:45 放学；最后一节下课已并入放学）
        var list = svc.UpcomingBoundaries(from, 40);
        Assert.Equal(40, list.Count, "稀疏课表（每天 1 节）请求 40 条应跨周补满，而不是被 9 天窗口截断");
        Assert.True(list.All(b => b.Time > from), "只返回严格未来");
        for (var i = 1; i < list.Count; i++)
            Assert.True(list[i].Time >= list[i - 1].Time, $"边界应按时间排序：{list[i - 1].Time} -> {list[i].Time}");
        var seen = new HashSet<(DateTime Time, ClassBoundaryKind Kind)>();
        foreach (var boundary in list)
            Assert.True(seen.Add((boundary.Time, boundary.Kind)), $"重复边界：{boundary.Time} {boundary.Kind}");
        Assert.Equal(ClassBoundaryKind.ClassStart, list[0].Kind);
        Assert.Equal(ScheduleTestData.At(8, 0), list[0].Time);
        Assert.Equal(ClassBoundaryKind.SchoolEnd, list[1].Kind);
        Assert.Equal(ScheduleTestData.At(8, 45), list[1].Time);
        // 40 条 = 20 个工作日 = 4 周 → 最后一条落在第 4 周周五 08:45（周一 + 25 天）
        Assert.Equal(ScheduleTestData.Monday.AddDays(25).AddHours(8).AddMinutes(45), list[^1].Time,
            "第 40 条应是第 4 周周五的放学");

        // 上限 60 条也能凑满（旧实现 raw.Count < count*4 与 9 天窗口都做不到）
        var full = svc.UpcomingBoundaries(from, 60);
        Assert.Equal(60, full.Count);
        Assert.True(full[^1].Time > list[^1].Time);
    }

    [ClassPilotTest(Name = "v1.15 S18 长假期（9 天窗口之外）后首节课仍能返回")]
    public static void S18_长假期后首节课()
    {
        var (svc, tt, _) = ScheduleTestData.Create();
        // 从 2026-11-02（周一）起连续 21 天（3 周）每天取消全部 8 节 → 下一個上课日是 2026-11-23（周一）
        for (var i = 0; i < 21; i++)
        {
            tt.SetOverride(new DayOverride
            {
                Date = DateOnly.FromDateTime(ScheduleTestData.Monday.AddDays(i)),
                CancelledPeriods = new HashSet<int>(Enumerable.Range(1, 8))
            });
        }

        var list = svc.UpcomingBoundaries(ScheduleTestData.At(7, 0), 2);
        Assert.Equal(2, list.Count, "长假期后的边界不应因 9 天扫描上限而丢失");
        var firstSchoolDay = new DateTime(2026, 11, 23, 0, 0, 0);
        Assert.Equal(firstSchoolDay.AddHours(8), list[0].Time, "假期后第一节应为 2026-11-23 08:00");
        Assert.Equal(ClassBoundaryKind.ClassStart, list[0].Kind);
        Assert.True(list[0].Title.Contains("语文"), list[0].Title);
        Assert.Equal(firstSchoolDay.AddHours(8).AddMinutes(45), list[1].Time);
        Assert.Equal(ClassBoundaryKind.ClassEnd, list[1].Kind);
    }

    // =========================================================================
    // L1（集成审计追加）：今日收尾“明日预告”识别 CancelledPeriodIndexes，全部取消时不得回退周课表
    // =========================================================================

    [ClassPilotTest(Name = "v1.15.1 L1 明日预告：全部节次取消→空；取消中间一节→不再显示；换课/单双周/临时时间表口径一致")]
    public static void L1_明日预告识别时段取消与空集合()
    {
        var week = FivePeriodWeek();
        var monday = DayOfWeek.Monday;

        // 1) 全部节次被“临时时间表取消”（D1 的显式集合），PeriodsOverride 为空集合 → 必须为空，不能回退周课表显示全部课程
        var allCancelled = new DayOverride
        {
            Date = MondayDate,
            PeriodsOverride = new List<ClassPeriod>(),
            CancelledPeriodIndexes = new HashSet<int> { 1, 2, 3, 4, 5 }
        };
        var empty = EndOfDayWindow.BuildTomorrowLines(week, allCancelled, monday, WeekParity.Odd, parityEnabled: false);
        Assert.Equal(0, empty.Count, "全部节次取消时明日预告应为空（不能回退周课表）：" + string.Join(" | ", empty));
        // 即使 PeriodsOverride 只保留 1..5 的列表但同时全部取消（防御性），也应为空
        allCancelled.PeriodsOverride = week.Periods.Select(p => p.Clone()).ToList();
        Assert.Equal(0, EndOfDayWindow.BuildTomorrowLines(week, allCancelled, monday, WeekParity.Odd, false).Count);

        // 2) 只取消中间第 3 节（显式集合，未改时间）→ 第 3 节不再显示，其余 4 节按开始时间顺序显示
        var cancelMiddle = new DayOverride { Date = MondayDate, CancelledPeriodIndexes = new HashSet<int> { 3 } };
        var mid = EndOfDayWindow.BuildTomorrowLines(week, cancelMiddle, monday, WeekParity.Odd, parityEnabled: false);
        Assert.Equal(4, mid.Count);
        Assert.Equal("第 1 节  语文    08:00-08:45", mid[0]);
        Assert.Equal("第 2 节  数学    08:50-09:35", mid[1]);
        Assert.Equal("第 4 节  物理    10:30-11:15", mid[2]);
        Assert.Equal("第 5 节  化学    11:20-12:05", mid[3]);
        Assert.False(mid.Any(l => l.StartsWith("第 3 节")), "被取消的第 3 节不应出现在明日预告");

        // 3) 临时换课面板取消 CancelledPeriods + 时段取消 CancelledPeriodIndexes 同时生效；换课优先；替换为空/null 不回退周课表
        var mixed = new DayOverride
        {
            Date = MondayDate,
            CancelledPeriods = { 1 },
            CancelledPeriodIndexes = new HashSet<int> { 3 },
            CourseReplacements = { [2] = "数学竞赛", [4] = null, [5] = "" }
        };
        var mixedLines = EndOfDayWindow.BuildTomorrowLines(week, mixed, monday, WeekParity.Odd, parityEnabled: false);
        Assert.Equal(1, mixedLines.Count, string.Join(" | ", mixedLines));
        Assert.Equal("第 2 节  数学竞赛    08:50-09:35", mixedLines[0]);

        // 4) 临时时间表（PeriodsOverride 保留原始 Index 3、5 并缩短）→ 使用覆盖后的时段；取消 4 → 只显示 3、5
        var shortened = new DayOverride
        {
            Date = MondayDate,
            PeriodsOverride = new List<ClassPeriod>
            {
                new() { Index = 3, Name = "第二节", Start = new TimeSpan(9, 0, 0), End = new TimeSpan(9, 30, 0) },
                new() { Index = 5, Name = "第四节", Start = new TimeSpan(9, 40, 0), End = new TimeSpan(10, 10, 0) }
            },
            CancelledPeriodIndexes = new HashSet<int>()
        };
        var shortLines = EndOfDayWindow.BuildTomorrowLines(week, shortened, monday, WeekParity.Odd, parityEnabled: false);
        Assert.Equal(2, shortLines.Count);
        Assert.Equal("第 3 节  英语    09:00-09:30", shortLines[0]);
        Assert.Equal("第 5 节  化学    09:40-10:10", shortLines[1]);

        // 5) 单双周口径与 ScheduleService 一致：开启时按 parity 解析专用条目，关闭时只看通用
        week.Days[DayOfWeek.Monday].Add(new TimetableEntry { PeriodIndex = 5, Course = "单周化学实验", Weeks = WeekType.Odd });
        var oddLines = EndOfDayWindow.BuildTomorrowLines(week, null, monday, WeekParity.Odd, parityEnabled: true);
        Assert.Equal("第 5 节  单周化学实验    11:20-12:05", oddLines[4]);
        var evenLines = EndOfDayWindow.BuildTomorrowLines(week, null, monday, WeekParity.Even, parityEnabled: true);
        Assert.Equal("第 5 节  化学    11:20-12:05", evenLines[4], "双周没有专用条目 → 回退通用课程");
        var parityOff = EndOfDayWindow.BuildTomorrowLines(week, null, monday, WeekParity.Odd, parityEnabled: false);
        Assert.Equal("第 5 节  化学    11:20-12:05", parityOff[4], "关闭单双周时忽略专用条目");

        // 6) 空 PeriodsOverride 且无取消 = 无覆盖（按契约回退周课表）
        var emptyNoCancel = new DayOverride { Date = MondayDate, PeriodsOverride = new List<ClassPeriod>(), CancelledPeriodIndexes = new HashSet<int>() };
        Assert.Equal(5, EndOfDayWindow.BuildTomorrowLines(week, emptyNoCancel, monday, WeekParity.Odd, false).Count);
    }
}
