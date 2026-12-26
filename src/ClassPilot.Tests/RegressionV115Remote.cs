using System.Net;
using System.Text;
using System.Text.Json;
using ClassPilot.Core.Remote;

namespace ClassPilot.Tests;

/// <summary>
/// v1.15 远端/中继修复的回归测试（只测纯逻辑/存储，不弹窗口、不联网；中继的端到端验证见
/// D:\Program\workshop\.runtime\tmp\relay-v115-test.mjs）。
/// </summary>
public static class RegressionV115Remote
{
    private static string NewRoot(string tag)
    {
        var root = Path.Combine(Path.GetTempPath(), $"classpilot-v115-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Cleanup(string root)
    {
        try { Directory.Delete(root, true); } catch { /* ignore */ }
    }

    [ClassPilotTest(Name = "v1.15 R3 配对限流：同一 IP 每分钟 10 次，窗口滑过后恢复，不同 IP 互不影响")]
    public static void R3配对限流()
    {
        var limiter = new PairAttemptLimiter(10, TimeSpan.FromSeconds(60));
        var t0 = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 10; i++)
            Assert.True(limiter.TryAcquire("203.0.113.5", t0.AddSeconds(i)), $"第 {i + 1} 次尝试应被允许");
        Assert.False(limiter.TryAcquire("203.0.113.5", t0.AddSeconds(10)), "第 11 次尝试应被限流");
        Assert.True(limiter.IsLimited("203.0.113.5", t0.AddSeconds(11)));
        Assert.True(limiter.TryAcquire("203.0.113.6", t0.AddSeconds(11)), "不同 IP 不应受影响");

        // 滑动窗口：t0+60 时最早的那次（t0+0）已滚出窗口，可再获得一次配额；但紧接着的下一次又超限。
        Assert.False(limiter.IsLimited("203.0.113.5", t0.AddSeconds(60)));
        Assert.True(limiter.TryAcquire("203.0.113.5", t0.AddSeconds(60)));
        Assert.False(limiter.TryAcquire("203.0.113.5", t0.AddSeconds(60.5)));
        // 全部窗口都滑过后恢复完整 10 次额度。
        for (var i = 0; i < 10; i++)
            Assert.True(limiter.TryAcquire("203.0.113.5", t0.AddSeconds(200 + i)));
        limiter.Reset();
        Assert.True(limiter.TryAcquire("203.0.113.5", t0.AddSeconds(200)));
    }

    [ClassPilotTest(Name = "v1.15 R9 配对失败分类：只有主端明确 pair_invalid 才清永久密钥，503/504/非 JSON 均视为暂时不可用")]
    public static void R9配对失败分类()
    {
        // 新版主端：401 + ok=false + reason=pair_invalid → 明确拒绝
        Assert.Equal(RemotePairFailureKind.ExplicitRejection,
            RemotePairReply.ClassifyFailure(401, true, true, "pair_invalid", "配对码无效或已过期"));
        // 旧版主端：没有 reason，但固定文案含“无效/过期” → 明确拒绝
        Assert.Equal(RemotePairFailureKind.ExplicitRejection,
            RemotePairReply.ClassifyFailure(401, true, true, null, "配对码无效或已过期，请在ClassPilot上重新生成"));
        // 中继 503（房间 agent 离线）/ 504（超时）/ 429（限流）→ 暂时不可用，绝不能清密钥
        Assert.Equal(RemotePairFailureKind.Transient, RemotePairReply.ClassifyFailure(503, true, true, null, "该房间的ClassPilot尚未连接"));
        Assert.Equal(RemotePairFailureKind.Transient, RemotePairReply.ClassifyFailure(504, true, true, null, "ClassPilot响应超时"));
        Assert.Equal(RemotePairFailureKind.Transient, RemotePairReply.ClassifyFailure(429, true, true, "rate_limited", "配对尝试过于频繁，请稍后再试"));
        // 非 JSON（旧中继纯文本 / 反代错误页 / 空响应）→ 暂时不可用
        Assert.Equal(RemotePairFailureKind.Transient, RemotePairReply.ClassifyFailure(503, false, false, null, "HTTP 503：该房间的ClassPilot尚未连接"));
        Assert.Equal(RemotePairFailureKind.Transient, RemotePairReply.ClassifyFailure(401, false, false, null, ""));
        // 401 但没有明确失效标记（例如主端重启中的临时 401）→ 按暂时不可用处理，绝不清密钥
        Assert.Equal(RemotePairFailureKind.Transient, RemotePairReply.ClassifyFailure(401, true, true, null, "未配对或登录已过期"));
        Assert.Equal(RemotePairFailureKind.Transient, RemotePairReply.ClassifyFailure(401, true, false, "pair_invalid", ""));
        Assert.Equal(RemotePairFailureKind.Transient, RemotePairReply.ClassifyFailure(500, true, true, null, "主端内部错误"));

        // 非 JSON 正文摘要：折叠空白、空响应给固定文案、超长截断
        Assert.Equal("网络响应异常（空响应）", RemotePairReply.SummarizeBody("  \r\n\t "));
        Assert.Equal("a b c", RemotePairReply.SummarizeBody("a\r\n  b\tc"));
        Assert.True(RemotePairReply.SummarizeBody(new string('x', 300)).EndsWith("…"));
        Assert.Equal(101, RemotePairReply.SummarizeBody(new string('x', 300)).Length);
    }

    [ClassPilotTest(Name = "v1.15 R10 监听地址：只选私有局域网 IPv4，排除 Tailscale 100.64/10、169.254 与公网地址")]
    public static void R10监听地址筛选()
    {
        Assert.True(RemoteNetwork.IsPrivateLanIPv4(IPAddress.Parse("192.168.1.20")));
        Assert.True(RemoteNetwork.IsPrivateLanIPv4(IPAddress.Parse("10.0.0.8")));
        Assert.True(RemoteNetwork.IsPrivateLanIPv4(IPAddress.Parse("172.16.0.1")));
        Assert.True(RemoteNetwork.IsPrivateLanIPv4(IPAddress.Parse("172.31.255.254")));
        Assert.False(RemoteNetwork.IsPrivateLanIPv4(IPAddress.Parse("172.32.0.1")), "172.32 不在 172.16/12 内");
        Assert.False(RemoteNetwork.IsPrivateLanIPv4(IPAddress.Parse("100.121.145.114")), "Tailscale 100.64/10 不应被监听");
        Assert.False(RemoteNetwork.IsPrivateLanIPv4(IPAddress.Parse("169.254.1.2")), "链路本地地址不应被监听");
        Assert.False(RemoteNetwork.IsPrivateLanIPv4(IPAddress.Parse("8.8.8.8")), "公网地址不应被监听");
        Assert.False(RemoteNetwork.IsPrivateLanIPv4(IPAddress.Parse("127.0.0.1")), "回环单独添加，不算局域网");
        Assert.False(RemoteNetwork.IsPrivateLanIPv4(IPAddress.IPv6Loopback));

        var addresses = RemoteNetwork.GetListenAddresses();
        Assert.True(addresses.Count >= 1, "至少应监听回环");
        Assert.Equal(IPAddress.Loopback, addresses[0]);
        Assert.False(addresses.Any(a => a.Equals(IPAddress.Any)), "绝不能回退到 0.0.0.0");
        Assert.True(addresses.Skip(1).All(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && RemoteNetwork.IsPrivateLanIPv4(a)),
            "除回环外只允许私有局域网 IPv4");

        var lan = RemoteNetwork.GetLanIPv4();
        var preferred = RemoteNetwork.PreferredIPv4();
        if (lan.Count == 0) Assert.Equal("127.0.0.1", preferred);
        else
        {
            Assert.Equal(lan[0], preferred);
            Assert.True(addresses.Skip(1).Select(a => a.ToString()).SequenceEqual(lan));
        }
    }

    [ClassPilotTest(Name = "v1.15 R14 消息存储：先写 .tmp 再原子替换并保留 .bak，重启后可完整加载")]
    public static void R14原子保存与备份()
    {
        var root = NewRoot("atomic");
        try
        {
            var store = new RemoteMessageStore(root);
            var jsonPath = Path.Combine(root, "remote-messages.json");
            var first = store.AddOutgoing("第一条消息", toAll: true);
            Assert.True(File.Exists(jsonPath), "首次保存应生成主文件");
            Assert.False(File.Exists(jsonPath + ".tmp"), "保存完成后不应残留 .tmp");
            Assert.False(File.Exists(jsonPath + ".bak"), "首次保存（无旧文件）不应凭空生成 .bak");

            var second = store.AddOutgoing("第二条消息", toAll: true);
            Assert.False(File.Exists(jsonPath + ".tmp"), "第二次保存完成后不应残留 .tmp");
            Assert.True(File.Exists(jsonPath + ".bak"), "第二次保存应把上一版保留为 .bak");

            var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var backup = JsonSerializer.Deserialize<List<RemoteMessage>>(File.ReadAllText(jsonPath + ".bak"), opts);
            Assert.NotNull(backup);
            Assert.Equal(1, backup!.Count);
            Assert.Equal(first.Id, backup[0].Id);
            Assert.Equal("第一条消息", backup[0].Text);

            // 主文件是最新完整版本；重新构造存储（模拟重启）能读到两条，说明原子替换没有丢数据。
            var reloaded = new RemoteMessageStore(root);
            var all = reloaded.GetAfter(0);
            Assert.Equal(2, all.Count);
            Assert.Equal(first.Id, all[0].Id);
            Assert.Equal(second.Id, all[1].Id);
            Assert.Equal("第二条消息", all[1].Text);

            // 仍是 Web 缩进 JSON（保留原格式选项，不是压缩成一行）。
            var json = File.ReadAllText(jsonPath);
            Assert.True(json.Contains('\n'), "保存结果应保留缩进换行");
        }
        finally { Cleanup(root); }
    }

    [ClassPilotTest(Name = "v1.15 R14 分块上传：声明超过 1GB 拒绝；声明 size=0 的累计写入也受 1GB 硬上限约束；size>0 仍校验总量")]
    public static void R14上传大小上限()
    {
        var root = NewRoot("upload");
        try
        {
            var store = new RemoteMessageStore(root);
            Assert.Throws<InvalidOperationException>(() => store.BeginUpload("huge.bin", RemoteMessageStore.MaxAttachmentBytes + 1));
            // 恰好 1GB 的声明允许开始上传（写入仍由分块校验逐步限制）。
            var okId = store.BeginUpload("max.bin", RemoteMessageStore.MaxAttachmentBytes);
            Assert.True(okId.Length > 0);

            // 声明 size=0 的无限追加已封堵：累计超过 1GB 时抛中文异常。
            Assert.Throws<InvalidOperationException>(() => RemoteMessageStore.ValidateChunkSize(0, RemoteMessageStore.MaxAttachmentBytes, 1));
            RemoteMessageStore.ValidateChunkSize(0, RemoteMessageStore.MaxAttachmentBytes - 1, 1); // 边界内允许
            RemoteMessageStore.ValidateChunkSize(RemoteMessageStore.MaxAttachmentBytes, RemoteMessageStore.MaxAttachmentBytes - 1, 1);

            // 声明 size>0：累计超过声明大小仍抛原有异常。
            Assert.Throws<InvalidOperationException>(() => RemoteMessageStore.ValidateChunkSize(100, 90, 11));
            RemoteMessageStore.ValidateChunkSize(100, 90, 10);

            // 真实分块路径同样生效：声明 2 字节，写入 2 字节成功，第 3 字节被拒。
            var uploadId = store.BeginUpload("two.bin", 2);
            Assert.Equal(2L, store.AppendChunk(uploadId, new byte[] { 1, 2 }));
            Assert.Throws<InvalidOperationException>(() => store.AppendChunk(uploadId, new byte[] { 3 }));
            var msg = store.FinishUpload(uploadId, "学生A", senderId: "s-a");
            Assert.True(store.TryReadAttachment(msg.AttachmentId, 0, 16, out var data, out var total, out var name, "s-a"));
            Assert.Equal(2L, total);
            Assert.Equal(2, data.Length);
            Assert.Equal("two.bin", name);

            // 声明 size=0 的零字节上传仍可完成（不能被上限校验误伤）。
            var zeroId = store.BeginUpload("empty.bin", 0);
            var empty = store.FinishUpload(zeroId, "学生A", senderId: "s-a");
            Assert.Equal("empty.bin", empty.AttachmentName);
        }
        finally { Cleanup(root); }
    }

    [ClassPilotTest(Name = "v1.15 R14 裁剪：超出保留条数时旧消息附件被删除，保留项的附件仍在，.bak 保留裁剪前版本")]
    public static void R14裁剪删除旧附件()
    {
        var root = NewRoot("trim");
        var source = Path.Combine(Path.GetTempPath(), $"classpilot-v115-src-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(source, "attachment-body");
            var store = new RemoteMessageStore(root);
            store.SetHistoryLimit(20);

            var first = store.AddOutgoing("带附件的最早消息", source, toAll: true);
            var firstFile = Directory.EnumerateFiles(store.FilesDirectory, first.Id + "_*").FirstOrDefault();
            Assert.NotNull(firstFile);
            Assert.True(File.Exists(firstFile!), "刚添加时附件应存在");

            var kept = new List<long>();
            RemoteMessage? last = null;
            for (var i = 2; i <= 20; i++) kept.Add(store.AddOutgoing(i.ToString(), toAll: true).Id);
            // 第 21 条把第 1 条（带附件）顶掉
            last = store.AddOutgoing("带附件的最新消息", source, toAll: true);
            kept.Add(last.Id);
            var lastFile = Directory.EnumerateFiles(store.FilesDirectory, last.Id + "_*").FirstOrDefault();
            Assert.NotNull(lastFile);

            Assert.False(File.Exists(firstFile!), "被顶掉记录的附件应在锁外被删除");
            Assert.True(File.Exists(lastFile!), "仍保留记录的附件不应被误删");
            Assert.True(store.GetAfter(0, 500).Select(m => m.Id).SequenceEqual(kept), "应只剩最近 20 条");
            Assert.False(store.TryReadAttachment(first.AttachmentId, 0, 1024, out _, out _, out _), "被顶掉的附件不可再读");
            Assert.True(store.TryReadAttachment(last.AttachmentId, 0, 1024, out var data, out _, out _));
            Assert.Equal("attachment-body", Encoding.UTF8.GetString(data));

            // 重新加载仍一致
            var reloaded = new RemoteMessageStore(root);
            Assert.True(reloaded.GetAfter(0, 500).Select(m => m.Id).SequenceEqual(kept));
            Assert.True(File.Exists(lastFile!));
        }
        finally
        {
            try { File.Delete(source); } catch { /* ignore */ }
            Cleanup(root);
        }
    }

    [ClassPilotTest(Name = "v1.15 R15 Host/Origin/Content-Type 防护：本机与局域网/中继放行，跨站与公网 Host 拒绝，写操作要求 JSON")]
    public static void R15请求防护()
    {
        // Host：本机、回环、私有局域网 IPv4、IPv6 回环放行（含端口）
        Assert.True(RemoteRequestGuard.IsAllowedHost("127.0.0.1:17890"), "中继转发到主端的 Host 应放行");
        Assert.True(RemoteRequestGuard.IsAllowedHost("localhost:17890"));
        Assert.True(RemoteRequestGuard.IsAllowedHost("localhost"));
        Assert.True(RemoteRequestGuard.IsAllowedHost("192.168.1.20:17890"), "同 Wi-Fi 手机直连应放行");
        Assert.True(RemoteRequestGuard.IsAllowedHost("10.1.2.3:17890"));
        Assert.True(RemoteRequestGuard.IsAllowedHost("172.20.0.1:17890"));
        Assert.True(RemoteRequestGuard.IsAllowedHost("[::1]:17890"));
        Assert.True(RemoteRequestGuard.IsAllowedHost("192.168.1.20:17890", new[] { "192.168.1.20" }));
        // Host：DNS rebinding / 公网 / Tailscale / 畸形
        Assert.False(RemoteRequestGuard.IsAllowedHost("evil.example:17890"), "DNS rebinding 域名应拒绝");
        Assert.False(RemoteRequestGuard.IsAllowedHost("192.168.1.20.evil.example:17890"));
        Assert.False(RemoteRequestGuard.IsAllowedHost("localhost.evil.example:17890"));
        Assert.False(RemoteRequestGuard.IsAllowedHost("8.8.8.8:17890"), "公网 IP Host 应拒绝");
        Assert.False(RemoteRequestGuard.IsAllowedHost("100.64.1.2:17890"), "Tailscale 地址不作为受信 Host");
        Assert.False(RemoteRequestGuard.IsAllowedHost("169.254.1.2:17890"));
        Assert.False(RemoteRequestGuard.IsAllowedHost(""), "缺少 Host 应拒绝");
        Assert.False(RemoteRequestGuard.IsAllowedHost(null));
        Assert.False(RemoteRequestGuard.IsAllowedHost("192.168.1.20:abc"));
        Assert.False(RemoteRequestGuard.IsAllowedHost("user@192.168.1.20:17890"));
        Assert.False(RemoteRequestGuard.IsAllowedHost("192.168.1.20/path"));

        // Origin：无 Origin 放行（手机同源请求/中继转发）；同源放行；跨站/不同端口/null 拒绝
        Assert.True(RemoteRequestGuard.IsAllowedOrigin(null, "192.168.1.20:17890"));
        Assert.True(RemoteRequestGuard.IsAllowedOrigin("", "192.168.1.20:17890"));
        Assert.True(RemoteRequestGuard.IsAllowedOrigin("http://192.168.1.20:17890", "192.168.1.20:17890"), "手机同源 POST 应放行");
        Assert.True(RemoteRequestGuard.IsAllowedOrigin("http://127.0.0.1:17890", "127.0.0.1:17890"));
        Assert.True(RemoteRequestGuard.IsAllowedOrigin("http://localhost:17890", "localhost:17890"));
        Assert.False(RemoteRequestGuard.IsAllowedOrigin("http://evil.example", "192.168.1.20:17890"), "跨站 Origin 应拒绝");
        Assert.False(RemoteRequestGuard.IsAllowedOrigin("http://192.168.1.20:17891", "192.168.1.20:17890"), "不同端口不是同源");
        Assert.False(RemoteRequestGuard.IsAllowedOrigin("http://127.0.0.1:17890", "192.168.1.20:17890"), "不同主机的本机来源也拒绝");
        Assert.False(RemoteRequestGuard.IsAllowedOrigin("null", "192.168.1.20:17890"), "Origin: null 应拒绝");
        Assert.False(RemoteRequestGuard.IsAllowedOrigin("file://", "192.168.1.20:17890"));
        Assert.False(RemoteRequestGuard.IsAllowedOrigin("http://192.168.1.20:17890", ""), "Host 非法时 Origin 校验也不能通过");

        // Content-Type：写操作只接受 application/json（允许带 charset 参数，忽略大小写）
        Assert.True(RemoteRequestGuard.IsJsonContentType("application/json"));
        Assert.True(RemoteRequestGuard.IsJsonContentType("application/json; charset=utf-8"));
        Assert.True(RemoteRequestGuard.IsJsonContentType("APPLICATION/JSON;charset=UTF-8"));
        Assert.False(RemoteRequestGuard.IsJsonContentType("text/plain"));
        Assert.False(RemoteRequestGuard.IsJsonContentType("application/x-www-form-urlencoded"));
        Assert.False(RemoteRequestGuard.IsJsonContentType("multipart/form-data; boundary=x"));
        Assert.False(RemoteRequestGuard.IsJsonContentType(""));
        Assert.False(RemoteRequestGuard.IsJsonContentType(null));
    }

    [ClassPilotTest(Name = "v1.15 R16 历史裁剪：调小上限立即裁剪，增量游标可正常补齐后续消息")]
    public static void R16历史裁剪与增量补齐()
    {
        var root = NewRoot("history");
        try
        {
            var store = new RemoteMessageStore(root);
            store.SetHistoryLimit(50);
            for (var i = 1; i <= 10; i++) store.AddOutgoing("旧消息" + i, toAll: true);
            store.SetHistoryLimit(20); // 调小上限但没有超出条数：不应丢消息
            Assert.Equal(10, store.GetAfter(0, 200).Count);

            for (var i = 11; i <= 30; i++) store.AddOutgoing("消息" + i, toAll: true); // 共 30 条 → 只保留最近 20 条
            var batch = store.GetAfter(0, 200);
            Assert.Equal(20, batch.Count);
            Assert.Equal(11, batch[0].Id);
            Assert.Equal(30, batch[^1].Id);

            // 模拟远端/主端窗口：记录本地游标后继续增量拉取，新消息能正常补齐（不会因服务端裁剪而卡住）。
            var cursor = batch[^1].Id;
            var added = store.AddOutgoing("消息31", toAll: true);
            Assert.Equal(20, store.GetAfter(0, 200).Count); // 最早一条被顶掉，仍保留 20 条
            Assert.True(store.GetAfter(cursor, 200).Select(m => m.Id).SequenceEqual(new[] { added.Id }));

            // 上限调到更小时立即裁剪到新上限。
            store.SetHistoryLimit(20);
            Assert.Equal(20, store.HistoryLimit);
            Assert.Equal(20, store.GetAfter(0, 200).Count);
        }
        finally { Cleanup(root); }
    }

    [ClassPilotTest(Name = "v1.15.0 M1b 中继 agent-key：为空不追加 agent 参数，非空 Trim 后正确编码追加 &agent=")]
    public static void M1b接入密钥地址拼接()
    {
        // 空 key（或 null / 纯空白）：URL 与旧版完全一致，不追加 agent 参数（兼容未设置 agent-key 的中继）。
        Assert.Equal("wss://gy7.example/banji/ROOM2345/agent?secret=s3cr3t",
            RemoteRelayClient.BuildAgentUri("wss://gy7.example/banji/ROOM2345/agent", "secret", "s3cr3t", ""));
        Assert.Equal("wss://gy7.example/banji/ROOM2345/agent?secret=s3cr3t",
            RemoteRelayClient.BuildAgentUri("wss://gy7.example/banji/ROOM2345/agent", "secret", "s3cr3t", null));
        Assert.Equal("wss://gy7.example/banji/ROOM2345/agent?secret=s3cr3t",
            RemoteRelayClient.BuildAgentUri("wss://gy7.example/banji/ROOM2345/agent", "secret", "s3cr3t", "   "));
        Assert.False(RemoteRelayClient.BuildAgentUri("wss://gy7.example/banji/ROOM2345/agent", "secret", "s3cr3t", "  ").Contains("agent="),
            "空 agent-key 不应出现 agent= 参数");

        // 非空 key：Trim 后以 &agent=<Uri.EscapeDataString> 追加；房间模式（secret）与旧版单教室（token）都携带。
        const string key = "  k3y with+space/中文=?&  ";
        var encoded = Uri.EscapeDataString(key.Trim());
        Assert.Equal("k3y%20with%2Bspace%2F%E4%B8%AD%E6%96%87%3D%3F%26", encoded); // 确认转义：空格/+///中文/=/?/& 都被编码
        Assert.Equal("wss://gy7.example/banji/ROOM2345/agent?secret=s3cr3t&agent=" + encoded,
            RemoteRelayClient.BuildAgentUri("wss://gy7.example/banji/ROOM2345/agent", "secret", "s3cr3t", key));
        Assert.Equal("wss://gy7.example/banji/agent?token=legacy-token&agent=AbC123",
            RemoteRelayClient.BuildAgentUri("wss://gy7.example/banji/agent", "token", "legacy-token", "AbC123"),
            "旧版单教室模式同样追加 agent 参数");
        // 凭证本身也会编码；URL 已有查询串时用 & 连接；credentialParam 为空时回退 token。
        Assert.Equal("wss://gy7.example/banji/agent?x=1&token=a%20b&agent=K",
            RemoteRelayClient.BuildAgentUri("wss://gy7.example/banji/agent?x=1", "", "a b", "K"));
        // 64 位十六进制随机密钥原样保留（无需转义）。
        var hexKey = new string('a', 63) + 'f';
        Assert.Equal("wss://h/r/agent?secret=s&agent=" + hexKey,
            RemoteRelayClient.BuildAgentUri("wss://h/r/agent", "secret", "s", hexKey));
    }

    [ClassPilotTest(Name = "v1.15.0 M1b 设置：RemoteRelayAgentKey 默认空字符串，Normalize 去除首尾空白，null 变空串")]
    public static void M1b接入密钥设置默认值与规范化()
    {
        var s = new ClassPilot.Core.Settings.AppSettings();
        Assert.Equal("", s.RemoteRelayAgentKey, "默认应为空字符串（不携带 agent 参数）");
        // 其余中继字段默认值不受影响。
        Assert.Equal("", s.RemoteRelayToken);
        Assert.Equal("", s.RemoteRelayRoom);
        Assert.Equal("", s.RemoteRelaySecret);
        Assert.False(s.RemoteRelayEnabled);

        s.RemoteRelayAgentKey = "  abcDEF0123  ";
        s.Normalize();
        Assert.Equal("abcDEF0123", s.RemoteRelayAgentKey, "Normalize 应 Trim 首尾空白");

        s.RemoteRelayAgentKey = "   ";
        s.Normalize();
        Assert.Equal("", s.RemoteRelayAgentKey, "纯空白应规范化为空串");

        s.RemoteRelayAgentKey = null!;
        s.Normalize();
        Assert.Equal("", s.RemoteRelayAgentKey, "null 应规范化为空串");

        // JSON 往返：字段名 remoteRelayAgentKey 能被持久化/还原（设置文件保存依赖 System.Text.Json）。
        s.RemoteRelayAgentKey = "roundTripKey-123";
        var json = JsonSerializer.Serialize(s, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.True(json.Contains("\"remoteRelayAgentKey\":\"roundTripKey-123\""), "设置 JSON 应包含 remoteRelayAgentKey");
        var back = JsonSerializer.Deserialize<ClassPilot.Core.Settings.AppSettings>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(back);
        Assert.Equal("roundTripKey-123", back!.RemoteRelayAgentKey);
    }
}
