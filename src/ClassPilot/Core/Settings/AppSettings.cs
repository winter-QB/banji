using ClassPilot.Core.Models;
using ClassPilot.Core.Seating;
using ClassPilot.Core.Grouping;

namespace ClassPilot.Core.Settings;

/// <summary>
/// v1.15.0：设置项取值范围。设置窗口的滑块/标签与 <see cref="AppSettings.Normalize"/> 共用同一组常量，
/// 避免两边范围不一致导致界面显示值与实际生效值不同。上限沿用 Normalize 的既有口径，不收窄老用户数据。
/// </summary>
public static class SettingsRanges
{
    public const int ClassDurationMinutesMin = 1;
    public const int ClassDurationMinutesMax = 600;
    public const int NoticeDurationSecondsMin = 1;
    public const int NoticeDurationSecondsMax = 60;
    public const int EndOverrunSecondsMin = 3;
    public const int EndOverrunSecondsMax = 120;
    public const int IdleMinutesMin = 0;
    public const int IdleMinutesMax = 240;
    public const double ButtonBorderThicknessMin = 0;
    public const double ButtonBorderThicknessMax = 8;
    public const double BubbleBorderThicknessMin = 0;
    public const double BubbleBorderThicknessMax = 10;
    public const double TimerTimeoutFontSizeMin = 40;
    public const double TimerTimeoutFontSizeMax = 300;
}

/// <summary>应用全部可自定义项。所有默认值来自开发文档，均可在设置里改。</summary>
public sealed class AppSettings
{
    public int Version { get; set; } = 3;
    /// <summary>首次安装配置向导是否已完成/不再提醒。</summary>
    public bool SetupWizardCompleted { get; set; } = false;
    /// <summary>用户明确选择以后不再提醒首次配置向导。</summary>
    public bool SetupWizardNeverRemind { get; set; } = false;
    /// <summary>下次启动继续配置时的分步索引（0 基）。</summary>
    public int SetupWizardResumeStep { get; set; } = 0;

    // ---------------- 抽签 ----------------
    public string ActiveRosterId { get; set; } = "";
    public PickDisplayMode PickDisplay { get; set; } = PickDisplayMode.Both;
    /// <summary>标准课时长度（分钟），抽签约束窗口默认用它；与课堂时段绑定。</summary>
    public int ClassDurationMinutes { get; set; } = 45;
    /// <summary>若当天课表可用，抽签窗口优先使用“当前这节课”的真实时长（精确到秒）。</summary>
    public bool PickWindowFollowsCurrentPeriod { get; set; } = true;
    /// <summary>每节课开始时清空“本节课”抽签计数（滚动窗口计数仍保留）。</summary>
    public bool ResetPickSessionOnClassStart { get; set; } = true;
    public bool PickShowIdWhenPickingName { get; set; } = true;

    // ---------------- 课表 / 时钟 ----------------
    /// <summary>铃声误差（秒），[-60, 60]，默认 0。正值表示本程序比铃声慢多少秒（界面上会解释）。</summary>
    public int BellOffsetSeconds { get; set; } = 0;
    public bool ShowClassStartNotice { get; set; } = true;
    public bool ShowClassEndNotice { get; set; } = true;
    /// <summary>上课/下课全屏提示停留秒数。</summary>
    public int NoticeDurationSeconds { get; set; } = 4;
    /// <summary>下课后“下课超时”在宠物上停留的秒数。</summary>
    public int EndOverrunSeconds { get; set; } = 15;
    /// <summary>上课提示背景预设：blue / gradient / orange / custom（自定义取 StartNoticeBackground）。</summary>
    public string StartNoticePreset { get; set; } = "gradient";
    public string StartNoticeBackground { get; set; } = "#317FFF";
    public bool StartNoticeBlurBackdrop { get; set; } = false;
    public bool AlwaysOnTop { get; set; } = true;
    public bool AutoStartWithWindows { get; set; } = false;

