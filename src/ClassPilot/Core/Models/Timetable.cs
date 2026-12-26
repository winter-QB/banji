namespace ClassPilot.Core.Models;

/// <summary>单双周标记（v1.4.0）。</summary>
public enum WeekType
{
    All = 0,
    Odd = 1,
    Even = 2
}

/// <summary>当前周是单周还是双周。</summary>
public enum WeekParity
{
    Odd = 0,
    Even = 1
}

/// <summary>手动覆盖当前单双周的模式（v1.4.0；可不用，不能没有）。</summary>
public enum WeekParityOverrideMode
{
    Auto = 0,
    Odd = 1,
    Even = 2
}

/// <summary>一节课的时间段（第 N 节）。课堂时段可完全自定义。</summary>
public sealed class ClassPeriod
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public TimeSpan Start { get; set; }
    public TimeSpan End { get; set; }

    public TimeSpan Duration => End - Start;
    public string TimeText => $"{Start:hh\\:mm}-{End:hh\\:mm}";

    public ClassPeriod Clone() => new() { Index = Index, Name = Name, Start = Start, End = End };
}

/// <summary>午休 / 大课间等非课堂时间段。</summary>
public sealed class BreakSegment
{
    public string Name { get; set; } = "午休";
    public TimeSpan Start { get; set; }
    public TimeSpan End { get; set; }

    public string TimeText => $"{Start:hh\\:mm}-{End:hh\\:mm}";
    public BreakSegment Clone() => new() { Name = Name, Start = Start, End = End };
}

public sealed class TimetableEntry
{
    public int PeriodIndex { get; set; }
    public string Course { get; set; } = "";
    /// <summary>v1.4.0：通用 / 仅单周 / 仅双周。旧数据默认通用。</summary>
    public WeekType Weeks { get; set; } = WeekType.All;

    public TimetableEntry Clone() => new() { PeriodIndex = PeriodIndex, Course = Course, Weeks = Weeks };
}

