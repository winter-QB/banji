using ClassPilot.Core.Models;
using ClassPilot.Core.Settings;
using ClassPilot.Views;

namespace ClassPilot.Tests;

/// <summary>
/// v1.15.0 UI / 设置 / 菜单修复（U1、U2、U3、U4、U5、U6、U16、U17、U18、U19、U20、U21、S3）的回归测试。
/// 纯逻辑直接断言；XAML/布局类问题通过读取源码文本做静态回归（不弹窗口、不依赖真实注册表）。
/// </summary>
public static class RegressionV115UiB
{
    // =========================================================================
    // U16：设置范围常量与 Normalize 同源
    // =========================================================================

    [ClassPilotTest(Name = "v1.15 U16 设置范围常量与 Normalize 上限一致")]
    public static void 设置范围常量与Normalize一致()
    {
        // lead 决策：以 AppSettings.Normalize 的现有上限为唯一口径（不收窄旧用户/手工 JSON 的合法值）。
        Assert.Equal(1, SettingsRanges.ClassDurationMinutesMin);
        Assert.Equal(600, SettingsRanges.ClassDurationMinutesMax);
        Assert.Equal(1, SettingsRanges.NoticeDurationSecondsMin);
        Assert.Equal(60, SettingsRanges.NoticeDurationSecondsMax);
        Assert.Equal(3, SettingsRanges.EndOverrunSecondsMin);
        Assert.Equal(120, SettingsRanges.EndOverrunSecondsMax);
        Assert.Equal(0, SettingsRanges.IdleMinutesMin);
        Assert.Equal(240, SettingsRanges.IdleMinutesMax);
        Assert.Equal(0, SettingsRanges.ButtonBorderThicknessMin);
        Assert.Equal(8, SettingsRanges.ButtonBorderThicknessMax);
        Assert.Equal(0, SettingsRanges.BubbleBorderThicknessMin);
        Assert.Equal(10, SettingsRanges.BubbleBorderThicknessMax);
        Assert.Equal(40, SettingsRanges.TimerTimeoutFontSizeMin);
        Assert.Equal(300, SettingsRanges.TimerTimeoutFontSizeMax);

        // 上界：超大数据收敛到常量上限。
        var high = new AppSettings
        {
            ClassDurationMinutes = 99999,
            NoticeDurationSeconds = 99999,
            EndOverrunSeconds = 99999,
            PetIdleCollapseMinutes = 99999,
            TimetableIdleFoldMinutes = 99999
        };
        high.Bubble.BorderThickness = 99999;
        high.Notice.TimerTimeoutFontSize = 99999;
        high.Normalize();
        Assert.Equal(SettingsRanges.ClassDurationMinutesMax, high.ClassDurationMinutes);
        Assert.Equal(SettingsRanges.NoticeDurationSecondsMax, high.NoticeDurationSeconds);
        Assert.Equal(SettingsRanges.EndOverrunSecondsMax, high.EndOverrunSeconds);
        Assert.Equal(SettingsRanges.IdleMinutesMax, high.PetIdleCollapseMinutes);
        Assert.Equal(SettingsRanges.IdleMinutesMax, high.TimetableIdleFoldMinutes);
        Assert.Equal(SettingsRanges.BubbleBorderThicknessMax, high.Bubble.BorderThickness);
        Assert.Equal(SettingsRanges.TimerTimeoutFontSizeMax, high.Notice.TimerTimeoutFontSize);

        // 下界：超小数据收敛到常量下限。
        var low = new AppSettings
        {
            ClassDurationMinutes = -99,
            NoticeDurationSeconds = -99,
            EndOverrunSeconds = -99,
            PetIdleCollapseMinutes = -99,
            TimetableIdleFoldMinutes = -99
        };
        low.Bubble.BorderThickness = -99;
        low.Notice.TimerTimeoutFontSize = -99;
        low.Normalize();
        Assert.Equal(SettingsRanges.ClassDurationMinutesMin, low.ClassDurationMinutes);
        Assert.Equal(SettingsRanges.NoticeDurationSecondsMin, low.NoticeDurationSeconds);
        Assert.Equal(SettingsRanges.EndOverrunSecondsMin, low.EndOverrunSeconds);
        Assert.Equal(SettingsRanges.IdleMinutesMin, low.PetIdleCollapseMinutes);
        Assert.Equal(SettingsRanges.IdleMinutesMin, low.TimetableIdleFoldMinutes);
        Assert.Equal(SettingsRanges.BubbleBorderThicknessMin, low.Bubble.BorderThickness);
        Assert.Equal(SettingsRanges.TimerTimeoutFontSizeMin, low.Notice.TimerTimeoutFontSize);

        // 默认值保持不变且都落在统一范围内。
        var d = new AppSettings();
        d.Normalize();
        Assert.Equal(45, d.ClassDurationMinutes);
        Assert.Equal(4, d.NoticeDurationSeconds);
        Assert.Equal(15, d.EndOverrunSeconds);
        Assert.Equal(10, d.PetIdleCollapseMinutes);
        Assert.Equal(10, d.TimetableIdleFoldMinutes);
        Assert.Equal(2.0, d.Bubble.BorderThickness);
        Assert.Equal(1.5, d.Buttons.BorderThickness);
        Assert.Equal(96.0, d.Notice.TimerTimeoutFontSize);
    }

