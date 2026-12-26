using System.Reflection;
using System.Windows.Media;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;

namespace ClassPilot.Tests;

/// <summary>
/// v1.15 宠物/课表白卡/气泡修复（U7~U13、D7）的回归测试。
/// 只测纯换算/纯判断逻辑与反射可取的纯函数，不弹窗口、不依赖多显示器硬件。
/// </summary>
public static class RegressionV115UiA
{
    private const double Tol = 1e-6;

    private static Type TimetablePanelType()
    {
        var type = typeof(NativeMethods).Assembly.GetType("ClassPilot.Views.TimetablePanelWindow");
        Assert.NotNull(type, "找不到 ClassPilot.Views.TimetablePanelWindow");
        return type!;
    }

    [ClassPilotTest]
    public static void U13_物理与DIP互转_非法缩放按1处理()
    {
        Assert.InRange(Math.Abs(NativeMethods.PhysicalToDip(1920, 1.5) - 1280), 0, Tol, "1920 物理 @150% 应为 1280 DIP");
        Assert.InRange(Math.Abs(NativeMethods.DipToPhysical(1280, 1.5) - 1920), 0, Tol);
        Assert.InRange(Math.Abs(NativeMethods.PhysicalToDip(300, 0) - 300), 0, Tol, "缩放为 0 时按 1.0，避免除零");
        Assert.InRange(Math.Abs(NativeMethods.DipToPhysical(300, -1.5) - 300), 0, Tol, "负缩放按 1.0");
        Assert.InRange(Math.Abs(NativeMethods.PhysicalToDip(150, 1.25) - 120), 0, Tol);
        Assert.InRange(Math.Abs(NativeMethods.DipToPhysical(120, 1.25) - 150), 0, Tol);
    }

    [ClassPilotTest]
    public static void U13_跨不同缩放屏拖动_物理位移连续不跳变()
    {
        // 100% 主屏：窗口物理左上角 (1800,500)，光标从 (1900,600) 右移 10 物理像素 → 窗口右移 10 物理像素
        var (left1, top1) = NativeMethods.ComputeDragDip(1800, 500, 1900, 600, 1910, 600, 1.0, 1.0);
        Assert.InRange(Math.Abs(left1 - 1810), 0, Tol);
        Assert.InRange(Math.Abs(top1 - 500), 0, Tol);

        // 跨到 150% 屏：窗口实际物理位置 (1810,500)，光标再右移 20 物理像素 → 目标物理 1830 → DIP 1830 ÷ 1.5 = 1220
        var (left2, top2) = NativeMethods.ComputeDragDip(1810, 500, 1910, 600, 1930, 600, 1.5, 1.5);
        Assert.InRange(Math.Abs(left2 - 1220), 0, Tol, "目标物理 1830 ÷ 1.5 应为 1220 DIP");
        Assert.InRange(Math.Abs(top2 - 500.0 / 1.5), 0, Tol, "纵向也按当前屏缩放换算");

        // 物理位移严格等于光标位移（20px），不因 DPI 切换跳变
        Assert.InRange(Math.Abs(left2 * 1.5 - left1 * 1.0 - 20), 0, Tol, "跨屏这一步的物理位移应等于光标位移 20px");

        // 再右移 15px：以窗口当前真实物理位置 1830 为基准 → 1845
        var (left3, _) = NativeMethods.ComputeDragDip(1830, 500, 1930, 600, 1945, 600, 1.5, 1.5);
        Assert.InRange(Math.Abs(left3 * 1.5 - 1845), 0, Tol, "每步以窗口真实物理位置为基准，不累计舍入误差");
    }

    [ClassPilotTest]
    public static void U13_宠物窗右下默认位置与旧公式一致()
    {
        // 1920×1040 DIP 的 100% 主屏工作区：1 倍宠物窗 _petRightInWindow=136、_petBottomInWindow=158
        var (left, top) = NativeMethods.ComputeWindowDipFromMargins(136, 158, 0, 0, 0, 0, 1920, 1040, 1.0, 1.0);
        Assert.InRange(Math.Abs(left - (1920 - 136)), 0, Tol, "默认边距 0,0 应贴工作区右下，与旧公式一致");
        Assert.InRange(Math.Abs(top - (1040 - 158)), 0, Tol);

        // 带边距 24,24
        var (left2, top2) = NativeMethods.ComputeWindowDipFromMargins(136, 158, 24, 24, 0, 0, 1920, 1040, 1.0, 1.0);
        Assert.InRange(Math.Abs(left2 - (1920 - 24 - 136)), 0, Tol);
        Assert.InRange(Math.Abs(top2 - (1040 - 24 - 158)), 0, Tol);
    }