/// <summary>周课表：课堂时段 + 午休 + 每天每节的课程名。</summary>
public sealed class WeekTimetable
{
    /// <summary>v1.4.0：SchemaVersion 2 起 TimetableEntry 带单双周标记；旧数据读取时按通用处理。</summary>
    public int SchemaVersion { get; set; } = 2;
    public string? SourceFile { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public List<ClassPeriod> Periods { get; set; } = new();
    public List<BreakSegment> Breaks { get; set; } = new();
    public Dictionary<DayOfWeek, List<TimetableEntry>> Days { get; set; } = new();

    public bool IsEmpty => Periods.Count == 0;

    public IReadOnlyList<TimetableEntry> EntriesFor(DayOfWeek day)
        => Days.TryGetValue(day, out var list) ? list : Array.Empty<TimetableEntry>();

    /// <summary>按周类型筛选条目（v1.4.0）。</summary>
    public IReadOnlyList<TimetableEntry> EntriesFor(DayOfWeek day, WeekType weeks)
        => EntriesFor(day).Where(e => e.Weeks == weeks).ToList();

    public TimetableEntry? EntryAt(DayOfWeek day, int periodIndex, WeekType weeks)
        => EntriesFor(day).FirstOrDefault(e => e.PeriodIndex == periodIndex && e.Weeks == weeks);

    /// <summary>旧接口：优先通用，其次任意（编辑/兼容用）。</summary>
    public string? CourseAt(DayOfWeek day, int periodIndex)
        => EntryAt(day, periodIndex, WeekType.All)?.Course
           ?? EntriesFor(day).FirstOrDefault(e => e.PeriodIndex == periodIndex)?.Course;

    /// <summary>
    /// v1.4.0：按当前单双周解析课程。优先级：单/双专用条目 → 通用条目 → null。
    /// </summary>
    public string? CourseAt(DayOfWeek day, int periodIndex, WeekParity parity)
    {
        var specific = parity == WeekParity.Odd ? WeekType.Odd : WeekType.Even;
        return EntryAt(day, periodIndex, specific)?.Course
            ?? EntryAt(day, periodIndex, WeekType.All)?.Course;
    }

    public ClassPeriod? PeriodAt(int periodIndex)
        => Periods.FirstOrDefault(p => p.Index == periodIndex);

    public WeekTimetable Clone()
    {
        var copy = new WeekTimetable
        {
            SchemaVersion = SchemaVersion,
            SourceFile = SourceFile,
            UpdatedAt = UpdatedAt,
            Periods = Periods.Select(p => p.Clone()).ToList(),
            Breaks = Breaks.Select(b => b.Clone()).ToList(),
            Days = Days.ToDictionary(kv => kv.Key, kv => kv.Value.Select(e => e.Clone()).ToList())
        };
        return copy;
    }

    /// <summary>一周的默认示例课表（未导入时使用，课程名为空，界面显示“未设置”）。</summary>
    public static WeekTimetable CreateDefault()
    {
        var tt = new WeekTimetable();
        var starts = new[]
        {
            new TimeSpan(8, 0, 0), new TimeSpan(8, 55, 0), new TimeSpan(10, 0, 0), new TimeSpan(10, 55, 0),
            new TimeSpan(14, 0, 0), new TimeSpan(14, 55, 0), new TimeSpan(15, 50, 0), new TimeSpan(16, 45, 0)
        };
        for (int i = 0; i < starts.Length; i++)
        {
            tt.Periods.Add(new ClassPeriod
            {
                Index = i + 1,
                Name = $"第{i + 1}节",
                Start = starts[i],
                End = starts[i] + TimeSpan.FromMinutes(45)
            });
        }
        tt.Breaks.Add(new BreakSegment { Name = "午休", Start = new TimeSpan(11, 40, 0), End = new TimeSpan(14, 0, 0) });

        foreach (var day in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
        {
            tt.Days[day] = Enumerable.Range(1, starts.Length)
                .Select(i => new TimetableEntry { PeriodIndex = i, Course = "" })
                .ToList();
        }
        return tt;
    }
}

/// <summary>某一天的临时换课（换课/调课/取消）。</summary>
public sealed class DayOverride
{
    public DateOnly Date { get; set; }
    public string? Note { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    /// <summary>PeriodIndex → 替换后的课程名。null 或空表示“改成空课”。</summary>
    public Dictionary<int, string?> CourseReplacements { get; set; } = new();

    /// <summary>被取消的节次（如临时放假/活动）。</summary>
    public HashSet<int> CancelledPeriods { get; set; } = new();

    /// <summary>v1.7.0：当天临时时间表（提前放学 / 缩短课时等）。null 或空 = 使用常规时段。</summary>
    public List<ClassPeriod>? PeriodsOverride { get; set; }

    /// <summary>
    /// v1.15.0：当天临时时间表里被“取消”的节次（按课表的原始 Index 显式记录，不再用“PeriodsOverride 缺失”表示）。
    /// null = 旧版 overrides.json 没有该字段（兼容旧数据：PeriodsOverride 缺失的 Index 仍按取消显示）；
    /// 空集合 = 新版保存且今天没有取消任何节次。与 <see cref="CancelledPeriods"/>（临时换课面板的课程取消）互不影响。
    /// </summary>
    public HashSet<int>? CancelledPeriodIndexes { get; set; }

    public bool IsEmpty => CourseReplacements.Count == 0 && CancelledPeriods.Count == 0
        && (PeriodsOverride is null || PeriodsOverride.Count == 0)
        && (CancelledPeriodIndexes is null || CancelledPeriodIndexes.Count == 0)
        && string.IsNullOrWhiteSpace(Note);

    public DayOverride Clone() => new()
    {
        Date = Date,
        Note = Note,
        UpdatedAt = UpdatedAt,
        CourseReplacements = new Dictionary<int, string?>(CourseReplacements),
        CancelledPeriods = new HashSet<int>(CancelledPeriods),
        PeriodsOverride = PeriodsOverride?.Select(p => p.Clone()).ToList(),
        CancelledPeriodIndexes = CancelledPeriodIndexes is null ? null : new HashSet<int>(CancelledPeriodIndexes)
    };
}

/// <summary>v1.6.0：上课专注便签的吸附位置/朝向（4 角 × 水平/竖直）+ 自由拖动。</summary>
public enum FocusNotePlacement
{
    TopLeftHorizontal = 0,   // 左上角：水平便签，贴左上角向右延伸
    TopLeftVertical = 1,     // 上左角：竖直便签，贴左上角向下延伸
    BottomLeftHorizontal = 2,// 左下角：水平便签，贴左下角向右延伸
    BottomLeftVertical = 3,  // 下左角：竖直便签，贴左下角向上延伸
    TopRightHorizontal = 4,  // 右上角：水平便签，贴右上角向左延伸
    TopRightVertical = 5,    // 上右角：竖直便签，贴右上角向下延伸
    BottomRightHorizontal = 6, // 右下角：水平便签，贴右下角向左延伸
    BottomRightVertical = 7, // 下右角：竖直便签，贴右下角向上延伸
    Free = 8                 // 自由拖动
}