    [ClassPilotTest(Name = "v1.15 U16 设置窗口滑块全部引用 SettingsRanges 常量")]
    public static void 设置窗口范围引用常量()
    {
        var sections = ReadSource("Views", "SettingsWindow.Sections.cs");
        foreach (var name in new[]
                 {
                     "ClassDurationMinutesMin", "ClassDurationMinutesMax",
                     "NoticeDurationSecondsMin", "NoticeDurationSecondsMax",
                     "EndOverrunSecondsMin", "EndOverrunSecondsMax",
                     "IdleMinutesMin", "IdleMinutesMax",
                     "ButtonBorderThicknessMin", "ButtonBorderThicknessMax",
                     "BubbleBorderThicknessMin", "BubbleBorderThicknessMax",
                     "TimerTimeoutFontSizeMin", "TimerTimeoutFontSizeMax"
                 })
        {
            Assert.True(sections.Contains($"SettingsRanges.{name}", StringComparison.Ordinal),
                $"设置窗口应引用 SettingsRanges.{name}");
        }

        // 旧的不一致硬编码范围不应再出现。
        Assert.False(sections.Contains("1, 180, s.ClassDurationMinutes", StringComparison.Ordinal), "标准课时长度仍硬编码 1–180");
        Assert.False(sections.Contains("1, 30, s.NoticeDurationSeconds", StringComparison.Ordinal), "提示停留秒数仍硬编码 1–30");
        Assert.False(sections.Contains("3, 60, s.EndOverrunSeconds", StringComparison.Ordinal), "下课超时秒数仍硬编码 3–60");
        Assert.False(sections.Contains("0, 120, Math.Clamp(s.PetIdleCollapseMinutes", StringComparison.Ordinal), "宠物自动收起仍硬编码 0–120");
        Assert.False(sections.Contains("0, 120, Math.Clamp(s.TimetableIdleFoldMinutes", StringComparison.Ordinal), "课表自动折叠仍硬编码 0–120");
        Assert.False(sections.Contains("40, 200, s.Notice.TimerTimeoutFontSize", StringComparison.Ordinal), "超时全屏字号仍硬编码 40–200");

        // Normalize 侧同样引用常量。
        var settings = ReadSource("Core", "Settings", "AppSettings.cs");
        foreach (var name in new[]
                 {
                     "SettingsRanges.ClassDurationMinutesMin", "SettingsRanges.ClassDurationMinutesMax",
                     "SettingsRanges.NoticeDurationSecondsMin", "SettingsRanges.NoticeDurationSecondsMax",
                     "SettingsRanges.EndOverrunSecondsMin", "SettingsRanges.EndOverrunSecondsMax",
                     "SettingsRanges.IdleMinutesMin", "SettingsRanges.IdleMinutesMax",
                     "SettingsRanges.ButtonBorderThicknessMin", "SettingsRanges.ButtonBorderThicknessMax",
                     "SettingsRanges.BubbleBorderThicknessMin", "SettingsRanges.BubbleBorderThicknessMax",
                     "SettingsRanges.TimerTimeoutFontSizeMin", "SettingsRanges.TimerTimeoutFontSizeMax"
                 })
        {
            Assert.True(settings.Contains(name, StringComparison.Ordinal), $"AppSettings.Normalize 应引用 {name}");
        }
    }

