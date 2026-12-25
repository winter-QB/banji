using ClassPilot.Core.Settings;
using ClassPilot.Core.Updates;

namespace ClassPilot.Tests;

/// <summary>v1.8.0 自动更新：SemVer 比较与“明天提醒/跳过此版本”策略。</summary>
public static class AutoUpdateTests
{
    [ClassPilotTest(Name = "v1.8 自动更新：SemVer 预发布比较")]
    public static void v18SemVer比较()
    {
        Assert.True(SemVer.TryParse("v1.8.0-rc.1", out var rc1));
        Assert.True(SemVer.TryParse("1.8.0", out var stable));
        Assert.True(SemVer.TryParse("1.8.0-rc.2", out var rc2));
        Assert.True(SemVer.TryParse("1.7.1", out var old));
        Assert.True(rc1.CompareTo(old) > 0);
        Assert.True(rc2.CompareTo(rc1) > 0);
        Assert.True(stable.CompareTo(rc2) > 0);
        Assert.True(stable.CompareTo(rc1) > 0);
        Assert.Equal(0, rc1.CompareTo(rc1));
        Assert.True(SemVer.TryParse("1.8.0+abc", out var withBuild));
        Assert.Equal(0, withBuild.CompareTo(stable));
        Assert.False(SemVer.TryParse("abc", out _));
        Assert.False(SemVer.TryParse("1.8", out _));
    }

    [ClassPilotTest(Name = "v1.8 自动更新：明天提醒 / 跳过此版本策略")]
    public static void v18更新提示策略()
    {
        var info = new UpdateInfo("v1.9.0", Parse("1.9.0"), "notes", "ClassPilot-Setup-1.9.0.exe", "https://example/x.exe", 1);
        var today = new DateOnly(2026, 12, 9);
        var settings = new AppSettings();
        Assert.True(AutoUpdateService.ShouldPrompt(info, settings, today));

        settings.UpdateSkippedVersion = "1.9.0";
        Assert.False(AutoUpdateService.ShouldPrompt(info, settings, today));
        settings.UpdateSkippedVersion = "1.8.0";
        Assert.True(AutoUpdateService.ShouldPrompt(info, settings, today));

        settings.UpdateSkippedVersion = "";
        settings.UpdateSnoozeUntil = today.AddDays(1);
        Assert.False(AutoUpdateService.ShouldPrompt(info, settings, today));
        settings.UpdateSnoozeUntil = today;
        Assert.True(AutoUpdateService.ShouldPrompt(info, settings, today));
    }

    [ClassPilotTest(Name = "v1.8 自动更新：设置默认值与当前版本格式")]
    public static void v18自动更新默认值()
    {
        var s = new AppSettings();
        Assert.Null(s.UpdateSnoozeUntil);
        Assert.Equal("", s.UpdateSkippedVersion);
        Assert.True(SemVer.TryParse(AutoUpdateService.CurrentVersionRaw, out _));
    }

    private static SemVer Parse(string text)
    {
        Assert.True(SemVer.TryParse(text, out var value));
        return value;
    }
}