    [ClassPilotTest]
    public static void U13_宠物窗边距在150缩放副屏往返还原()
    {
        // 主屏右侧副屏：物理 (1920,0)-(3840,2160)，150% → DIP (1280,0)-(2560,1440)
        var area = NativeMethods.CreateMonitorWorkArea((IntPtr)1, false, 1920, 0, 3840, 2160, 1.5, 1.5);
        Assert.InRange(Math.Abs(area.DipLeft - 1280), 0, Tol);
        Assert.InRange(Math.Abs(area.DipRight - 2560), 0, Tol);
        Assert.InRange(Math.Abs(area.DipBottom - 1440), 0, Tol);

        // 用户把宠物窗放在副屏右下：右边距 30、下边距 40（DIP）
        var (left, top) = NativeMethods.ComputeWindowDipFromMargins(136, 158, 30, 40,
            area.PhysLeft, area.PhysTop, area.PhysRight, area.PhysBottom, area.ScaleX, area.ScaleY);
        Assert.InRange(Math.Abs(left - (2560 - 30 - 136)), 0, Tol);
        Assert.InRange(Math.Abs(top - (1440 - 40 - 158)), 0, Tol);

        // 保存边距（DIP）：应还原为 30/40，重启后按同一组边距还原同一相对位置
        var (rightMargin, bottomMargin) = NativeMethods.ComputeRightBottomMargins(left, top, 136, 158,
            area.PhysLeft, area.PhysTop, area.PhysRight, area.PhysBottom, area.ScaleX, area.ScaleY);
        Assert.InRange(Math.Abs(rightMargin - 30), 0, Tol);
        Assert.InRange(Math.Abs(bottomMargin - 40), 0, Tol);
    }

    [ClassPilotTest]
    public static void U13_负坐标副屏与窗口夹取()
    {
        // 主屏左侧副屏：物理 (-1920,0)-(0,1080)，100% → DIP 相同
        var leftMon = NativeMethods.CreateMonitorWorkArea((IntPtr)2, false, -1920, 0, 0, 1080, 1.0, 1.0);
        Assert.InRange(Math.Abs(leftMon.DipLeft - (-1920)), 0, Tol);
        var (left, top) = NativeMethods.ComputeWindowDipFromMargins(200, 150, 10, 10, -1920, 0, 0, 1080, 1.0, 1.0);
        Assert.InRange(Math.Abs(left - (-210)), 0, Tol);
        Assert.InRange(Math.Abs(top - 920), 0, Tol);

        // 左/上越界 → 夹到工作区左上
        var (cl, ct) = NativeMethods.ClampWindowDipPosition(leftMon.DipLeft - 80, leftMon.DipTop - 30, 200, 150, leftMon);
        Assert.InRange(Math.Abs(cl - (-1920)), 0, Tol);
        Assert.InRange(Math.Abs(ct - 0), 0, Tol);

        // 右/下越界 → 贴工作区右/下边
        var (cr, cb) = NativeMethods.ClampWindowDipPosition(100, 1000, 200, 150, leftMon);
        Assert.InRange(Math.Abs(cr - (0 - 200)), 0, Tol);
        Assert.InRange(Math.Abs(cb - (1080 - 150)), 0, Tol);

        // 窗口比工作区还大 → 贴右/下边（沿用旧 ApplyLayout 的语义）
        var (bigL, bigT) = NativeMethods.ClampWindowDipPosition(-5000, 5000, 3000, 2000, leftMon);
        Assert.InRange(Math.Abs(bigL - (0 - 3000)), 0, Tol);
        Assert.InRange(Math.Abs(bigT - (1080 - 2000)), 0, Tol);
    }