    // ---------------- 宠物 ----------------
    /// <summary>整体缩放（历史字段，保留兼容；现在推荐分别用 PetScale / PanelScale）。</summary>
    public double UiScale { get; set; } = 1.0;
    /// <summary>宠物本体缩放（与头顶课表分离），无级，0.2~5。</summary>
    public double PetScale { get; set; } = 1.0;
    /// <summary>头顶课表/常驻信息面板缩放，与宠物本体分离，0.4~4。</summary>
    public double PanelScale { get; set; } = 1.0;
    /// <summary>课表/信息面板相对默认位置的横向偏移（DIP，-800~800；正=向右）。</summary>
    public double PanelOffsetX { get; set; } = 0;
    /// <summary>课表/信息面板相对默认位置的纵向偏移（DIP，-800~800；正=向下）。</summary>
    public double PanelOffsetY { get; set; } = 0;

    // ---------------- v1.3.0：隐藏 / 自动收起 / 气泡提醒 ----------------
    /// <summary>手动隐藏宠物本体（右侧只保留可点击的粗弧线，点一下恢复）。</summary>
    public bool HidePet { get; set; } = false;
    /// <summary>宠物无动态多少分钟后自动收进屏幕侧边变成粗弧线；0 = 关闭。</summary>
    public int PetIdleCollapseMinutes { get; set; } = 10;
    /// <summary>课表无操作多少分钟后自动进入折叠态；0 = 关闭。</summary>
    public int TimetableIdleFoldMinutes { get; set; } = 10;
    /// <summary>非全屏气泡提醒保持秒数（默认 7）。</summary>
    public int NoticeBubbleHoldSeconds { get; set; } = 7;
    /// <summary>班级私有版：每天 12:50 全屏强提醒 + 语音（默认关闭，仅本班电脑开启）。</summary>
    public bool NapReminderEnabled { get; set; } = false;

    // ---------------- v1.8.0：手机遥控（校园局域网） ----------------
    /// <summary>是否在启动时自动开启手机遥控。</summary>
    public bool RemoteControlEnabled { get; set; } = false;
    /// <summary>手机遥控 HTTP 端口。</summary>
    public int RemoteControlPort { get; set; } = 17890;
    /// <summary>v1.8.0：是否启用公网远程中转（ClassPilot主动长连 gy7）。</summary>
    public bool RemoteRelayEnabled { get; set; } = false;
    /// <summary>中转 WebSocket 地址。</summary>
    public string RemoteRelayUrl { get; set; } = "wss://gy7.tail98ac9d.ts.net/banji/agent";
    /// <summary>中转密钥（与 gy7 中继的 token 一致）。</summary>
    public string RemoteRelayToken { get; set; } = "";
    /// <summary>v1.9.0：多人共享服务器时的房间码（为空则用旧版单教室模式）。</summary>
    public string RemoteRelayRoom { get; set; } = "";
    /// <summary>v1.9.0：房间密钥（仅ClassPilot与中继使用，手机上不需要）。</summary>
    public string RemoteRelaySecret { get; set; } = "";
    /// <summary>v1.15.0：中继接入密钥（agent-key，可选，防抢注）。填写后必须与 gy7 中继的 --agent-key / CLASSPILOT_RELAY_AGENT_KEY 一致；
    /// 房间模式与旧版单教室模式都会在 WebSocket 地址追加 &amp;agent=...；留空则不加（兼容未设置 agent-key 的旧中继）。</summary>
    public string RemoteRelayAgentKey { get; set; } = "";
    /// <summary>v1.13.0：对话记录最多保留多少条，超出后自动顶掉最早的记录及其附件。</summary>
    public int RemoteMessageHistoryLimit { get; set; } = 500;

    // ---------------- v1.8.0：自动更新 ----------------
    /// <summary>“明天提醒我”的截止日期（此日期前不再提示）。</summary>
    public DateOnly? UpdateSnoozeUntil { get; set; }
    /// <summary>用户选择“跳过此版本”的版本号（含则不再提示，直到有更新版本）。</summary>
    public string UpdateSkippedVersion { get; set; } = "";

