using System.Windows;
using System.Windows.Controls;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;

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
            var basePeriods = ov?.PeriodsOverride is { Count: > 0 } ? ov.PeriodsOverride : tt.Periods;
            var periods = basePeriods.OrderBy(p => p.Index).ToList();
            var parityEnabled = svc.Settings.Current.EnableWeekParity;
            var any = false;
            foreach (var p in periods)
            {
                if (ov is not null && ov.CancelledPeriods.Contains(p.Index)) continue;
                string? course;
                if (ov is not null && ov.CourseReplacements.TryGetValue(p.Index, out var replaced))
                    course = replaced; // 替换成空字符串/null = 当天这节课改为空课，不再回退周课表
                else
                    // 关闭单双周时只认通用课程（与 ScheduleService 一致）；CourseAt 旧重载会回退到任意单/双周专用条目。
                    course = parityEnabled ? tt.CourseAt(tomorrow.DayOfWeek, p.Index, parity) : tt.EntryAt(tomorrow.DayOfWeek, p.Index, WeekType.All)?.Course;
                if (string.IsNullOrWhiteSpace(course)) continue;
                any = true;
                TomorrowPanel.Children.Add(new TextBlock
                {
                    Text = $"第 {p.Index} 节  {course}    {p.TimeText}",
                    FontSize = 16, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0xF1, 0xFF)),
                    Margin = new Thickness(0, 4, 0, 4)
                });
            }
            if (!any) TomorrowPanel.Children.Add(new TextBlock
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

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