    [ClassPilotTest]
    public static void U13_面板物理夹取按目标屏缩放计算窗口物理尺寸()
    {
        // 150% 副屏：物理 (1920,0)-(3840,2160)
        var area = NativeMethods.CreateMonitorWorkArea((IntPtr)3, false, 1920, 0, 3840, 2160, 1.5, 1.5);

        // 400×300 DIP 的课表卡片在目标屏上物理尺寸为 600×450
        var (l1, t1) = NativeMethods.ClampWindowPhysicalPosition(100, -50, 400 * 1.5, 300 * 1.5, area);
        Assert.InRange(Math.Abs(l1 - 1920), 0, Tol);
        Assert.InRange(Math.Abs(t1 - 0), 0, Tol);

        var (l2, t2) = NativeMethods.ClampWindowPhysicalPosition(3800, 2150, 600, 450, area);
        Assert.InRange(Math.Abs(l2 - (3840 - 600)), 0, Tol);
        Assert.InRange(Math.Abs(t2 - (2160 - 450)), 0, Tol);

        // 面板保存用“规范 DIP”：150 物理 @主屏 150% → 100 规范 DIP；保留两位小数
        var toCanonical = TimetablePanelType().GetMethod("ToCanonicalDip", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(toCanonical, "找不到 TimetablePanelWindow.ToCanonicalDip");
        Assert.Equal(100.0, (double)toCanonical!.Invoke(null, new object[] { 150.0, 1.5 })!);
        Assert.Equal(66.67, (double)toCanonical.Invoke(null, new object[] { 100.0, 1.5 })!);
    }

    [ClassPilotTest]
    public static void U13_原生显示器读取失败时安全回退()
    {
        // 零句柄必须返回 false 而不是抛异常，窗口层据此回退主屏 SystemParameters.WorkArea 逻辑
        Assert.False(NativeMethods.TryGetMonitorWorkArea(IntPtr.Zero, out _), "零句柄应返回 false");
        Assert.False(NativeMethods.TryGetMonitorWorkAreaAtWindow(IntPtr.Zero, out _), "零窗口句柄应返回 false");
        Assert.False(NativeMethods.TryGetWindowRect(IntPtr.Zero, out _), "零窗口句柄不应取到矩形");

        var zeroScale = NativeMethods.CreateMonitorWorkArea(IntPtr.Zero, false, 0, 0, 100, 100, 0, 0);
        Assert.InRange(Math.Abs(zeroScale.ScaleX - 1.0), 0, Tol, "缩放为 0 时必须按 1.0，避免除零");
        Assert.InRange(Math.Abs(zeroScale.ScaleY - 1.0), 0, Tol);

        // 当前机器至少有一块显示器：原生 API 可用时主屏/坐标点/DPI 读取应自洽
        if (NativeMethods.TryGetPrimaryMonitorWorkArea(out var primary))
        {
            Assert.True(primary.IsValid, "主屏工作区应有效");
            Assert.True(primary.ScaleX > 0 && primary.ScaleY > 0, "主屏缩放应大于 0");
            Assert.True(primary.DipWidth > 100 && primary.DipHeight > 100, "主屏 DIP 工作区尺寸应合理");
            Assert.True(NativeMethods.TryGetMonitorWorkAreaAtPoint((int)primary.PhysLeft + 1, (int)primary.PhysTop + 1, out var atPoint), "主屏坐标点应能取到显示器");
            Assert.InRange(Math.Abs(atPoint.DipWidth - primary.DipWidth), 0, 0.01, "主屏左上角取到的显示器应与主屏一致");
            Assert.True(NativeMethods.TryGetDpiScaleAtPoint((int)primary.PhysLeft + 1, (int)primary.PhysTop + 1, out var sx, out var sy), "应能取到坐标点 DPI 缩放");
            Assert.InRange(Math.Abs(sx - primary.ScaleX), 0, 0.001);
            Assert.InRange(Math.Abs(sy - primary.ScaleY), 0, 0.001);
        }
    }

    [ClassPilotTest]
    public static void U12_倒计时强调色取设置颜色并回退默认()
    {
        var type = TimetablePanelType();
        var method = type.GetMethod("CountdownBrush", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method, "找不到 TimetablePanelWindow.CountdownBrush");

        var fromSetting = (SolidColorBrush)method!.Invoke(null, new object?[] { "#12AB34" })!;
        Assert.Equal(Color.FromRgb(0x12, 0xAB, 0x34), fromSetting.Color, "彩蛋/正常信息行应使用设置里的倒计时颜色");

        var fallback = (SolidColorBrush)method.Invoke(null, new object?[] { null })!;
        Assert.Equal(Color.FromRgb(0xFF, 0x6B, 0x6B), fallback.Color, "未填颜色时才回退默认 #FF6B6B");

        var invalid = (SolidColorBrush)method.Invoke(null, new object?[] { "not-a-color" })!;
        Assert.Equal(Color.FromRgb(0xFF, 0x6B, 0x6B), invalid.Color, "非法颜色应回退默认 #FF6B6B");

        // 彩蛋行与正常行共用的天数行构建方法存在（两条路径都走它）
        Assert.NotNull(type.GetMethod("BuildCountdownDaysLine", BindingFlags.NonPublic | BindingFlags.Instance), "找不到 BuildCountdownDaysLine");
        Assert.NotNull(type.GetMethod("BuildCountdownLine", BindingFlags.NonPublic | BindingFlags.Instance), "找不到 BuildCountdownLine");
    }

    [ClassPilotTest]
    public static void D7_面板夹取后仅在已保存或实际位移且差值大于半点时写回()
    {
        var type = TimetablePanelType();
        var method = type.GetMethod("ShouldPersistCardPosition", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method, "找不到 TimetablePanelWindow.ShouldPersistCardPosition");

        bool Call(bool hasSaved, bool moved, double left, double top, double? savedLeft, double? savedTop)
            => (bool)method!.Invoke(null, new object?[] { hasSaved, moved, left, top, savedLeft, savedTop })!;

        Assert.False(Call(false, false, 100, 200, null, null), "未保存过且未发生夹取位移时不应写回");
        Assert.True(Call(false, true, 100, 200, null, null), "未保存过但发生实际夹取位移时应写回夹取后的 DIP");
        Assert.False(Call(true, false, 100.4, 200.2, 100, 200), "与已保存值差值均 ≤ 0.5 时不应写回");
        Assert.True(Call(true, false, 100.6, 200.2, 100, 200), "横向差值 > 0.5 时应写回");
        Assert.True(Call(true, false, 100.2, 199.4, 100, 200), "纵向差值 > 0.5 时应写回");
        Assert.False(Call(true, true, 100.3, 200.2, 100, 200), "虽有夹取位移但夹取后与已保存一致（差值≤0.5）时不再重复写");
        Assert.True(Call(true, true, 100.3, 200.2, 100, null), "只保存过一半时也应补齐写回");
        Assert.False(Call(true, false, 100.5, 200.5, 100, 200), "差值正好 0.5 时按“>0.5 才写”不写回");
    }

    [ClassPilotTest]
    public static void L2_折叠卡临时时间表标记_全部取消也识别为有效()
    {
        var type = TimetablePanelType();
        var method = type.GetMethod("HasEffectiveTempPeriods", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method, "找不到 TimetablePanelWindow.HasEffectiveTempPeriods");

        bool Call(DayOverride? dayOverride) => (bool)method!.Invoke(null, new object?[] { dayOverride })!;
        ClassPeriod Period(int index, int startHour, int endHour) => new()
        {
            Index = index,
            Name = $"第{index}节",
            Start = new TimeSpan(startHour, 0, 0),
            End = new TimeSpan(endHour, 0, 0)
        };

        Assert.False(Call(null), "没有当天覆盖 → 不显示临时时间表标记");
        Assert.False(Call(new DayOverride()), "空覆盖（无时段、无取消）→ 不显示");
        Assert.False(Call(new DayOverride
        {
            PeriodsOverride = new List<ClassPeriod>(),
            CancelledPeriodIndexes = new HashSet<int>()
        }), "新版保存且无取消（空列表 + 空集合）→ 不显示");
        Assert.False(Call(new DayOverride
        {
            PeriodsOverride = new List<ClassPeriod> { Period(1, 9, 8) }
        }), "只有非法时段（结束早于开始）→ 归一化后无效，不显示");

        Assert.True(Call(new DayOverride
        {
            PeriodsOverride = new List<ClassPeriod>(),
            CancelledPeriodIndexes = new HashSet<int> { 1, 2, 3, 4, 5 }
        }), "D1 漏网点：PeriodsOverride 为空 + CancelledPeriodIndexes 非空（全部取消）也是有效临时时间表");
        Assert.True(Call(new DayOverride
        {
            PeriodsOverride = null,
            CancelledPeriodIndexes = new HashSet<int> { 2 }
        }), "仅取消节次（PeriodsOverride 为空）→ 应显示");
        Assert.True(Call(new DayOverride
        {
            PeriodsOverride = new List<ClassPeriod> { Period(1, 8, 9) }
        }), "有效时段覆盖 → 应显示");
        Assert.True(Call(new DayOverride
        {
            PeriodsOverride = new List<ClassPeriod> { Period(1, 8, 9) },
            CancelledPeriodIndexes = new HashSet<int> { 2, 4 }
        }), "有效时段覆盖 + 取消部分节次 → 应显示");
    }
}