    // ---------------- v1.4.0：单双周 / 值周·值日 ----------------
    /// <summary>开学第一周星期一（值周轮换起点与单双周锚点共用；null = 未设置，首次配置必填）。</summary>
    public DateOnly? SemesterFirstWeekMonday { get; set; }
    /// <summary>启用单双周课表（默认关；关闭时行为与 v1.3 一致）。</summary>
    public bool EnableWeekParity { get; set; } = false;
    /// <summary>单双周锚点周一；null = 使用 SemesterFirstWeekMonday。</summary>
    public DateOnly? WeekParityAnchorDate { get; set; }
    /// <summary>锚点周是否为单周（默认是）。</summary>
    public bool FirstWeekIsOdd { get; set; } = true;
    /// <summary>宠物面板显示“第 X 周 · 单/双周”。</summary>
    public bool ShowWeekNumberOnPet { get; set; } = true;
    /// <summary>上课/下课气泡文案附带单双周后缀。</summary>
    public bool NoticeIncludeWeekParity { get; set; } = false;
    /// <summary>本周单双周手动覆盖（调休/考试周用）；下周自动恢复 Auto。</summary>
    public WeekParityOverrideMode WeekParityOverride { get; set; } = WeekParityOverrideMode.Auto;
    /// <summary>手动覆盖生效的那一周（周一）；跨周自动恢复 Auto。</summary>
    public DateOnly? WeekParityOverrideWeekStart { get; set; }
    /// <summary>宠物课表上方展示值日/值周信息行。</summary>
    public bool ShowDutyOnPet { get; set; } = true;
    /// <summary>值周/值日首次配置向导是否已完成（未完成时首次打开会强制引导设置开学第一周）。</summary>
    public bool DutySetupCompleted { get; set; } = false;

    // ---------------- v1.5.0：上课专注模式 ----------------
    /// <summary>上课后 30 秒至下课前 30 秒自动隐藏宠物形象（连侧边把手一起隐藏）。</summary>
    public bool AutoHidePetDuringClass { get; set; } = true;
    /// <summary>上课后 30 秒至下课前 30 秒自动去掉课表白底、折叠课表并降低不透明度。</summary>
    public bool AutoSimplifyTimetableDuringClass { get; set; } = true;

    // ---------------- v1.6.0：宠物/课表独立窗口 + 专注便签 ----------------
    /// <summary>课表独立窗口位置（屏幕 DIP，null = 首次自动放到宠物上方）。拖动课表时写入。</summary>
    public double? PanelWindowLeft { get; set; }
    public double? PanelWindowTop { get; set; }
    /// <summary>上课专注便签的吸附位置（4 角 × 水平/竖直 + 自由）。</summary>
    public FocusNotePlacement FocusNotePlacement { get; set; } = FocusNotePlacement.TopLeftHorizontal;
    /// <summary>专注便签长度（占屏幕宽/高的百分比，20~80）。</summary>
    public int FocusNoteLengthPercent { get; set; } = 35;
    /// <summary>专注便签背景压暗强度（0~40%）。</summary>
    public int FocusNoteDimPercent { get; set; } = 12;
    /// <summary>专注便签向屏幕中央渐弱的高斯模糊半径（0~24）。</summary>
    public int FocusNoteBlurRadius { get; set; } = 10;
    /// <summary>自由拖动便签位置（DIP，null = 默认右下）；仅 FocusNotePlacement=Free 使用。</summary>
    public double? FocusNoteFreeLeft { get; set; }
    public double? FocusNoteFreeTop { get; set; }
    /// <summary>宠物距屏幕右边缘的偏移（px，缩放前基准单位）。</summary>
    public double PetRightMargin { get; set; } = 0;
    /// <summary>宠物距工作区底部的偏移（px）。</summary>
    public double PetBottomMargin { get; set; } = 0;
    public bool TimetableExpanded { get; set; } = true;
    public bool ShowTimetablePanel { get; set; } = true;
    /// <summary>宠物常驻信息里显示考试/重要日期倒计时（D-Day）。</summary>
    public bool ShowCountdownOnPet { get; set; } = true;
    /// <summary>考试/重要日期倒计时事件列表。</summary>
    public List<CountdownEventItem> CountdownEvents { get; set; } = new();
    public bool EnableQuips { get; set; } = true;
    /// <summary>使用本地台词生成器（模板+语料组合，零联网），比固定台词库更不容易重复。</summary>
    public bool UseLocalQuipGenerator { get; set; } = true;
    /// <summary>宠物陪伴养成统计（使用天数/摸头/抽签/成就）。</summary>
    public bool EnableGrowth { get; set; } = true;
    public bool PetBlinkEnabled { get; set; } = true;
    public bool PetBobEnabled { get; set; } = true;
    /// <summary>“清醒一下”播放的音量（0~1），默认 1 = 应用内最大音量。</summary>
    public double StingVolume { get; set; } = 1.0;

