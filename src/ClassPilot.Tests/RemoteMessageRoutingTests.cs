using System.Text;
using ClassPilot.Core.Remote;

namespace ClassPilot.Tests;

/// <summary>v1.12.1：主端定向/多选/所有人消息的路由与附件访问控制。</summary>
public static class RemoteMessageRoutingTests
{
    private static string NewRoot()
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "classpilot-msg-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(root);
        return root;
    }

    private static void Cleanup(string root)
    {
        try { System.IO.Directory.Delete(root, true); } catch { /* ignore */ }
    }

    [ClassPilotTest(Name = "v1.12.1 定向/多选/所有人消息只对选中的远端可见")]
    public static void v1121定向消息路由()
    {
        var root = NewRoot();
        try
        {
            var store = new RemoteMessageStore(root);
            var toA = store.AddOutgoing("给A", toAll: false, recipientIds: new[] { "a" }, recipientNames: new[] { "远端A" });
            var toAB = store.AddOutgoing("给AB", toAll: false, recipientIds: new[] { "a", "b" }, recipientNames: new[] { "远端A", "远端B" });
            var toAll = store.AddOutgoing("给所有人", toAll: true);

            Assert.True(toA.RecipientIds.SequenceEqual(new[] { "a" }));
            Assert.True(toAll.ToAll);
            Assert.Equal(0, toAll.RecipientIds.Count);

            Assert.True(store.GetAfterForClient(0, "a").Select(m => m.Id).SequenceEqual(new[] { toA.Id, toAB.Id, toAll.Id }));
            Assert.True(store.GetAfterForClient(0, "b").Select(m => m.Id).SequenceEqual(new[] { toAB.Id, toAll.Id }));
            Assert.True(store.GetAfterForClient(0, "c").Select(m => m.Id).SequenceEqual(new[] { toAll.Id }));
            Assert.True(store.GetAfterForClient(toA.Id, "a").Select(m => m.Id).SequenceEqual(new[] { toAB.Id, toAll.Id }));
            Assert.True(store.GetAfterForClient(toAB.Id, "b").Select(m => m.Id).SequenceEqual(new[] { toAll.Id }));
            Assert.True(store.GetAfterForClient(0, "").Select(m => m.Id).SequenceEqual(new[] { toAll.Id }));

            // 重启后（重新从 JSON 加载）收件人仍然保留
            var reloaded = new RemoteMessageStore(root);
            var loadedAB = reloaded.GetAfter(0).First(m => m.Id == toAB.Id);
            Assert.True(loadedAB.RecipientIds.SequenceEqual(new[] { "a", "b" }));
            Assert.True(loadedAB.RecipientNames.SequenceEqual(new[] { "远端A", "远端B" }));
            Assert.Equal(2, reloaded.GetAfterForClient(0, "a").Count(m => !m.ToAll));
            Assert.Equal(1, reloaded.GetAfterForClient(0, "c").Count);
        }
        finally { Cleanup(root); }
    }

    [ClassPilotTest(Name = "v1.12.1 远端来信只回显给发送者，旧消息保持兼容")]
    public static void v1121远端来信隔离()
    {
        var root = NewRoot();
        try
        {
            var store = new RemoteMessageStore(root);
            var fromA = store.AddIncoming("A 的来信", "A", senderId: "a");
            var fromB = store.AddIncoming("B 的来信", "B", senderId: "b");
            var legacy = store.AddIncoming("旧版来信", "旧版用户");

            Assert.True(store.GetAfterForClient(0, "a").Select(m => m.Id).SequenceEqual(new[] { fromA.Id, legacy.Id }));
            Assert.True(store.GetAfterForClient(0, "b").Select(m => m.Id).SequenceEqual(new[] { fromB.Id, legacy.Id }));
            Assert.True(store.GetAfterForClient(0, "c").Select(m => m.Id).SequenceEqual(new[] { legacy.Id }));

            // 旧版 remote-messages.json（没有 ToAll/RecipientIds/RecipientNames/SenderId 字段）按原来的所有人可见
            var legacyRoot = NewRoot();
            try
            {
                var json = "[{\"id\":1,\"direction\":\"out\",\"sender\":\"主端\",\"text\":\"旧版主端消息\",\"time\":\"2026-01-01T10:00:00\",\"attachmentId\":\"\",\"attachmentName\":\"\",\"attachmentSize\":0,\"contentType\":\"\"}," +
                           "{\"id\":2,\"direction\":\"in\",\"sender\":\"旧版远端\",\"text\":\"旧版远端消息\",\"time\":\"2026-01-01T10:01:00\",\"attachmentId\":\"\",\"attachmentName\":\"\",\"attachmentSize\":0,\"contentType\":\"\"}]";
                System.IO.File.WriteAllText(System.IO.Path.Combine(legacyRoot, "remote-messages.json"), json, Encoding.UTF8);
                var old = new RemoteMessageStore(legacyRoot);
                Assert.Equal(2, old.GetAfterForClient(0, "任意设备").Count);
            }
            finally { Cleanup(legacyRoot); }
        }
        finally { Cleanup(root); }
    }

    [ClassPilotTest(Name = "v1.12.1 定向附件只允许收件人下载")]
    public static void v1121附件访问隔离()
    {
        var root = NewRoot();
        var source = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "classpilot-src-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            var bytes = Encoding.UTF8.GetBytes("ClassPilot v1.12.1 attachment");
            System.IO.File.WriteAllBytes(source, bytes);
            var store = new RemoteMessageStore(root);
            var msg = store.AddOutgoing("给 A 的文件", source, toAll: false, recipientIds: new[] { "a" }, recipientNames: new[] { "远端A" });
            Assert.True(msg.AttachmentId.Length > 0);
            Assert.True(store.TryReadAttachment(msg.AttachmentId, 0, 1024, out var dataA, out var totalA, out _, "a"));
            Assert.True(dataA.SequenceEqual(bytes));
            Assert.Equal((long)bytes.Length, totalA);
            Assert.False(store.TryReadAttachment(msg.AttachmentId, 0, 1024, out _, out _, out _, "b"));
            Assert.True(store.TryReadAttachment(msg.AttachmentId, 0, 1024, out var dataMain, out _, out _, null));
            Assert.True(dataMain.SequenceEqual(bytes));

            var all = store.AddOutgoing("给所有人的文件", source, toAll: true);
            Assert.True(store.TryReadAttachment(all.AttachmentId, 0, 1024, out _, out _, out _, "c"));
            Assert.Throws<InvalidOperationException>(() => store.AddOutgoing("没有对象", toAll: false, recipientIds: Array.Empty<string>()));
        }
        finally
        {
            try { System.IO.File.Delete(source); } catch { /* ignore */ }
            Cleanup(root);
        }
    }

    [ClassPilotTest(Name = "v1.13.0 保留条数可调，超出自动顶掉最早记录并清理旧附件")]
    public static void v1130保留条数裁剪()
    {
        var root = NewRoot();
        var source = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "classpilot-ret-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            System.IO.File.WriteAllText(source, "old attachment");
            var store = new RemoteMessageStore(root);
            store.SetHistoryLimit(20);
            var m1 = store.AddOutgoing("带附件1", source, toAll: true);
            var file1 = System.IO.Directory.EnumerateFiles(store.FilesDirectory, m1.Id + "_*").FirstOrDefault();
            Assert.NotNull(file1);
            var kept = new List<long>();
            for (var i = 2; i <= 21; i++) kept.Add(store.AddOutgoing(i.ToString(), toAll: true).Id);
            Assert.Equal(20, store.HistoryLimit);

            Assert.True(store.GetAfter(0).Select(m => m.Id).SequenceEqual(kept));
            Assert.False(System.IO.File.Exists(file1!), "被顶掉记录的附件应删除");

            var reloaded = new RemoteMessageStore(root);
            Assert.True(reloaded.GetAfter(0).Select(m => m.Id).SequenceEqual(kept));
            Assert.False(reloaded.TryReadAttachment(m1.AttachmentId, 0, 1024, out _, out _, out _));
        }
        finally
        {
            try { System.IO.File.Delete(source); } catch { /* ignore */ }
            Cleanup(root);
        }
    }

    [ClassPilotTest(Name = "v1.13.0 老师设备可接收全部学生来信及其附件")]
    public static void v1130老师中继可见性()
    {
        var root = NewRoot();
        var source = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "classpilot-relay-" + Guid.NewGuid().ToString("N") + ".txt");
        var dest = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "classpilot-relay-copy-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            System.IO.File.WriteAllText(source, "student homework");
            var store = new RemoteMessageStore(root);
            var fromA = store.AddIncoming("A 的作业", "学生A", source, "homework.txt", senderId: "student-a");
            var fromB = store.AddIncoming("B 的留言", "学生B", senderId: "student-b");
            var toTeacher = store.AddOutgoing("给老师的话", toAll: false, recipientIds: new[] { "teacher" }, recipientNames: new[] { "老师电脑" });

            Assert.True(store.GetAfterForClient(0, "student-a").Select(m => m.Id).SequenceEqual(new[] { fromA.Id }));
            Assert.True(store.GetAfterForClient(0, "student-b").Select(m => m.Id).SequenceEqual(new[] { fromB.Id }));
            Assert.True(store.GetAfterForClient(0, "teacher", includeAllIncoming: true).Select(m => m.Id)
                .SequenceEqual(new[] { fromA.Id, fromB.Id, toTeacher.Id }));
            Assert.False(store.GetAfterForClient(0, "teacher", includeAllIncoming: false).Any(m => m.Id == fromA.Id));

            Assert.False(store.TryReadAttachment(fromA.AttachmentId, 0, 1024, out _, out _, out _, "student-b", includeAllIncoming: false));
            Assert.True(store.TryReadAttachment(fromA.AttachmentId, 0, 1024, out _, out _, out _, "teacher", includeAllIncoming: true));
            Assert.True(store.TryCopyAttachmentTo(fromA.AttachmentId, dest, "teacher", includeAllIncoming: true));
            Assert.Equal("student homework", System.IO.File.ReadAllText(dest));
            Assert.False(store.TryCopyAttachmentTo(fromA.AttachmentId, dest, "student-b", includeAllIncoming: false));
        }
        finally
        {
            try { System.IO.File.Delete(source); } catch { /* ignore */ }
            try { System.IO.File.Delete(dest); } catch { /* ignore */ }
            Cleanup(root);
        }
    }

    [ClassPilotTest(Name = "v1.13.0 对话保留条数默认 500 并限制在 20~10000")]
    public static void v1130保留设置默认值()
    {
        var s = new ClassPilot.Core.Settings.AppSettings();
        s.Normalize();
        Assert.Equal(500, s.RemoteMessageHistoryLimit);
        s.RemoteMessageHistoryLimit = 1;
        s.Normalize();
        Assert.Equal(20, s.RemoteMessageHistoryLimit);
        s.RemoteMessageHistoryLimit = 99999;
        s.Normalize();
        Assert.Equal(10000, s.RemoteMessageHistoryLimit);
    }
}
