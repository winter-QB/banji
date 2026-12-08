using Banji.Core.Remote;

namespace Banji.Tests;

/// <summary>v1.8.0 手机遥控：角色权限 / 配对码 / 写操作白名单。</summary>
public static class RemoteControlTests
{
    [BanjiTest(Name = "v1.8 手机遥控：只读不能写操作，同学可抽签计时，管理可调课")]
    public static void v18角色权限()
    {
        Assert.False(RemotePolicy.IsActionAllowed(RemoteRole.ReadOnly, "pick"));
        Assert.False(RemotePolicy.IsActionAllowed(RemoteRole.ReadOnly, "timer.start"));
        Assert.False(RemotePolicy.IsActionAllowed(RemoteRole.ReadOnly, "timetable.set"));
        Assert.True(RemotePolicy.IsActionAllowed(RemoteRole.ReadOnly, "state"));

        Assert.True(RemotePolicy.IsActionAllowed(RemoteRole.Student, "pick"));
        Assert.True(RemotePolicy.IsActionAllowed(RemoteRole.Student, "timer.stopwatch"));
        Assert.False(RemotePolicy.IsActionAllowed(RemoteRole.Student, "timetable.set"));

        Assert.True(RemotePolicy.IsActionAllowed(RemoteRole.Manager, "timetable.set"));
        Assert.True(RemotePolicy.IsActionAllowed(RemoteRole.Manager, "timetable.clear"));
        Assert.True(RemotePolicy.IsActionAllowed(RemoteRole.Manager, "notice.send"));
        Assert.False(RemotePolicy.IsActionAllowed(RemoteRole.Student, "notice.send"));
        Assert.False(RemotePolicy.IsActionAllowed(RemoteRole.Manager, "unknown.action"));
    }

    [BanjiTest(Name = "v1.8 手机遥控：配对码 6 位数字且角色可解析")]
    public static void v18配对码格式()
    {
        var code = RemotePairCodes.NewCode(n => 42);
        Assert.True(RemotePairCodes.IsWellFormed(code));
        Assert.False(RemotePairCodes.IsWellFormed("12345"));
        Assert.False(RemotePairCodes.IsWellFormed("abcdef"));
        Assert.False(RemotePairCodes.IsWellFormed(""));

        Assert.True(RemoteRoles.TryParse("manager", out var manager));
        Assert.Equal(RemoteRole.Manager, manager);
        Assert.True(RemoteRoles.TryParse("只读", out var readOnly));
        Assert.Equal(RemoteRole.ReadOnly, readOnly);
        Assert.False(RemoteRoles.TryParse("root", out _));
        Assert.True(RemoteRoles.CanModifyTimetable(RemoteRole.Manager));
        Assert.True(RemoteRoles.CanControl(RemoteRole.Student));
    }

    [BanjiTest(Name = "v1.8 手机遥控：设置默认关闭且端口收敛")]
    public static void v18设置默认值()
    {
        var s = new Banji.Core.Settings.AppSettings();
        s.Normalize();
        Assert.False(s.RemoteControlEnabled);
        Assert.Equal(17890, s.RemoteControlPort);

        s.RemoteControlPort = 80;
        s.Normalize();
        Assert.Equal(1024, s.RemoteControlPort);

        s.RemoteControlPort = 70000;
        s.Normalize();
        Assert.Equal(65535, s.RemoteControlPort);
    }
}