    public PetStyleSettings Pet { get; set; } = new();
    public ButtonStyleSettings Buttons { get; set; } = new();
    public BubbleStyleSettings Bubble { get; set; } = new();
    public NoticeStyleSettings Notice { get; set; } = new();
    /// <summary>端侧生成式 AI（本地 GGUF 模型）设置。</summary>
    public AiSettings Ai { get; set; } = new();
    /// <summary>v1.10.0：座位表（布局、轮换提醒、护法位、导出方向）。</summary>
    public SeatChartSettings SeatChart { get; set; } = new();
    /// <summary>v1.10.0：小组积分榜。</summary>
    public GroupScoreSettings GroupScore { get; set; } = new();

    /// <summary>把非法值收敛到合法范围，并补齐嵌套对象。</summary>
    public void Normalize()
    {
        Pet ??= new PetStyleSettings();
        Buttons ??= new ButtonStyleSettings();
        Bubble ??= new BubbleStyleSettings();
        Notice ??= new NoticeStyleSettings();
        Ai ??= new AiSettings();
        SeatChart ??= new SeatChartSettings();
        GroupScore ??= new GroupScoreSettings();
        CountdownEvents ??= new List<CountdownEventItem>();
        CountdownEvents.RemoveAll(c => c is null || string.IsNullOrWhiteSpace(c.Name));
        foreach (var ev in CountdownEvents)
        {
            if (!ev.Color.StartsWith('#')) ev.Color = "#" + ev.Color;
        }

        if (UiScale <= 0) UiScale = 1.0;
        UiScale = Math.Clamp(UiScale, 0.05, 20.0);
        if (PetScale <= 0) PetScale = 1.0;
        PetScale = Math.Clamp(PetScale, 0.2, 5.0);
        if (PanelScale <= 0) PanelScale = 1.0;
        PanelScale = Math.Clamp(PanelScale, 0.4, 4.0);
        PanelOffsetX = Math.Clamp(PanelOffsetX, -800, 800);
        PanelOffsetY = Math.Clamp(PanelOffsetY, -800, 800);
        PetIdleCollapseMinutes = Math.Clamp(PetIdleCollapseMinutes, SettingsRanges.IdleMinutesMin, SettingsRanges.IdleMinutesMax);
        TimetableIdleFoldMinutes = Math.Clamp(TimetableIdleFoldMinutes, SettingsRanges.IdleMinutesMin, SettingsRanges.IdleMinutesMax);
        NoticeBubbleHoldSeconds = Math.Clamp(NoticeBubbleHoldSeconds, 2, 30);
        FocusNoteLengthPercent = Math.Clamp(FocusNoteLengthPercent, 20, 80);
        FocusNoteDimPercent = Math.Clamp(FocusNoteDimPercent, 0, 40);
        FocusNoteBlurRadius = Math.Clamp(FocusNoteBlurRadius, 0, 24);
        RemoteControlPort = Math.Clamp(RemoteControlPort, 1024, 65535);
        RemoteMessageHistoryLimit = Math.Clamp(RemoteMessageHistoryLimit, 20, 10000);
        // v1.15.0：agent-key 去除首尾空白（空字符串 = 不携带；不让空白字符被当成密钥）。
        RemoteRelayAgentKey = (RemoteRelayAgentKey ?? "").Trim();
        ClassDurationMinutes = Math.Clamp(ClassDurationMinutes, SettingsRanges.ClassDurationMinutesMin, SettingsRanges.ClassDurationMinutesMax);
        BellOffsetSeconds = Math.Clamp(BellOffsetSeconds, -60, 60);
        NoticeDurationSeconds = Math.Clamp(NoticeDurationSeconds, SettingsRanges.NoticeDurationSecondsMin, SettingsRanges.NoticeDurationSecondsMax);
        EndOverrunSeconds = Math.Clamp(EndOverrunSeconds, SettingsRanges.EndOverrunSecondsMin, SettingsRanges.EndOverrunSecondsMax);
        StingVolume = Math.Clamp(StingVolume, 0.0, 1.0);
        PetRightMargin = Math.Clamp(PetRightMargin, 0, 4000);
        PetBottomMargin = Math.Clamp(PetBottomMargin, 0, 4000);
        SetupWizardResumeStep = Math.Clamp(SetupWizardResumeStep, 0, 100);

        Buttons.Normalize();
        Bubble.Normalize();
        Notice.Normalize();
        Pet.Normalize();
        Ai.Normalize();
        SeatChart.Normalize();
        GroupScore.Normalize();
    }