    // =========================================================================
    // U6：仪表盘缓存签名
    // =========================================================================

    [ClassPilotTest(Name = "v1.15 U6 积分榜签名包含显示名与学号")]
    public static void 积分榜签名包含显示名学号()
    {
        static StudentPoints[] Top(string name, string id) => new[]
        {
            new StudentPoints { StudentKey = "k1", StudentName = name, StudentId = id, Points = 3 }
        };

        var baseline = DashboardWindow.BuildPointsSignature("r1", "高一(1)班", Top("张三", "01"));
        var renamed = DashboardWindow.BuildPointsSignature("r1", "高一(1)班", Top("李四", "01"));
        var reId = DashboardWindow.BuildPointsSignature("r1", "高一(1)班", Top("张三", "02"));
        var reRoster = DashboardWindow.BuildPointsSignature("r2", "高一(1)班", Top("张三", "01"));
        var rePoints = DashboardWindow.BuildPointsSignature("r1", "高一(1)班",
            new[] { new StudentPoints { StudentKey = "k1", StudentName = "张三", StudentId = "01", Points = 4 } });

        Assert.True(baseline != renamed, "学生显示名变化后签名应变化");
        Assert.True(baseline != reId, "学生学号变化后签名应变化");
        Assert.True(baseline != reRoster, "花名册变化后签名应变化");
        Assert.True(baseline != rePoints, "积分变化后签名应变化");
    }

    [ClassPilotTest(Name = "v1.15 U6 养成签名包含首次使用日期与成就标题")]
    public static void 养成签名包含日期与成就标题()
    {
        var stats = new PetGrowthStats { FirstUseDate = new DateOnly(2026, 9, 1) };
        var baseline = DashboardWindow.BuildGrowthSignature(stats, new[] { "初次见面" });
        var otherTitle = DashboardWindow.BuildGrowthSignature(stats, new[] { "摸头达人" });
        var moreTitles = DashboardWindow.BuildGrowthSignature(stats, new[] { "初次见面", "摸头达人" });

        stats.FirstUseDate = new DateOnly(2026, 9, 2);
        var otherDate = DashboardWindow.BuildGrowthSignature(stats, new[] { "初次见面" });

        Assert.True(baseline != otherTitle, "成就标题变化后签名应变化");
        Assert.True(baseline != moreTitles, "成就数量/标题列表变化后签名应变化");
        Assert.True(baseline != otherDate, "首次使用日期变化后签名应变化");
    }

    [ClassPilotTest(Name = "v1.15 U6 倒计时签名包含名称、颜色与启用状态")]
    public static void 倒计时签名包含名称颜色启用状态()
    {
        var today = new DateOnly(2026, 12, 26);
        static CountdownEventItem Ev(string name, string color, bool enabled) => new()
        {
            Id = "event-1",
            Name = name,
            Date = new DateOnly(2026, 12, 31),
            Enabled = enabled,
            Color = color
        };

        var baseline = DashboardWindow.BuildCountdownSignature(new[] { Ev("期末考试", "#FF6B6B", true) }, today);
        var renamed = DashboardWindow.BuildCountdownSignature(new[] { Ev("月考", "#FF6B6B", true) }, today);
        var recolored = DashboardWindow.BuildCountdownSignature(new[] { Ev("期末考试", "#317FFF", true) }, today);
        var disabled = DashboardWindow.BuildCountdownSignature(new[] { Ev("期末考试", "#FF6B6B", false) }, today);
        var anotherDay = DashboardWindow.BuildCountdownSignature(new[] { Ev("期末考试", "#FF6B6B", true) }, today.AddDays(1));
        var twoEvents = DashboardWindow.BuildCountdownSignature(new[]
        {
            Ev("期末考试", "#FF6B6B", true),
            new CountdownEventItem { Id = "event-2", Name = "运动会", Date = new DateOnly(2026, 12, 28), Enabled = true, Color = "#22C55E" }
        }, today);

        Assert.True(baseline != renamed, "事件名称变化后签名应变化");
        Assert.True(baseline != recolored, "事件颜色变化后签名应变化");
        Assert.True(baseline != disabled, "事件启用状态变化后签名应变化（停用后应刷新）");
        Assert.True(baseline != anotherDay, "跨天后剩余天数变化签名应变化");
        Assert.True(baseline != twoEvents, "事件列表变化后签名应变化");
    }

