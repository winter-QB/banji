using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;

namespace ClassPilot.Views;

/// <summary>v1.7.0：临时时间表窗口里的一节课的可编辑快照（便于纯函数测试）。</summary>
public sealed class DayPeriodEdit
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public string StartText { get; set; } = "";
    public string EndText { get; set; } = "";
    public bool Cancelled { get; set; }

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? $"第{Index}节" : Name;
}

/// <summary>
/// v1.7.0 临时时间表的纯函数逻辑：时间解析/格式化、“每节 40 分钟”重排、
/// 由基础时段 + 当天覆盖组装编辑行、校验并生成 PeriodsOverride、清除判断。
/// </summary>
public static class DayPeriodsMath
{
    /// <summary>
    /// v1.15.0 统一时间解析（DayPeriodsWindow 与 PeriodSettingsWindow 共用）：
    /// 支持 08:00 / 8:00 / 08:00:30 / 8点30分 / 8时30分 / 8点 / 全角冒号 / 首尾与中间空格；
    /// 秒可选（0~59），只接受带“: / 点 / 时”的时分写法（裸数字不接受）。
    /// </summary>
    public static bool TryParseTime(string? text, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = text.Trim()
            .Replace('：', ':')
            .Replace("点", ":")
            .Replace("时", ":")
            // “8点30分15秒” → 8:30:15；“8点30分” → 8:30:（末尾冒号再补 00 成 8:30:00）
            .Replace("分", ":")
            .Replace("秒", "")
            .Replace(" ", "")
            .Replace("\u3000", "")
            .Replace("\t", "");
        if (normalized.EndsWith(':')) normalized += "00"; // “8点”“8时”= 整点

        var parts = normalized.Split(':');
        if (parts.Length is < 2 or > 3) return false;
        if (parts[0].Length is < 1 or > 2) return false;
        if (parts[1].Length is < 1 or > 2) return false;
        if (parts.Length == 3 && parts[2].Length is < 1 or > 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)) return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)) return false;
        var seconds = 0;
        if (parts.Length == 3 && !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out seconds)) return false;
        if (hours is < 0 or > 23 || minutes is < 0 or > 59 || seconds is < 0 or > 59) return false;

        time = new TimeSpan(hours, minutes, seconds);
        return true;
    }

    /// <summary>v1.15.0 统一时间格式化：HH:mm；秒（或毫秒）非零时保留为 HH:mm:ss，避免丢秒。</summary>
    public static string FormatTime(TimeSpan time)
        => time.Seconds == 0 && time.Milliseconds == 0
            ? $"{(int)time.TotalHours:00}:{time.Minutes:00}"
            : $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";

    /// <summary>
    /// “每节 40 分钟”一键：保留各节当前开始时间（保持原有课间），结束 = 开始 + 40 分钟；
    /// 若开始时间早于上一节结束时间则顺延到上一节结束（不会重叠）。
    /// </summary>
    public static List<(TimeSpan Start, TimeSpan End)> ApplyFortyMinutes(
        IReadOnlyList<TimeSpan> currentStarts, int minutes = 40)
    {
        var result = new List<(TimeSpan Start, TimeSpan End)>();
        var duration = TimeSpan.FromMinutes(Math.Clamp(minutes, 10, 120));
        TimeSpan? previousEnd = null;
        foreach (var rawStart in currentStarts)
        {
            var start = rawStart;
            if (previousEnd is { } previous && start < previous) start = previous;
            var end = start + duration;
            result.Add((start, end));
            previousEnd = end;
        }
        return result;
    }

    /// <summary>
    /// 组装编辑行：基础时段 + 当天 PeriodsOverride（非空时）。
    /// v1.15.0：保留每节课的原始 Index 与自定义名称；取消状态由显式集合
    /// <paramref name="cancelledPeriodIndexes"/> 表示（null 且存在覆盖时按旧版“覆盖里缺失即取消”兼容读取）。
    /// </summary>
    public static List<DayPeriodEdit> BuildEditList(
        IReadOnlyList<ClassPeriod>? basePeriods, IReadOnlyList<ClassPeriod>? periodsOverride,
        IReadOnlyCollection<int>? cancelledPeriodIndexes = null)
    {
        var baseByIndex = new Dictionary<int, ClassPeriod>();
        foreach (var period in basePeriods ?? Array.Empty<ClassPeriod>())
            if (period is not null) baseByIndex[period.Index] = period;

        var hasOverride = periodsOverride is { Count: > 0 };
        var overrideByIndex = new Dictionary<int, ClassPeriod>();
        if (hasOverride)
            foreach (var period in periodsOverride!)
                if (period is not null) overrideByIndex[period.Index] = period;

        // 旧版 overrides.json 没有“取消节次集合”：退化为“覆盖里缺少的 Index = 取消”（只影响旧数据，新保存一律写显式集合）。
        var legacyMissingMeansCancelled = cancelledPeriodIndexes is null && hasOverride;

        var result = new List<DayPeriodEdit>();
        foreach (var index in baseByIndex.Keys.Union(overrideByIndex.Keys).OrderBy(i => i))
        {
            var hasBase = baseByIndex.TryGetValue(index, out var basePeriod);
            var hasOverrideValue = overrideByIndex.TryGetValue(index, out var overridePeriod);
            var source = hasOverrideValue ? overridePeriod! : basePeriod!;
            var cancelled = cancelledPeriodIndexes is not null
                ? cancelledPeriodIndexes.Contains(index)
                : legacyMissingMeansCancelled && !hasOverrideValue;
            var name = !string.IsNullOrWhiteSpace(source.Name)
                ? source.Name
                : hasBase && !string.IsNullOrWhiteSpace(basePeriod!.Name)
                    ? basePeriod.Name
                    : $"第{index}节";
            result.Add(new DayPeriodEdit
            {
                Index = index,
                Name = name,
                StartText = FormatTime(source.Start),
                EndText = FormatTime(source.End),
                Cancelled = cancelled
            });
        }
        return result;
    }

    /// <summary>
    /// 校验并生成 PeriodsOverride（v1.15.0）：跳过勾选“取消”的节次并输出取消索引集合；
    /// 保留每节课的原始 Index 与自定义名称，按开始时间排序但不再重编号（Index 是课程替换/取消的关联键）；
    /// 时间格式错误、结束不晚于开始、课节重叠、编号重复、全部取消 都会返回中文错误。
    /// </summary>
    public static bool TryBuildPeriods(
        IReadOnlyList<DayPeriodEdit>? edits, out List<ClassPeriod>? periods, out string? error)
        => TryBuildPeriods(edits, out periods, out _, out error);

    /// <summary>同 <see cref="TryBuildPeriods(IReadOnlyList{DayPeriodEdit}?, out List{ClassPeriod}?, out string?)"/>，额外输出被取消的节次 Index。</summary>
    public static bool TryBuildPeriods(
        IReadOnlyList<DayPeriodEdit>? edits, out List<ClassPeriod>? periods,
        out HashSet<int> cancelledIndexes, out string? error)
    {
        periods = null;
        cancelledIndexes = new HashSet<int>();
        error = null;
        if (edits is null || edits.Count == 0)
        {
            error = "今天没有可编辑的课节。";
            return false;
        }

        var seenIndexes = new HashSet<int>();
        foreach (var edit in edits.Where(e => e is not null))
        {
            if (edit.Index <= 0)
            {
                error = "有课节的编号无效，请关闭窗口后重新打开。";
                return false;
            }
            if (!seenIndexes.Add(edit.Index))
            {
                error = $"节次编号“{edit.Index}”重复，无法保存，请关闭窗口后重新打开。";
                return false;
            }
        }

        var active = new List<(DayPeriodEdit Edit, TimeSpan Start, TimeSpan End)>();
        var cancelled = new HashSet<int>();
        foreach (var edit in edits.Where(e => e is not null))
        {
            if (edit.Cancelled)
            {
                cancelled.Add(edit.Index);
                continue;
            }
            if (!TryParseTime(edit.StartText, out var start) || !TryParseTime(edit.EndText, out var end))
            {
                error = $"“{edit.DisplayName}”的时间格式不对，请用 HH:mm（如 08:00）。";
                return false;
            }
            if (end <= start)
            {
                error = $"“{edit.DisplayName}”的结束时间必须晚于开始时间。";
                return false;
            }
            active.Add((edit, start, end));
        }

        if (active.Count == 0)
        {
            error = "至少要保留一节课；如果今天全天不上课，请在课表管理里取消当天课程。";
            return false;
        }

        active.Sort((a, b) =>
        {
            var byStart = a.Start.CompareTo(b.Start);
            return byStart != 0 ? byStart : a.Edit.Index.CompareTo(b.Edit.Index);
        });
        for (var i = 1; i < active.Count; i++)
        {
            if (active[i].Start < active[i - 1].End)
            {
                error = $"“{active[i - 1].Edit.DisplayName}”与“{active[i].Edit.DisplayName}”的时间重叠，请调整。";
                return false;
            }
        }

        periods = active.Select(item => new ClassPeriod
        {
            Index = item.Edit.Index,
            Name = string.IsNullOrWhiteSpace(item.Edit.Name) ? $"第{item.Edit.Index}节" : item.Edit.Name.Trim(),
            Start = item.Start,
            End = item.End
        }).ToList();
        cancelledIndexes = cancelled;
        return true;
    }

    /// <summary>只清时段后，如果当天没有其它覆盖（换课/取消/备注）→ 需要 RemoveOverride 整天删掉。</summary>
    public static bool ShouldRemoveOverrideAfterClearingPeriods(DayOverride? existing)
        => existing is null || (existing.CourseReplacements.Count == 0
                                && existing.CancelledPeriods.Count == 0
                                && (existing.CancelledPeriodIndexes is null || existing.CancelledPeriodIndexes.Count == 0)
                                && string.IsNullOrWhiteSpace(existing.Note));
}