    public AppSettings Clone()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.Pet = Pet.Clone();
        copy.Buttons = Buttons.Clone();
        copy.Bubble = Bubble.Clone();
        copy.Notice = Notice.Clone();
        copy.Ai = Ai.Clone();
        copy.SeatChart = SeatChart.Clone();
        copy.GroupScore = GroupScore.Clone();
        copy.CountdownEvents = CountdownEvents.Select(c => c.Clone()).ToList();
        return copy;
    }
}

/// <summary>
/// 宠物外观（第二轮用户要求）：<b>方形、扁扁的</b>小方块生物，两只小方形手 + 两只小方形脚，
/// 两只纯黑实心小圆点眼睛；无腮红/鼻子/嘴巴/高光；颜色不用橙色，默认雾蓝色。
/// </summary>
public sealed class PetStyleSettings
{
    public string BodyColor { get; set; } = "#8FB6F2";
    /// <summary>身体底边/手臂的略深色。</summary>
    public string BodyShadeColor { get; set; } = "#6E96DA";
    /// <summary>身体正面下半部分的浅色（可选细节，默认同色系）。</summary>
    public string BellyColor { get; set; } = "#B7CFF7";
    public string EyeColor { get; set; } = "#231F20";
    public string CheekColor { get; set; } = "#FFB4A2";
    /// <summary>默认关闭（用户明确要求不要腮红）。</summary>
    public bool ShowCheeks { get; set; } = false;

    public void Normalize()
    {
        BodyColor = NormalizeHex(BodyColor, "#8FB6F2");
        BodyShadeColor = NormalizeHex(BodyShadeColor, "#6E96DA");
        BellyColor = NormalizeHex(BellyColor, "#B7CFF7");
        EyeColor = NormalizeHex(EyeColor, "#231F20");
        CheekColor = NormalizeHex(CheekColor, "#FFB4A2");
    }

    public PetStyleSettings Clone() => (PetStyleSettings)MemberwiseClone();

    internal static string NormalizeHex(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        value = value.Trim();
        if (!value.StartsWith('#')) value = "#" + value;
        try
        {
            var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(value);
            return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        catch
        {
            return fallback;
        }
    }
}

/// <summary>功能区按钮样式（默认值即开发文档第 4 章附录）。</summary>
public sealed class ButtonStyleSettings
{
    public string IdleColor { get; set; } = "#317FFF";
    public int IdleOpacityPercent { get; set; } = 10;
    public string HoverColor { get; set; } = "#5998FF";
    public int HoverOpacityPercent { get; set; } = 0;
    public string PressedColor { get; set; } = "#0051D6";
    public int PressedOpacityPercent { get; set; } = 0;
    public string AccentColor { get; set; } = "#FF3030";
    public int AccentOpacityPercent { get; set; } = 0;
    public double BorderThickness { get; set; } = 1.5;
    /// <summary>圆角 R，默认 8，与 Win11 输入法预览框一致。</summary>
    public double CornerRadius { get; set; } = 8;
    /// <summary>阴影右下 45°，距离 3 磅 ≈ 4px。</summary>
    public double ShadowOffset { get; set; } = 4;
    public int ShadowOpacityPercent { get; set; } = 12;
    public string ShadowColor { get; set; } = "#000000";
    public double FontSize { get; set; } = 14;