    // =========================================================================
    // XAML / 源码静态回归（U1–U5、U17–U21、S3）
    // =========================================================================

    [ClassPilotTest(Name = "v1.15 U1 菜单与颜色弹层无淡入/位移动画")]
    public static void U1_菜单与弹层无动画()
    {
        var menu = ReadSource("Views", "MenuFlyout.xaml.cs");
        Assert.False(menu.Contains("DoubleAnimation", StringComparison.Ordinal), "菜单不应再有 DoubleAnimation");
        Assert.False(menu.Contains("ColorAnimation", StringComparison.Ordinal), "菜单开关不应再有 ColorAnimation");
        Assert.False(menu.Contains("CubicEase", StringComparison.Ordinal), "菜单不应再有缓动动画");
        Assert.False(menu.Contains("animate:", StringComparison.Ordinal), "SetSwitch 不应再有 animate 参数");
        Assert.True(menu.Contains("Opacity = 1;", StringComparison.Ordinal), "菜单构造时应直接为不透明终态");
        Assert.True(menu.Contains("ShowImmediately", StringComparison.Ordinal), "菜单应直接落到终态");
        // 只允许 BeginAnimation(…, null) 用来清空动画。
        Assert.False(menu.Contains("BeginAnimation(OpacityProperty, new", StringComparison.Ordinal));

        var settings = ReadSource("Views", "SettingsWindow.xaml.cs");
        Assert.False(settings.Contains("PopupAnimation.Fade", StringComparison.Ordinal), "颜色弹层不应再做 Fade 动画");
        Assert.True(settings.Contains("PopupAnimation = PopupAnimation.None", StringComparison.Ordinal), "颜色弹层应为即显即隐");
    }

    [ClassPilotTest(Name = "v1.15 U2 幽灵按钮独立模板且不继承蓝底触发器")]
    public static void U2_幽灵按钮独立模板()
    {
        var theme = ReadSource("Resources", "Theme.xaml");
        var ghost = Slice(theme, "x:Key=\"Button.FormGhost\"", "</Style>");
        Assert.False(ghost.Contains("Brush.Brand", StringComparison.Ordinal), "FormGhost 不应引用品牌蓝底");
        Assert.False(ghost.Contains("Brush.BrandHover", StringComparison.Ordinal), "FormGhost 悬浮不应变蓝");
        Assert.False(ghost.Contains("Brush.BrandPressed", StringComparison.Ordinal), "FormGhost 按下不应变蓝");
        Assert.True(ghost.Contains("Brush.TextPrimary", StringComparison.Ordinal), "FormGhost 应为深色文字");
        Assert.True(ghost.Contains("ControlTemplate TargetType=\"Button\"", StringComparison.Ordinal), "FormGhost 应有独立模板");
        Assert.True(ghost.Contains("#E9EEF6", StringComparison.Ordinal), "FormGhost 悬浮应为略深浅灰");
        Assert.True(ghost.Contains("#DCE3EE", StringComparison.Ordinal), "FormGhost 按下应为更深浅灰");

        // 主按钮保持蓝底白字。
        var primary = Slice(theme, "x:Key=\"Button.Form\"", "</Style>");
        Assert.True(primary.Contains("Value=\"White\"", StringComparison.Ordinal), "Button.Form 文字应为白色");
        Assert.True(primary.Contains("StaticResource Brush.Brand}", StringComparison.Ordinal), "Button.Form 应为品牌蓝底");
        Assert.True(primary.Contains("Brush.BrandHover", StringComparison.Ordinal), "Button.Form 悬浮应为品牌色");
        Assert.True(primary.Contains("Brush.BrandPressed", StringComparison.Ordinal), "Button.Form 按下应为品牌深色");
    }