/// <summary>
/// v1.7.0 临时修改今天的课表时间（提前放学 / 缩短课时）：
/// 编辑各节起止、每节 40 分钟一键、每节可取消；应用写 DayOverride.PeriodsOverride（仅今天生效），
/// 清除只移除时段、保留当天临时换课/取消。
/// </summary>
public partial class DayPeriodsWindow : Window
{
    private static readonly Brush ErrorBrush = MakeBrush("#FF3030");
    private static readonly Brush OkBrush = MakeBrush("#22A06B");
    private static readonly Brush NormalBrush = MakeBrush("#6B7280");

    private readonly ITimetableService _timetable;
    // v1.15.0：不再固定为构造时刻的日期；每次加载/应用/清除前刷新，跨午夜后自动指向新的一天。
    private DateOnly _today = DateOnly.FromDateTime(DateTime.Now);
    private DateOnly _loadedFor = DateOnly.FromDateTime(DateTime.Now);
    private readonly List<RowControls> _rows = new();

    private sealed record RowControls(int Index, string Name, TextBox StartBox, TextBox EndBox, CheckBox CancelBox);

    public DayPeriodsWindow()
    {
        InitializeComponent();
        _timetable = AppServices.Current.Timetable;
        Loaded += (_, _) => LoadRows();
    }

