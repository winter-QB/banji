using System.Reflection;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Ai;
using ClassPilot.Core.Models;
using ClassPilot.Core.Notices;
using ClassPilot.Core.Picker;
using ClassPilot.Core.Remote;
using ClassPilot.Core.Timetable;

namespace ClassPilot.Tests;

/// <summary>v1.14.1 通读修复的回归测试（只测纯逻辑/存储，不弹窗口、不依赖网络）。</summary>
public static class RegressionV1141Tests
{
    private static readonly DateTime Day = new(2026, 12, 26, 9, 0, 0);

    [ClassPilotTest]
    public static void 抽签_间隔规则按最近4次抽取而不是最近4个不同学生()
    {
        var records = new List<PickRecord>
        {
            new() { StudentKey = "A", PickedAt = Day },
            new() { StudentKey = "B", PickedAt = Day.AddSeconds(1) },
            new() { StudentKey = "C", PickedAt = Day.AddSeconds(2) },
            new() { StudentKey = "D", PickedAt = Day.AddSeconds(3) },
            new() { StudentKey = "B", PickedAt = Day.AddSeconds(4) }
        };
        var method = typeof(PickService).GetMethod("RecentStudentKeys", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method, "找不到 PickService.RecentStudentKeys");
        var keys = (HashSet<string>)method!.Invoke(null, new object[] { records })!;
        Assert.True(keys.SetEquals(new[] { "B", "C", "D" }), "最近 4 次抽取是 B,C,D,B，涉及的人应为 B/C/D；A 已隔 4 次以上，不应被排除");
    }

    [ClassPilotTest]
    public static void 提醒文案_午休开始应显示午休而不是大课间()
    {
        var snapshot = new ScheduleSnapshot
        {
            Now = Day.AddHours(3),
            Phase = SchedulePhase.LunchBreak,
            HasTimetable = true,
            Today = Array.Empty<CourseOccurrence>()
        };
        var transition = new ClassTransitionEventArgs
        {
            Kind = ClassTransitionKind.BreakStarted,
            Time = snapshot.Now,
            Snapshot = snapshot
        };
        var toast = NoticeToastText.ForTransition(transition, 7000);
        Assert.Equal("午休", toast.Title);

        var normal = NoticeToastText.ForTransition(new ClassTransitionEventArgs
        {
            Kind = ClassTransitionKind.BreakStarted,
            Time = snapshot.Now,
            Snapshot = new ScheduleSnapshot { Now = snapshot.Now, Phase = SchedulePhase.Break, HasTimetable = true }
        }, 7000);
        Assert.Equal("大课间", normal.Title);
    }

    [ClassPilotTest]
    public static void 远端消息_零字节附件可以完成上传并读取()
    {
        var root = Path.Combine(Path.GetTempPath(), "classpilot-empty-upload-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new RemoteMessageStore(root);
            var uploadId = store.BeginUpload("empty.txt", 0);
            var msg = store.FinishUpload(uploadId, "学生A", senderId: "student-a");
            Assert.Equal("empty.txt", msg.AttachmentName);
            Assert.True(!string.IsNullOrEmpty(msg.AttachmentId), "零字节文件也应产生附件记录");
            Assert.True(store.TryReadAttachment(msg.AttachmentId, 0, 1024, out var data, out var total, out var name, "student-a"));
            Assert.Equal(0L, total);
            Assert.Equal(0, data.Length);
            Assert.Equal("empty.txt", name);
            Assert.Equal(-1L, store.AppendChunk("no-such-upload", new byte[] { 1, 2, 3 }));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* ignore */ }
        }
    }

    [ClassPilotTest]
    public static void 远端消息_超过24小时的残留分片在启动时清理()
    {
        var root = Path.Combine(Path.GetTempPath(), "classpilot-stale-upload-" + Guid.NewGuid().ToString("N"));
        try
        {
            var uploads = Path.Combine(root, "remote-files", "uploads");
            Directory.CreateDirectory(uploads);
            var oldPart = Path.Combine(uploads, "old.part");
            var freshPart = Path.Combine(uploads, "fresh.part");
            File.WriteAllText(oldPart, "old");
            File.WriteAllText(freshPart, "fresh");
            File.SetLastWriteTimeUtc(oldPart, DateTime.UtcNow.AddHours(-25));
            _ = new RemoteMessageStore(root);
            Assert.False(File.Exists(oldPart), "超过 24 小时的 .part 应被清理");
            Assert.True(File.Exists(freshPart), "未过期的 .part 不应被删除");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* ignore */ }
        }
    }

    [ClassPilotTest]
    public static void 旧版手机页_宠物与课表按钮不再发送未授权动作()
    {
        var type = typeof(RemoteMessageStore).Assembly.GetType("ClassPilot.Core.Remote.RemoteLegacyPage");
        Assert.NotNull(type, "找不到 RemoteLegacyPage");
        var field = type!.GetField("Html", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(field, "找不到 RemoteLegacyPage.Html");
        var html = (string)field!.GetValue(null)!;
        Assert.False(html.Contains("act('pet.toggle')"), "不应再发送未列入白名单的 pet.toggle");
        Assert.False(html.Contains("act('table.toggle')"), "不应再发送未列入白名单的 table.toggle");
        Assert.True(html.Contains("togglePet()") && html.Contains("toggleTable()"), "应改为按当前状态发送 show/hide");
        Assert.True(html.Contains("pet.show") && html.Contains("table.show") && html.Contains("pet.hide") && html.Contains("table.hide"));
    }

    [ClassPilotTest]
    public static void 课表导入_同一格重复课程保留最后一条()
    {
        var path = Path.Combine(Path.GetTempPath(), "classpilot-dup-course-" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            var csv = "星期,节次,课程,开始时间,结束时间\r\n" +
                      "周一,1,数学,08:00,08:45\r\n" +
                      "周一,1,物理,08:00,08:45\r\n";
            File.WriteAllText(path, csv, new UTF8Encoding(true));
            var preview = TimetableImporter.Preview(path);
            Assert.NotNull(preview.Candidate);
            Assert.Equal("物理", preview.Candidate!.CourseAt(DayOfWeek.Monday, 1), "同格重复与 TimetableParityEditor 保持一致：保留最后一条");
        }
        finally
        {
            try { File.Delete(path); } catch { /* ignore */ }
        }
    }

    [ClassPilotTest]
    public static void AI指令护栏_能解析秒数倒计时()
    {
        var method = typeof(AiCommandService).GetMethod("ApplyGuardrails", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method, "找不到 AiCommandService.ApplyGuardrails");
        var plan = new AiCommandPlan { Action = "start_timer", Args = new Dictionary<string, string>() };

        var onlySeconds = (AiCommandPlan)method!.Invoke(null, new object[] { plan, "开始30秒倒计时" })!;
        Assert.Equal("start_timer", onlySeconds.Action);
        Assert.Equal("30", onlySeconds.Args.GetValueOrDefault("seconds"));
        Assert.False(onlySeconds.Args.ContainsKey("minutes"), "只有秒时不应写入分钟");

        var mixed = (AiCommandPlan)method.Invoke(null, new object[] { plan, "开始1分钟30秒倒计时" })!;
        Assert.Equal("1", mixed.Args.GetValueOrDefault("minutes"));
        Assert.Equal("30", mixed.Args.GetValueOrDefault("seconds"));

        var shortForm = (AiCommandPlan)method.Invoke(null, new object[] { plan, "开始1分30秒倒计时" })!;
        Assert.Equal("1", shortForm.Args.GetValueOrDefault("minutes"));
        Assert.Equal("30", shortForm.Args.GetValueOrDefault("seconds"));
    }
}