    [ClassPilotTest(Name = "v1.15 集成审计补充 设置危险按钮独立模板（浅红底红字，不继承蓝底触发器）")]
    public static void U2b_设置危险按钮独立模板()
    {
        var settings = ReadSource("Views", "SettingsWindow.xaml");
        var danger = Slice(settings, "x:Key=\"SettingDangerButton\"", "</Style>");
        Assert.False(danger.Contains("BasedOn=", StringComparison.Ordinal), "SettingDangerButton 不应再继承 Button.Form");
        Assert.False(danger.Contains("Brush.Brand", StringComparison.Ordinal), "危险按钮不应引用品牌蓝底/蓝字");
        Assert.True(danger.Contains("ControlTemplate TargetType=\"Button\"", StringComparison.Ordinal), "危险按钮应有独立模板");
        Assert.True(danger.Contains("Brush.Accent", StringComparison.Ordinal), "危险按钮应为红色文字");
        Assert.True(danger.Contains("#FFF1F1", StringComparison.Ordinal), "危险按钮常态应为浅红底");
        Assert.True(danger.Contains("#FFE0E0", StringComparison.Ordinal), "危险按钮悬浮应为略深浅红");
        Assert.True(danger.Contains("#FFCCCC", StringComparison.Ordinal), "危险按钮按下应为更深浅红");

        // “恢复默认/清零养成数据”等危险按钮仍使用该样式语义。
        var sections = ReadSource("Views", "SettingsWindow.Sections.cs");
        Assert.True(sections.Contains("StyleRes(\"SettingDangerButton\")", StringComparison.Ordinal), "设置分区应继续使用危险按钮样式");
    }

    [ClassPilotTest(Name = "v1.15 U3 两处提示条改为白底深字")]
    public static void U3_提示条对比度()
    {
        foreach (var file in new[] { "DayPeriodsWindow.xaml", "PeriodSettingsWindow.xaml" })
        {
            var xaml = ReadSource("Views", file);
            Assert.False(xaml.Contains("#EAF2FF", StringComparison.Ordinal), $"{file} 不应再用浅蓝底提示条");
            Assert.True(xaml.Contains("Background=\"#FFFFFF\" BorderBrush=\"#D6E4FF\"", StringComparison.Ordinal),
                $"{file} 提示条应为白底 + 浅蓝描边");
            Assert.True(xaml.Contains("Foreground=\"#1F2329\" TextWrapping=\"Wrap\"", StringComparison.Ordinal),
                $"{file} 提示条文字应为深色");
        }
    }

    [ClassPilotTest(Name = "v1.15 U4 更新/捐赠窗口按钮使用自定义模板样式")]
    public static void U4_更新捐赠按钮模板()
    {
        var update = ReadSource("Views", "UpdateWindow.xaml");
        Assert.True(update.Contains("<ControlTemplate TargetType=\"Button\">", StringComparison.Ordinal), "更新窗口应有按钮自定义模板");
        var updateButtons = Slice(update, "HorizontalAlignment=\"Right\" Margin=\"0,14,0,0\"", "</StackPanel>");
        Assert.False(updateButtons.Contains("Background=", StringComparison.Ordinal), "更新窗口按钮不应只覆盖 Background");
        Assert.True(updateButtons.Contains("Update.Primary", StringComparison.Ordinal), "立即更新应为自定义主按钮样式");
        Assert.True(updateButtons.Contains("Update.Ghost", StringComparison.Ordinal), "明天提醒我应为自定义幽灵按钮样式");
        Assert.True(updateButtons.Contains("Update.Danger", StringComparison.Ordinal), "跳过此版本应为自定义危险按钮样式");
        Assert.True(update.Contains("FontWeight\" Value=\"Bold\"", StringComparison.Ordinal), "更新窗口主按钮应加粗");

        var donate = ReadSource("Views", "DonateWindow.xaml");
        // 捐赠窗口主/次按钮复用 Theme.xaml 的 Button.Form / Button.FormGhost（两者均带完整 ControlTemplate）。
        Assert.True(donate.Contains("BasedOn=\"{StaticResource Button.Form}\"", StringComparison.Ordinal), "捐赠窗口主按钮应基于 Button.Form 自定义模板");
        Assert.True(donate.Contains("BasedOn=\"{StaticResource Button.FormGhost}\"", StringComparison.Ordinal), "捐赠窗口次按钮应基于 Button.FormGhost 自定义模板");
        var donateButtons = Slice(donate, "<StackPanel Orientation=\"Horizontal\" Margin=\"0,16,0,0\">", "</StackPanel>");
        Assert.False(donateButtons.Contains("Background=", StringComparison.Ordinal), "捐赠窗口按钮不应只覆盖 Background");
        Assert.True(donateButtons.Contains("Donate.Ghost", StringComparison.Ordinal), "打开捐赠文件夹应为自定义幽灵按钮样式");
        Assert.True(donateButtons.Contains("Donate.Primary", StringComparison.Ordinal), "关闭应为自定义主按钮样式");
        Assert.True(donate.Contains("FontWeight\" Value=\"Bold\"", StringComparison.Ordinal), "捐赠窗口主按钮应加粗");
    }