    private void LoadRows()
    {
        RefreshToday();
        _loadedFor = _today;
        _rows.Clear();
        RowsPanel.Children.Clear();

        var timetable = _timetable.Current;
        var basePeriods = timetable.Periods.Count > 0
            ? timetable.Periods
            : WeekTimetable.CreateDefault().Periods;
        var dayOverride = _timetable.GetOverride(_today);
        var edits = DayPeriodsMath.BuildEditList(basePeriods, dayOverride?.PeriodsOverride, dayOverride?.CancelledPeriodIndexes);

        DateText.Text = $"今天 · {_today:yyyy 年 M 月 d 日}（{WeekdayText(_today.DayOfWeek)}）" +
                        "　仅今天生效，明天自动恢复";

        foreach (var edit in edits) AddRow(edit);

        if (edits.Count == 0)
        {
            ShowMessage("课表里还没有课堂时段：请先在「课表管理 → 课堂时段」设置好，再来调整今天的时间。", NormalBrush);
            FortyMinuteButton.IsEnabled = false;
            return;
        }

        FortyMinuteButton.IsEnabled = true;
        var extras = new List<string>();
        if (dayOverride is not null)
        {
            if (dayOverride.CourseReplacements.Count > 0) extras.Add($"{dayOverride.CourseReplacements.Count} 处换课");
            if (dayOverride.CancelledPeriods.Count > 0) extras.Add($"{dayOverride.CancelledPeriods.Count} 节取消");
        }
        var suffix = extras.Count > 0
            ? $" 今天已有临时换课/取消（{string.Join("、", extras)}），应用或清除时段都不会影响它们。"
            : "";
        ShowMessage("时间格式 HH:mm（如 08:00）；点“每节 40 分钟”可一键缩短课时；每节可单独勾选“取消”。" + suffix,
            NormalBrush);
    }