    public void Normalize()
    {
        IdleColor = PetStyleSettings.NormalizeHex(IdleColor, "#317FFF");
        HoverColor = PetStyleSettings.NormalizeHex(HoverColor, "#5998FF");
        PressedColor = PetStyleSettings.NormalizeHex(PressedColor, "#0051D6");
        AccentColor = PetStyleSettings.NormalizeHex(AccentColor, "#FF3030");
        ShadowColor = PetStyleSettings.NormalizeHex(ShadowColor, "#000000");
        IdleOpacityPercent = Math.Clamp(IdleOpacityPercent, 0, 100);
        HoverOpacityPercent = Math.Clamp(HoverOpacityPercent, 0, 100);
        PressedOpacityPercent = Math.Clamp(PressedOpacityPercent, 0, 100);
        AccentOpacityPercent = Math.Clamp(AccentOpacityPercent, 0, 100);
        BorderThickness = Math.Clamp(BorderThickness, SettingsRanges.ButtonBorderThicknessMin, SettingsRanges.ButtonBorderThicknessMax);
        CornerRadius = Math.Clamp(CornerRadius, 0, 40);
        ShadowOffset = Math.Clamp(ShadowOffset, 0, 24);
        ShadowOpacityPercent = Math.Clamp(ShadowOpacityPercent, 0, 100);
        FontSize = Math.Clamp(FontSize, 8, 40);
    }

    public ButtonStyleSettings Clone() => (ButtonStyleSettings)MemberwiseClone();
}

/// <summary>对话气泡外观（第二轮用户要求：白底、不使用高斯模糊底）。</summary>
public sealed class BubbleStyleSettings
{
    /// <summary>“透明度”语义：0 = 完全不透明的白底（默认），50 = 半透明。</summary>
    public int OpacityPercent { get; set; } = 0;
    /// <summary>是否使用截屏高斯模糊作为气泡底（默认关闭；白底更清楚）。</summary>
    public bool UseBlur { get; set; } = false;
    public double BlurRadius { get; set; } = 14;
    public string BackgroundColor { get; set; } = "#FFFFFF";
    public string BorderColor { get; set; } = "#3E6BFF";
    public double BorderThickness { get; set; } = 2;
    public string TextColor { get; set; } = "#2E69FF";
    public double MaxWidth { get; set; } = 380;
    /// <summary>打字机速度：每个字的毫秒数。</summary>
    public int TypewriterMsPerChar { get; set; } = 28;
    /// <summary>抽签结果气泡停留毫秒数（文档要求 10 秒）。</summary>
    public int PickBubbleDurationMs { get; set; } = 10000;
    public bool ShowTail { get; set; } = true;

    public void Normalize()
    {
        OpacityPercent = Math.Clamp(OpacityPercent, 0, 100);
        BlurRadius = Math.Clamp(BlurRadius, 0, 60);
        BorderColor = PetStyleSettings.NormalizeHex(BorderColor, "#3E6BFF");
        BackgroundColor = PetStyleSettings.NormalizeHex(BackgroundColor, "#FFFFFF");
        TextColor = PetStyleSettings.NormalizeHex(TextColor, "#2E69FF");
        BorderThickness = Math.Clamp(BorderThickness, SettingsRanges.BubbleBorderThicknessMin, SettingsRanges.BubbleBorderThicknessMax);
        MaxWidth = Math.Clamp(MaxWidth, 120, 1200);
        TypewriterMsPerChar = Math.Clamp(TypewriterMsPerChar, 0, 200);
        PickBubbleDurationMs = Math.Clamp(PickBubbleDurationMs, 1000, 60000);
    }

    public BubbleStyleSettings Clone() => (BubbleStyleSettings)MemberwiseClone();
}

/// <summary>全屏上下课提示样式。</summary>
public sealed class NoticeStyleSettings
{
    public string ClassStartTextColor { get; set; } = "#FFFFFF";
    /// <summary>下课纯文字颜色：默认白色，配合自动对比描边，在任何桌面/PPT 背景上都能看清。</summary>
    public string ClassEndTextColor { get; set; } = "#FFFFFF";
    public int ClassEndTextOpacityPercent { get; set; } = 92;
    public double ClassStartFontSize { get; set; } = 130;
    public double ClassEndFontSize { get; set; } = 110;
    public double TimerTimeoutFontSize { get; set; } = 96;
    public int BlurBackdropOpacityPercent { get; set; } = 45;