    [ClassPilotTest(Name = "v1.15 U5 菜单 Growth.Changed/设置变更回调均经 RunOnUi")]
    public static void U5_回调切UI线程()
    {
        var menu = ReadSource("Views", "MenuFlyout.xaml.cs");
        Assert.True(menu.Contains("private void OnGrowthChanged(object? sender, EventArgs e) => AppServices.RunOnUi", StringComparison.Ordinal),
            "Growth.Changed 回调应走 AppServices.RunOnUi");
        Assert.True(menu.Contains("private void OnSettingsChanged(object? sender, EventArgs e) => AppServices.RunOnUi", StringComparison.Ordinal),
            "设置变更回调应走 AppServices.RunOnUi");
        Assert.True(menu.Contains("Settings.Changed += OnSettingsChanged", StringComparison.Ordinal), "菜单应订阅设置变更以刷新显示");
        Assert.True(menu.Contains("Settings.Changed -= OnSettingsChanged", StringComparison.Ordinal), "菜单关闭时应退订设置变更");
    }

    [ClassPilotTest(Name = "v1.15 U17 向导值日步骤说明可跳过且首次打开值日窗口仍必填")]
    public static void U17_向导值日说明()
    {
        var sections = ReadSource("Views", "SettingsWindow.Sections.cs");
        var duty = Slice(sections, "private FrameworkElement BuildDutySection()", "private void UpdateDutyConfig");
        Assert.True(duty.Contains("if (_wizardMode)", StringComparison.Ordinal), "值日分区应按向导模式加说明");
        Assert.True(duty.Contains("这一步可以跳过", StringComparison.Ordinal), "向导应明确说明此处可先跳过");
        Assert.True(duty.Contains("第一次打开“值日与轮值”窗口时，仍会要求先完成值日配置向导", StringComparison.Ordinal),
            "应说明首次打开值日窗口仍要求完成配置向导");
        Assert.True(duty.Contains("“开学第一周”为必填项，不能跳过", StringComparison.Ordinal), "应保留开学第一周必填的提示");
    }

    [ClassPilotTest(Name = "v1.15 U18 开关/分段按钮/菜单滑块可聚焦且有焦点圈")]
    public static void U18_键盘可聚焦()
    {
        var settings = ReadSource("Views", "SettingsWindow.xaml");
        Assert.True(settings.Contains("x:Key=\"FocusRing\"", StringComparison.Ordinal), "设置窗口应定义焦点圈样式");
        var toggle = Slice(settings, "x:Key=\"ToggleSwitch\"", "</Style>");
        Assert.False(toggle.Contains("Property=\"Focusable\" Value=\"False\"", StringComparison.Ordinal), "ToggleSwitch 不应再禁用聚焦");
        Assert.True(toggle.Contains("FocusVisualStyle", StringComparison.Ordinal), "ToggleSwitch 应有焦点视觉");
        var segmented = Slice(settings, "x:Key=\"SegmentedButton\"", "</Style>");
        Assert.False(segmented.Contains("Property=\"Focusable\" Value=\"False\"", StringComparison.Ordinal), "SegmentedButton 不应再禁用聚焦");
        Assert.True(segmented.Contains("FocusVisualStyle", StringComparison.Ordinal), "SegmentedButton 应有焦点视觉");

        var nav = Slice(settings, "x:Key=\"NavItem\"", "</Style>");
        Assert.False(nav.Contains("Property=\"Focusable\" Value=\"False\"", StringComparison.Ordinal), "NavItem 不应改回不可聚焦");

        var menu = ReadSource("Views", "MenuFlyout.xaml");
        Assert.True(menu.Contains("x:Key=\"FocusRing\"", StringComparison.Ordinal), "菜单应定义焦点圈样式");
        var slider = Slice(menu, "x:Key=\"Menu.Slider\"", "</Style>");
        Assert.False(slider.Contains("Property=\"Focusable\" Value=\"False\"", StringComparison.Ordinal), "菜单滑块不应再禁用聚焦");
        Assert.True(slider.Contains("FocusVisualStyle", StringComparison.Ordinal), "菜单滑块应有焦点视觉");
    }

