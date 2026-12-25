using ClassPilot.Core.Remote;

namespace ClassPilot.Tests;

/// <summary>v1.8.0 手机遥控：角色权限 / 配对码 / 写操作白名单。</summary>
public static class RemoteControlTests
{
    [ClassPilotTest(Name = "v1.8 手机遥控：只读不能写操作，同学可抽签计时，管理可调课")]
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

    [ClassPilotTest(Name = "v1.8 手机遥控：配对码 6 位数字且角色可解析")]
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

    [ClassPilotTest(Name = "v1.8 手机遥控：永久密码创建/查找/删除，开发者码不可删除")]
    public static void v18永久密码()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "classpilot-keys-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new PermanentAccessStore(path);
            Assert.Equal(6, PermanentAccessStore.DeveloperCode.Length);
            var dev = store.FindByCode(PermanentAccessStore.DeveloperCode);
            Assert.NotNull(dev);
            Assert.True(dev!.IsClassTeacher);
            Assert.False(store.Delete(PermanentAccessStore.DeveloperId));

            var created = store.Create("张老师", "数学", true);
            Assert.Equal("张老师", created.OwnerName);
            Assert.Equal("数学", created.Subject);
            Assert.True(created.IsClassTeacher);
            Assert.True(RemotePairCodes.IsWellFormed(created.Code));
            var found = store.FindByCode(created.Code);
            Assert.NotNull(found);
            Assert.Equal(created.Id, found!.Id);
            Assert.True(store.Snapshot().Any(k => k.Id == created.Id));
            Assert.True(store.Delete(created.Id));
            Assert.Null(store.FindByCode(created.Code));
            Assert.False(store.Delete(created.Id));
        }
        finally
        {
            try { System.IO.File.Delete(path); } catch { /* ignore */ }
        }
    }

    [ClassPilotTest(Name = "v1.8 手机遥控：设置默认关闭且端口收敛")]
    public static void v18设置默认值()
    {
        var s = new ClassPilot.Core.Settings.AppSettings();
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