    public void Normalize()
    {
        ClassStartTextColor = PetStyleSettings.NormalizeHex(ClassStartTextColor, "#FFFFFF");
        ClassEndTextColor = PetStyleSettings.NormalizeHex(ClassEndTextColor, "#1F2329");
        ClassEndTextOpacityPercent = Math.Clamp(ClassEndTextOpacityPercent, 0, 100);
        ClassStartFontSize = Math.Clamp(ClassStartFontSize, 40, 300);
        ClassEndFontSize = Math.Clamp(ClassEndFontSize, 40, 300);
        TimerTimeoutFontSize = Math.Clamp(TimerTimeoutFontSize, SettingsRanges.TimerTimeoutFontSizeMin, SettingsRanges.TimerTimeoutFontSizeMax);
        BlurBackdropOpacityPercent = Math.Clamp(BlurBackdropOpacityPercent, 0, 100);
    }

    public NoticeStyleSettings Clone() => (NoticeStyleSettings)MemberwiseClone();
}

/// <summary>端侧生成式 AI 设置（v1.2.0）。模型为 GGUF 文件，本地推理，联网只用于下载模型。</summary>
public sealed class AiSettings
{
    /// <summary>已加载/选择的 GGUF 模型完整路径（空 = 未安装）。</summary>
    public string ModelPath { get; set; } = "";
    public string ModelName { get; set; } = "";
    /// <summary>最近一次选择/下载的模型 Id，用于设置界面回显。</summary>
    public string LastModelId { get; set; } = "";
    /// <summary>宠物摸头台词优先尝试 AI 生成（未加载模型时自动回退本地台词库）。</summary>
    public bool EnableAiQuips { get; set; } = true;
    /// <summary>启动时自动加载上次的模型（后台加载，不阻塞宠物）。</summary>
    public bool AutoLoadModel { get; set; } = true;
    /// <summary>推理线程数，0 = 自动（物理核数一半）。</summary>
    public int Threads { get; set; } = 0;
    /// <summary>上下文长度（tokens）。</summary>
    public int ContextSize { get; set; } = 2048;
    public double Temperature { get; set; } = 0.8;
    public int MaxTokens { get; set; } = 256;
    /// <summary>v1.10.0：AI 指令使用的模型提供方：local（本地 Qwen）或 deepseek（OpenAI 兼容 API）。</summary>
    public string Provider { get; set; } = "local";
    public string ApiBaseUrl { get; set; } = "https://api.deepseek.com/v1";
    public string ApiKey { get; set; } = "";
    public string ApiModel { get; set; } = "deepseek-chat";
    /// <summary>v1.11.0：传旨朗读引擎：sapi（系统语音）或 piper（本地自然语音）。</summary>
    public string TtsEngine { get; set; } = "sapi";
    public string PiperExePath { get; set; } = "";
    public string PiperModelPath { get; set; } = "";

    public void Normalize()
    {
        ModelPath ??= "";
        ModelName ??= "";
        LastModelId ??= "";
        Provider = string.IsNullOrWhiteSpace(Provider) ? "local" : Provider.Trim().ToLowerInvariant();
        ApiBaseUrl = string.IsNullOrWhiteSpace(ApiBaseUrl) ? "https://api.deepseek.com/v1" : ApiBaseUrl.Trim();
        ApiKey ??= "";
        ApiModel = string.IsNullOrWhiteSpace(ApiModel) ? "deepseek-chat" : ApiModel.Trim();
        TtsEngine = string.Equals(TtsEngine, "piper", StringComparison.OrdinalIgnoreCase) ? "piper" : "sapi";
        PiperExePath ??= "";
        PiperModelPath ??= "";
        Threads = Math.Clamp(Threads, 0, 64);
        ContextSize = Math.Clamp(ContextSize, 512, 8192);
        Temperature = Math.Clamp(Temperature, 0.0, 1.5);
        MaxTokens = Math.Clamp(MaxTokens, 32, 1024);
    }

    public AiSettings Clone() => (AiSettings)MemberwiseClone();
}