    [ClassPilotTest(Name = "v1.15 U19 菜单与向导文案统一")]
    public static void U19_文案统一()
    {
        var menuXaml = ReadSource("Views", "MenuFlyout.xaml");
        Assert.True(menuXaml.Contains("按钮常态透明度", StringComparison.Ordinal), "菜单应显示“按钮常态透明度”");
        Assert.False(menuXaml.Contains("按钮透明度", StringComparison.Ordinal), "菜单不应再显示“按钮透明度”");
        Assert.True(menuXaml.Contains("退出 ClassPilot", StringComparison.Ordinal), "菜单应显示“退出 ClassPilot”");
        Assert.False(menuXaml.Contains("杀死整个程序", StringComparison.Ordinal), "菜单不应再出现“杀死整个程序”");

        var menuCs = ReadSource("Views", "MenuFlyout.xaml.cs");
        Assert.False(menuCs.Contains("杀死整个程序", StringComparison.Ordinal), "菜单代码注释/日志不应再出现“杀死整个程序”");
        Assert.False(menuCs.Contains("按钮透明度", StringComparison.Ordinal), "菜单代码注释/日志不应再出现“按钮透明度”");

        var settings = ReadSource("Views", "SettingsWindow.xaml.cs");
        var names = Slice(settings, "WizardSectionNames =", "};");
        foreach (var old in new[] { "课堂与时间", "气泡样式", "端侧 AI / 模型", "考试与重要日期倒计时" })
            Assert.False(names.Contains(old, StringComparison.Ordinal), $"向导分区名仍含旧名称：{old}");
        foreach (var expected in new[]
                 {
                     "\"通用\"", "\"课堂\"", "\"抽签\"", "\"值日与轮值\"", "\"按钮样式\"", "\"气泡\"", "\"宠物\"",
                     "\"提醒与隐藏\"", "\"端侧 AI\"", "\"考试倒计时\"", "\"计时与音效\"", "\"提示预览\"", "\"备份与恢复\""
                 })
            Assert.True(names.Contains(expected, StringComparison.Ordinal), $"向导分区名应与左侧导航一致，缺少 {expected}");

        var nav = Slice(ReadSource("Views", "SettingsWindow.xaml"), "x:Name=\"NavList\"", "</ListBox>");
        foreach (var name in new[]
                 {
                     "通用", "课堂", "抽签", "值日与轮值", "按钮样式", "气泡", "宠物",
                     "提醒与隐藏", "端侧 AI", "考试倒计时", "计时与音效", "提示预览", "备份与恢复"
                 })
            Assert.True(nav.Contains($"Content=\"{name}\"", StringComparison.Ordinal), $"左侧导航缺少分区：{name}");
    }

    [ClassPilotTest(Name = "v1.15 U20 设置页重建后恢复滚动位置")]
    public static void U20_重建恢复滚动位置()
    {
        var settings = ReadSource("Views", "SettingsWindow.xaml.cs");
        var rebuild = Slice(settings, "private void RebuildSection(string key)", "// v1.11.0：首次配置向导");
        Assert.True(rebuild.Contains("ContentScroll.VerticalOffset", StringComparison.Ordinal), "重建前应记录滚动位置");
        Assert.True(rebuild.Contains("ShowSection(key, resetScroll: false)", StringComparison.Ordinal), "重建时不应先滚回顶部");
        Assert.True(rebuild.Contains("ContentScroll.ScrollToVerticalOffset(offset)", StringComparison.Ordinal), "重建后应恢复滚动位置");
        Assert.True(rebuild.Contains("DispatcherPriority.Loaded", StringComparison.Ordinal), "应在布局完成后再恢复滚动位置");
        Assert.True(settings.Contains("private void ShowSection(string key, bool resetScroll = true)", StringComparison.Ordinal));
    }

