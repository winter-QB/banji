using System.Windows;
using System.Windows.Controls;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;
using ClassPilot.Core.Schedule;

namespace ClassPilot.Views;

/// <summary>v1.10.0：一键今日收尾。只读展示，关闭即回到普通课表。</summary>
public partial class EndOfDayWindow : Window
{
    public EndOfDayWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Build();
    }

    private void Build()
    {
        var svc = AppServices.Current;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var tomorrow = today.AddDays(1);
        DateLine.Text = $"今天 {today:yyyy-MM-dd} · 明天 {tomorrow:MM-dd} {(tomorrow.DayOfWeek switch
        {
            DayOfWeek.Monday => "周一", DayOfWeek.Tuesday => "周二", DayOfWeek.Wednesday => "周三",
            DayOfWeek.Thursday => "周四", DayOfWeek.Friday => "周五", DayOfWeek.Saturday => "周六", _ => "周日"
        })}";

        try
        {
            var tt = svc.Timetable.Current;
            var parity = svc.WeekParity.GetParity(tomorrow);
            var ov = svc.Timetable.GetOverride(tomorrow);
            // 明日若已预先设置临时时间表/换课/取消，收尾页必须与 ScheduleService 看到的一致。
            // v1.15.1（L1）：统一用 DayPeriodsResolver.Resolve 取有效时段，并同时跳过
            // CancelledPeriodIndexes（临时时间表取消）与 CancelledPeriods（临时换课面板取消），
            // 不再只按 PeriodsOverride 是否非空判断（否则全部节次取消时会回退周课表显示全部课程）。
            var lines = BuildTomorrowLines(tt, ov, tomorrow.DayOfWeek, parity, svc.Settings.Current.EnableWeekParity);
            foreach (var line in lines)
            {
                TomorrowPanel.Children.Add(new TextBlock
                {
                    Text = line,
                    FontSize = 16, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0xF1, 0xFF)),
                    Margin = new Thickness(0, 4, 0, 4)
                });
            }
            if (lines.Count == 0) TomorrowPanel.Children.Add(new TextBlock
            {
                Text = "明天没有识别到课程（可能未导入课表，或明天是周末）。",
                FontSize = 14, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8F, 0xA8, 0xCC))
            });
        }
        catch (Exception ex)
        {
            Log.Error("收尾模式读取课表失败", ex);
        }

        try
        {
            var lines = svc.Duty.IsConfigured ? svc.Duty.GetPetPanelLines(today) : Array.Empty<string>();
            if (lines.Count == 0)
                DutyPanel.Children.Add(new TextBlock { Text = "今天没有值日安排，或尚未配置值日轮值。", FontSize = 14, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8F, 0xA8, 0xCC)) });
            foreach (var line in lines)
                DutyPanel.Children.Add(new TextBlock { Text = line, FontSize = 16, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0xF1, 0xFF)), Margin = new Thickness(0, 4, 0, 4), TextWrapping = TextWrapping.Wrap });
        }
        catch (Exception ex)
        {
            Log.Error("收尾模式读取值日失败", ex);
        }
    }

    /// <summary>
    /// v1.15.1（L1）“明日预告”课程行（纯函数，便于单测）：
    /// 有效时段统一走 <see cref="DayPeriodsResolver.Resolve"/>（明天 PeriodsOverride 优先、保留原始 Index，
    /// 否则周课表）；跳过 <see cref="DayOverride.CancelledPeriods"/> 与 <see cref="DayOverride.CancelledPeriodIndexes"/>
    /// 中的 Index；换课/空课仍以 <see cref="DayOverride.CourseReplacements"/> 优先（空/null 不回退周课表）。
    /// 返回空列表表示明天没有可预告的课程（全部取消/空课/周末无课）。
    /// </summary>
    public static List<string> BuildTomorrowLines(
        WeekTimetable timetable, DayOverride? dayOverride, DayOfWeek day, WeekParity parity, bool parityEnabled)
    {
        var lines = new List<string>();
        if (timetable is null) return lines;

        var periods = DayPeriodsResolver.Resolve(timetable, dayOverride);
        foreach (var p in periods)
        {
            if (dayOverride is not null
                && (dayOverride.CancelledPeriods.Contains(p.Index)
                    || dayOverride.CancelledPeriodIndexes?.Contains(p.Index) == true)) continue;

            string? course;
            if (dayOverride is not null && dayOverride.CourseReplacements.TryGetValue(p.Index, out var replaced))
                course = replaced; // 替换成空字符串/null = 当天这节课改为空课，不再回退周课表
            else
                // 关闭单双周时只认通用课程（与 ScheduleService 一致）；CourseAt 旧重载会回退到任意单/双周专用条目。
                course = parityEnabled ? timetable.CourseAt(day, p.Index, parity) : timetable.EntryAt(day, p.Index, WeekType.All)?.Course;
            if (string.IsNullOrWhiteSpace(course)) continue;
            lines.Add($"第 {p.Index} 节  {course}    {p.TimeText}");
        }
        return lines;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