    private void AddRow(DayPeriodEdit edit)
    {
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });

        var label = new TextBlock
        {
            Text = $"第{edit.Index}节",
            FontFamily = (FontFamily)FindResource("Font.Medium"),
            FontSize = 13.5,
            Foreground = (Brush)FindResource("Brush.TextPrimary"),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        var startBox = new TextBox
        {
            Text = edit.StartText,
            Style = (Style)FindResource("Input.TextBox"),
            Width = 112,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 13
        };
        Grid.SetColumn(startBox, 1);
        grid.Children.Add(startBox);

        var endBox = new TextBox
        {
            Text = edit.EndText,
            Style = (Style)FindResource("Input.TextBox"),
            Width = 112,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 13
        };
        Grid.SetColumn(endBox, 2);
        grid.Children.Add(endBox);

        var note = new TextBlock
        {
            Text = "第 " + edit.Index + " 节",
            FontFamily = (FontFamily)FindResource("Font.Regular"),
            FontSize = 11.5,
            Foreground = (Brush)FindResource("Brush.TextTertiary"),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(note, 3);
        grid.Children.Add(note);

        var cancelBox = new CheckBox
        {
            Content = "取消",
            IsChecked = edit.Cancelled,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12.5,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        Grid.SetColumn(cancelBox, 4);
        grid.Children.Add(cancelBox);

        void UpdateEnabled()
        {
            var cancelled = cancelBox.IsChecked == true;
            startBox.IsEnabled = !cancelled;
            endBox.IsEnabled = !cancelled;
            note.Text = cancelled ? "今天取消（仍可随时恢复）" : "第 " + edit.Index + " 节";
        }
        cancelBox.Checked += (_, _) => UpdateEnabled();
        cancelBox.Unchecked += (_, _) => UpdateEnabled();
        UpdateEnabled();

        RowsPanel.Children.Add(grid);
        _rows.Add(new RowControls(edit.Index, edit.Name, startBox, endBox, cancelBox));
    }

    // =========================================================================
    // 按钮
    // =========================================================================

    private void OnFortyMinuteClick(object sender, RoutedEventArgs e)
    {
        var active = _rows.Where(r => r.CancelBox.IsChecked != true).ToList();
        if (active.Count == 0)
        {
            ShowMessage("没有可调整的课节：请先取消勾选“取消”。", ErrorBrush);
            return;
        }

        var starts = new List<TimeSpan>();
        foreach (var row in active)
        {
            if (!DayPeriodsMath.TryParseTime(row.StartBox.Text, out var start))
            {
                ShowMessage($"“第{row.Index}节”的开始时间格式不对，请用 HH:mm（如 08:00）。", ErrorBrush);
                return;
            }
            starts.Add(start);
        }

        var adjusted = DayPeriodsMath.ApplyFortyMinutes(starts);
        for (var i = 0; i < active.Count; i++)
        {
            active[i].StartBox.Text = DayPeriodsMath.FormatTime(adjusted[i].Start);
            active[i].EndBox.Text = DayPeriodsMath.FormatTime(adjusted[i].End);
        }
        ShowMessage("已按各节当前开始时间重排为每节 40 分钟（如与上一节重叠会自动顺延），点“应用今天”生效。", OkBrush);
    }

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        RefreshToday();
        if (_loadedFor != _today)
        {
            // 窗口一直开到跨天：表格里是昨天的课表，不能直接写到今天；先重新载入今天的行请用户确认。
            LoadRows();
            ShowMessage("已跨天，已切换为今天的课表（昨天未应用的修改已放弃），请确认后再点“应用今天”。", NormalBrush);
            return;
        }
        try
        {
            var edits = _rows.Select(row => new DayPeriodEdit
            {
                Index = row.Index,
                Name = row.Name,
                StartText = row.StartBox.Text.Trim(),
                EndText = row.EndBox.Text.Trim(),
                Cancelled = row.CancelBox.IsChecked == true
            }).ToList();

            if (!DayPeriodsMath.TryBuildPeriods(edits, out var periods, out var cancelledIndexes, out var error))
            {
                ShowMessage(error ?? "时间设置不合法。", ErrorBrush);
                return;
            }

            var existing = _timetable.GetOverride(_today)?.Clone() ?? new DayOverride { Date = _today };
            existing.Date = _today;
            existing.UpdatedAt = DateTime.Now;
            existing.PeriodsOverride = periods;
            // v1.15.0：显式记录被取消的节次（空集合表示“新版保存且没有取消”，不再让旧版“缺失即取消”误判）
            existing.CancelledPeriodIndexes = cancelledIndexes;
            _timetable.SetOverride(existing);
            AppServices.Current.Clock.Refresh();

            LoadRows();
            var cancelledNote = cancelledIndexes.Count > 0 ? $"，取消 {cancelledIndexes.Count} 节" : "";
            ShowMessage($"已应用今天的临时时间表：{periods!.Count} 节课{cancelledNote}。仅今天生效，明天自动恢复。", OkBrush);
        }
        catch (Exception ex)
        {
            Log.Error("应用今天的临时时间表失败", ex);
            ShowMessage("应用失败：" + ex.Message, ErrorBrush);
        }
    }

    private void OnClearTodayClick(object sender, RoutedEventArgs e)
    {
        RefreshToday();
        try
        {
            var existing = _timetable.GetOverride(_today);
            if (existing is null
                || (existing.PeriodsOverride is null or { Count: 0 }
                    && existing.CancelledPeriodIndexes is null or { Count: 0 }))
            {
                ShowMessage("今天没有时间段调整可清除。", NormalBrush);
                return;
            }

            existing.PeriodsOverride = null;
            existing.CancelledPeriodIndexes = null;
            if (DayPeriodsMath.ShouldRemoveOverrideAfterClearingPeriods(existing))
                _timetable.RemoveOverride(_today);
            else
                _timetable.SetOverride(existing);
            AppServices.Current.Clock.Refresh();

            LoadRows();
            ShowMessage("已清除今天的时段调整；当天的临时换课/取消会保留。", OkBrush);
        }
        catch (Exception ex)
        {
            Log.Error("清除今天的临时时间表失败", ex);
            ShowMessage("清除失败：" + ex.Message, ErrorBrush);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    // =========================================================================
    // 小工具
    // =========================================================================

    /// <summary>刷新“今天”日期（跨午夜后窗口仍可正确加载/应用/清除）。</summary>
    private void RefreshToday() => _today = DateOnly.FromDateTime(DateTime.Now);

    private void ShowMessage(string text, Brush brush)
    {
        MessageText.Text = text;
        MessageText.Foreground = brush;
    }

    private static string WeekdayText(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "星期一",
        DayOfWeek.Tuesday => "星期二",
        DayOfWeek.Wednesday => "星期三",
        DayOfWeek.Thursday => "星期四",
        DayOfWeek.Friday => "星期五",
        DayOfWeek.Saturday => "星期六",
        _ => "星期日"
    };

    private static Brush MakeBrush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }
}