    [ClassPilotTest(Name = "v1.15 U21 菜单自启复用 AutoStartRegistration 且保留旧 Banji 迁移")]
    public static void U21_自启逻辑统一()
    {
        var menu = ReadSource("Views", "MenuFlyout.xaml.cs");
        Assert.False(menu.Contains("ApplyAutoStart", StringComparison.Ordinal), "菜单不应再保留第二套自启实现");
        Assert.False(menu.Contains("RunKeyPath", StringComparison.Ordinal), "菜单不应再自己拼 Run 注册表路径");
        Assert.False(menu.Contains("Registry.CurrentUser", StringComparison.Ordinal), "菜单不应再直接写注册表");
        Assert.True(menu.Contains("AutoStartRegistration.TryApply", StringComparison.Ordinal), "菜单切换自启应走 AutoStartRegistration.TryApply");
        Assert.True(menu.Contains("AutoStartRegistration.IsEnabled", StringComparison.Ordinal), "菜单开关显示应以注册表实际状态为准");
        var autoStartClick = Slice(menu, "private void OnAutoStartClick", "private void ToggleSwitch");
        Assert.True(autoStartClick.Contains("MessageBox.Show", StringComparison.Ordinal), "注册表写入失败应给出中文提示");
        Assert.True(autoStartClick.Contains("Settings.Update(s => s.AutoStartWithWindows = next)", StringComparison.Ordinal),
            "应仅在注册表写入成功后才更新设置");
        Assert.True(autoStartClick.IndexOf("TryApply", StringComparison.Ordinal) <
                    autoStartClick.IndexOf("Settings.Update", StringComparison.Ordinal), "必须先写注册表再更新设置");

        var autoStart = ReadSource("Views", "SettingsWindow.AutoStart.cs");
        Assert.True(autoStart.Contains("LegacyValueName = \"Banji\"", StringComparison.Ordinal), "应保留旧 Banji 启动项迁移");
        Assert.True(autoStart.Contains("Banji.exe", StringComparison.Ordinal), "应保留旧 Banji.exe 路径判断");
        Assert.True(autoStart.Contains("public static bool TryApply(bool enable, out string? error)", StringComparison.Ordinal),
            "TryApply 应能被菜单复用");
    }

    [ClassPilotTest(Name = "v1.15 S3 备份恢复说明准确且提示敏感信息")]
    public static void S3_备份恢复文案()
    {
        var sections = ReadSource("Views", "SettingsWindow.Sections.cs");
        Assert.False(sections.Contains("恢复会覆盖当前全部本地数据", StringComparison.Ordinal),
            "不应再宣称恢复会覆盖全部本地数据");
        Assert.True(sections.Contains("白名单数据文件", StringComparison.Ordinal), "应说明只覆盖白名单数据文件");
        Assert.True(sections.Contains("其余文件保留", StringComparison.Ordinal), "应说明其余文件保留");
        Assert.True(sections.Contains("永久授权密钥", StringComparison.Ordinal), "恢复确认应提示永久授权密钥");
        Assert.True(sections.Contains("AI API Key", StringComparison.Ordinal), "恢复确认应提示 AI API Key");
        Assert.True(sections.Contains("请确认来源可信并妥善保管备份文件", StringComparison.Ordinal), "应提示确认来源可信并妥善保管");
    }

    // =========================================================================
    // 辅助
    // =========================================================================

    private static string ReadSource(params string[] relativeParts)
    {
        var root = TestFileBuilder.TryFindRepoRoot()
                   ?? throw new Exception("找不到仓库根目录（ClassPilot.sln）");
        var path = Path.Combine(new[] { root, "src", "ClassPilot" }.Concat(relativeParts).ToArray());
        if (!File.Exists(path)) throw new Exception("找不到源文件：" + path);
        return File.ReadAllText(path);
    }

    private static string Slice(string text, string startMarker, string endMarker)
    {
        var start = text.IndexOf(startMarker, StringComparison.Ordinal);
        if (start < 0) throw new Exception("找不到起始标记：" + startMarker);
        var end = text.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        if (end < 0) throw new Exception("找不到结束标记：" + endMarker);
        return text.Substring(start, end - start);
    }
}
