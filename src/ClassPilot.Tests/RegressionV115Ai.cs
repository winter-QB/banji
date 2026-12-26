using System.Reflection;
using System.Text;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Ai;
using ClassPilot.Core.Settings;

namespace ClassPilot.Tests;

/// <summary>
/// v1.15 AI 修复项（I1–I7、I9–I11）的纯逻辑回归测试。
/// 不下载真实模型、不调用真实 API；DPAPI 用例只在本机 Windows 上运行（项目本身即 net8.0-windows）。
/// </summary>
public static class RegressionV115Ai
{
    // =========================================================================
    // I1：下载校验纯函数（大小 / GGUF 魔数 / 残留清理）
    // =========================================================================

    [ClassPilotTest]
    public static void V115下载校验_服务器总长必须精确一致()
    {
        var min = AiModelCatalog.MinGgufSizeBytes;
        Assert.True(AiModelCatalog.ValidateDownloadedSize(min, min, 0, out _), "恰好 10 MiB 且与服务器总长一致应通过");
        Assert.True(AiModelCatalog.ValidateDownloadedSize(min + 100, min + 100, 0, out _), "与服务器总长一致应通过");

        Assert.False(AiModelCatalog.ValidateDownloadedSize(min, min + 1, 0, out var shortMsg),
            "比服务器声明少 1 字节也必须判为不完整");
        Assert.True(shortMsg.Contains("不一致"), "大小不一致应给出中文原因，实际：" + shortMsg);
        Assert.False(AiModelCatalog.ValidateDownloadedSize(min + 1, min, 0, out _), "比服务器声明多 1 字节也不通过");

        Assert.False(AiModelCatalog.ValidateDownloadedSize(min - 1, min - 1, 0, out var tinyMsg),
            "不足 10 MiB 即使和服务器总长一致也不通过");
        Assert.True(tinyMsg.Contains("太小"));
    }

    [ClassPilotTest]
    public static void V115下载校验_只有近似体积时按容差比较()
    {
        var min = AiModelCatalog.MinGgufSizeBytes;
        const long option = 491_389_000;
        var tolerance = AiModelCatalog.GetSizeTolerance(option);
        Assert.True(tolerance >= AiModelCatalog.SizeToleranceBytes, "容差至少 1 MiB");
        Assert.True(AiModelCatalog.ValidateDownloadedSize(option, 0, option, out _), "精确等于近似体积应通过");
        Assert.True(AiModelCatalog.ValidateDownloadedSize(option + tolerance, 0, option, out _), "容差边界内（偏大）应通过");
        Assert.True(AiModelCatalog.ValidateDownloadedSize(option - tolerance, 0, option, out _), "容差边界内（偏小）应通过");
        Assert.False(AiModelCatalog.ValidateDownloadedSize(option + tolerance + 1, 0, option, out var overMsg),
            "超出容差（偏大）不通过");
        Assert.False(AiModelCatalog.ValidateDownloadedSize(option - tolerance - 1, 0, option, out var underMsg),
            "超出容差（偏小）不通过");
        Assert.True(overMsg.Length > 0 && underMsg.Length > 0);

        // 服务器总长存在时不看近似体积，直接精确比较
        Assert.False(AiModelCatalog.ValidateDownloadedSize(option + 1, option, option, out _), "服务器总长优先");

        // 没有服务器总长也没有选项体积：只要求达到最小体积
        Assert.True(AiModelCatalog.ValidateDownloadedSize(min, 0, 0, out _));
        Assert.False(AiModelCatalog.ValidateDownloadedSize(min - 1, 0, 0, out _));
        Assert.Equal(0L, AiModelCatalog.GetSizeTolerance(0));
    }

    [ClassPilotTest]
    public static void V115下载校验_GGUF魔数前四字节必须是GGUF()
    {
        Assert.True(AiModelCatalog.HasGgufMagic(new byte[] { (byte)'G', (byte)'G', (byte)'U', (byte)'F', 3, 0, 0, 0 }));
        Assert.False(AiModelCatalog.HasGgufMagic(new byte[] { (byte)'G', (byte)'G', (byte)'M', (byte)'L' }), "GGML 不是 GGUF");
        Assert.False(AiModelCatalog.HasGgufMagic(new byte[] { (byte)'G', (byte)'G', (byte)'U' }), "不足 4 字节不通过");
        Assert.False(AiModelCatalog.HasGgufMagic(ReadOnlySpan<byte>.Empty));
        Assert.False(AiModelCatalog.HasGgufMagic(new byte[] { (byte)'<', (byte)'h', (byte)'t', (byte)'m' }), "HTML 错误页不通过");

        var dir = NewTempDir("gguf-magic");
        try
        {
            var good = Path.Combine(dir, "good.gguf");
            File.WriteAllBytes(good, new byte[] { (byte)'G', (byte)'G', (byte)'U', (byte)'F', 1, 2, 3, 4 });
            Assert.True(AiModelCatalog.HasGgufMagic(good));

            var bad = Path.Combine(dir, "bad.gguf");
            File.WriteAllBytes(bad, Encoding.UTF8.GetBytes("<html>404</html>"));
            Assert.False(AiModelCatalog.HasGgufMagic(bad));

            var shortFile = Path.Combine(dir, "short.gguf");
            File.WriteAllBytes(shortFile, new byte[] { (byte)'G', (byte)'G' });
            Assert.False(AiModelCatalog.HasGgufMagic(shortFile), "读不满 4 字节不通过");

            Assert.False(AiModelCatalog.HasGgufMagic(Path.Combine(dir, "missing.gguf")), "文件不存在不通过");
            Assert.False(AiModelCatalog.HasGgufMagic((string?)null));
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [ClassPilotTest]
    public static void V115下载校验_残留part按时间清理且不碰成品模型()
    {
        var dir = NewTempDir("part-cleanup");
        try
        {
            var oldPart = Path.Combine(dir, "old.gguf.part");
            var freshPart = Path.Combine(dir, "fresh.gguf.part");
            var model = Path.Combine(dir, "done.gguf");
            var otherPartInSub = Path.Combine(dir, "sub", "nested.gguf.part");
            Directory.CreateDirectory(Path.GetDirectoryName(otherPartInSub)!);
            File.WriteAllText(oldPart, "old");
            File.WriteAllText(freshPart, "fresh");
            File.WriteAllText(model, "model");
            File.WriteAllText(otherPartInSub, "nested");

            var now = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(oldPart, now.AddHours(-73));
            File.SetLastWriteTimeUtc(freshPart, now.AddHours(-1));
            File.SetLastWriteTimeUtc(model, now.AddDays(-100));
            File.SetLastWriteTimeUtc(otherPartInSub, now.AddDays(-100));

            var deleted = AiModelCatalog.CleanupStaleParts(dir, TimeSpan.FromHours(72), now);
            Assert.Equal(1, deleted);
            Assert.False(File.Exists(oldPart), "超过 72 小时的 .part 应被清理");
            Assert.True(File.Exists(freshPart), "72 小时内的 .part 应保留用于续传");
            Assert.True(File.Exists(model), "成品 .gguf 不能被清理");
            Assert.True(File.Exists(otherPartInSub), "只清理模型目录顶层的 .part，不递归");

            // maxAge=0：手动“清理残留”清理全部顶层 .part
            var all = AiModelCatalog.CleanupStaleParts(dir, TimeSpan.Zero, now);
            Assert.Equal(1, all);
            Assert.False(File.Exists(freshPart));
            Assert.True(File.Exists(model));

            // 目录不存在/空参数安全返回 0
            Assert.Equal(0, AiModelCatalog.CleanupStaleParts(Path.Combine(dir, "nope"), TimeSpan.Zero, now));
            Assert.Equal(0, AiModelCatalog.CleanupStaleParts(null, TimeSpan.Zero, now));
            Assert.Equal(0, AiModelCatalog.CleanupStaleParts(dir, TimeSpan.Zero, now));
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    // =========================================================================
    // 测试辅助
    // =========================================================================

    // =========================================================================
    // I4：AI 指令护栏
    // =========================================================================

    private static AiCommandPlan Guard(string action, string text, Dictionary<string, string>? args = null)
    {
        var method = typeof(AiCommandService).GetMethod("ApplyGuardrails", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method, "找不到 AiCommandService.ApplyGuardrails");
        var plan = new AiCommandPlan { Action = action, Args = args ?? new Dictionary<string, string>(), Reply = "" };
        return (AiCommandPlan)method!.Invoke(null, new object[] { plan, text })!;
    }

    [ClassPilotTest]
    public static void V115指令护栏_仅凭今日不再触发收尾()
    {
        // “今日/今天”单独出现不能触发 open_endday（避免“今天有什么课”误开今日收尾）
        Assert.Equal("unknown", Guard("open_endday", "今天有什么课").Action);
        Assert.Equal("unknown", Guard("open_endday", "今天是星期几").Action);
        Assert.Equal("unknown", Guard("unknown", "今天天气怎么样").Action);
        // 明确收尾/放学意图仍可触发
        Assert.Equal("open_endday", Guard("open_endday", "打开今日收尾").Action);
        Assert.Equal("open_endday", Guard("open_endday", "放学了，收尾一下").Action);
        Assert.Equal("open_endday", Guard("unknown", "今日收尾").Action);
        Assert.Equal("open_endday", Guard("unknown", "放学啦").Action);
    }

    [ClassPilotTest]
    public static void V115指令护栏_提醒我值日不再误触发桌面通知()
    {
        // “提醒我值日”只是提醒自己，不是发桌面气泡通知
        var misled = Guard("show_notice", "提醒我值日");
        Assert.Equal("unknown", misled.Action, "‘提醒我值日’不应被识别成 show_notice");
        Assert.Equal(0, misled.Args.Count);
        Assert.Equal("unknown", Guard("show_notice", "提醒我明天带课本").Action);
        Assert.Equal("unknown", Guard("show_notice", "记得提醒我交作业").Action);

        // 明确通知/带冒号的提醒/提醒大家/发通知 才放行
        Assert.Equal("show_notice", Guard("show_notice", "提醒大家交作业", new() { ["message"] = "交作业" }).Action);
        Assert.Equal("show_notice", Guard("show_notice", "通知：明天考试", new() { ["message"] = "明天考试" }).Action);
        Assert.Equal("show_notice", Guard("show_notice", "提醒: 带课本", new() { ["message"] = "带课本" }).Action);
        Assert.Equal("show_notice", Guard("show_notice", "发通知说下午放假", new() { ["message"] = "下午放假" }).Action);
        Assert.Equal("show_notice", Guard("unknown", "通知：明天考试").Action);
    }

    [ClassPilotTest]
    public static void V115指令护栏_开始计时原话兜底支持正计时与半小时()
    {
        // 模型输出 unknown 时的原话兜底
        var half = Guard("unknown", "开始半小时倒计时");
        Assert.Equal("start_timer", half.Action);
        Assert.Equal("30", half.Args.GetValueOrDefault("minutes"));
        Assert.False(half.Args.ContainsKey("seconds"));

        var oneHalf = Guard("unknown", "开始一个半小时倒计时");
        Assert.Equal("start_timer", oneHalf.Action);
        Assert.Equal("90", oneHalf.Args.GetValueOrDefault("minutes"));

        var digitHalf = Guard("unknown", "开始1个半小时倒计时");
        Assert.Equal("90", digitHalf.Args.GetValueOrDefault("minutes"));

        var hours = Guard("unknown", "开始2小时倒计时");
        Assert.Equal("start_timer", hours.Action);
        Assert.Equal("120", hours.Args.GetValueOrDefault("minutes"));

        var seconds = Guard("unknown", "开始30秒倒计时");
        Assert.Equal("start_timer", seconds.Action);
        Assert.Equal("30", seconds.Args.GetValueOrDefault("seconds"));
        Assert.False(seconds.Args.ContainsKey("minutes"), "只有秒时不应写入分钟");
        Assert.True(seconds.Summary.Contains("30 秒"), "摘要应显示秒数：" + seconds.Summary);

        var mixed = Guard("unknown", "开始1分30秒倒计时");
        Assert.Equal("start_timer", mixed.Action);
        Assert.Equal("1", mixed.Args.GetValueOrDefault("minutes"));
        Assert.Equal("30", mixed.Args.GetValueOrDefault("seconds"));
        Assert.Equal("开始 1 分 30 秒倒计时", mixed.Summary);

        var stopwatch = Guard("unknown", "开始正计时");
        Assert.Equal("start_timer", stopwatch.Action);
        Assert.Equal("stopwatch", stopwatch.Args.GetValueOrDefault("kind"));
        Assert.Equal("开始正计时", stopwatch.Summary);

        var startVerb = Guard("unknown", "启动10分钟倒计时");
        Assert.Equal("start_timer", startVerb.Action);
        Assert.Equal("10", startVerb.Args.GetValueOrDefault("minutes"));
        Assert.Equal("开始 10 分钟倒计时", startVerb.Summary);

        // 原话数字优先于模型给的参数
        var overrideArgs = new Dictionary<string, string> { ["kind"] = "countdown", ["minutes"] = "5" };
        var overridden = Guard("start_timer", "开始半小时倒计时", overrideArgs);
        Assert.Equal("30", overridden.Args.GetValueOrDefault("minutes"));

        // 取消/停止类原话不能被兜底成“开始计时”：带“取消…计时”的落到 cancel_timer，其余保持 unknown
        Assert.Equal("cancel_timer", Guard("unknown", "取消5分钟倒计时").Action);
        Assert.Equal("unknown", Guard("unknown", "停止半小时计时").Action, "停止类原话不能被兜底成开始计时");
        Assert.Equal("unknown", Guard("unknown", "我今天有点累").Action);
    }

    [ClassPilotTest]
    public static void V115指令护栏_积分变化量防溢出并限制在正负1000()
    {
        var add = Guard("unknown", "给张三加10分");
        Assert.Equal("change_points", add.Action);
        Assert.Equal("张三", add.Args.GetValueOrDefault("student"));
        Assert.Equal("10", add.Args.GetValueOrDefault("delta"));
        Assert.Equal("给 张三 加 10 分", add.Summary);

        var sub = Guard("unknown", "给张三扣5000分");
        Assert.Equal("change_points", sub.Action);
        Assert.Equal("-1000", sub.Args.GetValueOrDefault("delta"), "超出 ±1000 的扣分应夹到 -1000");
        Assert.Equal("给 张三 扣 1000 分", sub.Summary);

        // 超长数字（超出 long 范围）不能抛 OverflowException，按符号夹到 ±1000
        var hugeAdd = Guard("unknown", "给李四加999999999999999999999999分");
        Assert.Equal("change_points", hugeAdd.Action);
        Assert.Equal("1000", hugeAdd.Args.GetValueOrDefault("delta"));
        var hugeSub = Guard("unknown", "给李四减999999999999999999999999分");
        Assert.Equal("change_points", hugeSub.Action);
        Assert.Equal("-1000", hugeSub.Args.GetValueOrDefault("delta"));

        // 模型自己给的超大/极值 delta 也要归一化，且摘要中 Math.Abs 不溢出
        var modelHuge = Guard("change_points", "给张三加分",
            new Dictionary<string, string> { ["student"] = "张三", ["delta"] = "999999999999999999999" });
        Assert.Equal("change_points", modelHuge.Action);
        Assert.Equal("1000", modelHuge.Args.GetValueOrDefault("delta"));
        Assert.Equal("给 张三 加 1000 分", modelHuge.Summary);

        var modelMin = Guard("change_points", "给张三加分",
            new Dictionary<string, string> { ["student"] = "张三", ["delta"] = "-2147483648" });
        Assert.Equal("-1000", modelMin.Args.GetValueOrDefault("delta"));
        Assert.Equal("给 张三 扣 1000 分", modelMin.Summary);

        // 非数字的 delta：不抛异常，保留给执行阶段拒绝
        var invalid = Guard("change_points", "给张三加分",
            new Dictionary<string, string> { ["student"] = "张三", ["delta"] = "abc" });
        Assert.Equal("change_points", invalid.Action);
        Assert.Equal("abc", invalid.Args.GetValueOrDefault("delta"));
        Assert.True(invalid.Summary.Contains("张三"));
    }

    [ClassPilotTest]
    public static void V115指令护栏_改课节次限制在1到30()
    {
        var normal = Guard("set_course", "周三第2节改成数学",
            new Dictionary<string, string> { ["day"] = "wednesday", ["period"] = "2", ["course"] = "数学" });
        Assert.Equal("set_course", normal.Action);
        Assert.Equal("2", normal.Args.GetValueOrDefault("period"));
        Assert.Equal("wednesday", normal.Args.GetValueOrDefault("day"));
        Assert.True(normal.Summary.Contains("第 2 节") && normal.Summary.Contains("数学"), normal.Summary);

        // 上限 30 本身合法
        var upper = Guard("set_course", "周三第30节改成数学",
            new Dictionary<string, string> { ["day"] = "wednesday", ["period"] = "30", ["course"] = "数学" });
        Assert.Equal("set_course", upper.Action);
        Assert.Equal("30", upper.Args.GetValueOrDefault("period"));

        // 越界/零/负数/非数字：拒绝执行（不能静默改成第 30 节或第 1 节）
        foreach (var bad in new[] { "31", "99", "0", "-1", "abc", "" })
        {
            var rejected = Guard("set_course", "周三第31节改成数学",
                new Dictionary<string, string> { ["day"] = "wednesday", ["period"] = bad, ["course"] = "数学" });
            Assert.Equal("unknown", rejected.Action, $"period={bad} 应被拒绝");
            Assert.Equal(0, rejected.Args.Count, "拒绝后不应保留参数");
            Assert.Equal("暂时无法理解", rejected.Summary);
        }

        // 原话兜底同样受限：第 2 节可以，第 31 节拒绝
        var fromText = Guard("unknown", "周三第2节改成数学");
        Assert.Equal("set_course", fromText.Action);
        Assert.Equal("wednesday", fromText.Args.GetValueOrDefault("day"));
        Assert.Equal("2", fromText.Args.GetValueOrDefault("period"));
        Assert.Equal("数学", fromText.Args.GetValueOrDefault("course"));
        Assert.Equal("unknown", Guard("unknown", "周三第31节改成数学").Action);
    }

    [ClassPilotTest]
    public static void V115指令解析_ParsePlan处理合法非法与夹带JSON()
    {
        var good = AiCommandService.ParsePlan(
            "{\"action\":\"start_timer\",\"args\":{\"minutes\":10,\"kind\":\"countdown\"},\"reply\":\"好的\"}");
        Assert.Equal("start_timer", good.Action);
        Assert.Equal("10", good.Args.GetValueOrDefault("minutes"));
        Assert.Equal("countdown", good.Args.GetValueOrDefault("kind"));
        Assert.Equal("好的", good.Reply);
        Assert.Equal("开始 10 分钟倒计时", good.Summary);
        Assert.True(good.Known);

        var fenced = AiCommandService.ParsePlan("```json\n{\"action\":\"open_seat\",\"args\":{},\"reply\":\"打开座位表\"}\n```");
        Assert.Equal("open_seat", fenced.Action);
        Assert.Equal("打开座位表", fenced.Reply);
        Assert.Equal("打开座位表", fenced.Summary);

        var upper = AiCommandService.ParsePlan("{\"action\":\"SHOW_NOTICE\",\"args\":{\"message\":\" 明天考试 \"},\"reply\":\"\"}");
        Assert.Equal("show_notice", upper.Action, "action 应统一转小写");
        Assert.Equal("明天考试", upper.Args.GetValueOrDefault("message"), "参数值应 trim");

        var noJson = AiCommandService.ParsePlan("我觉得应该打开座位表");
        Assert.Equal("unknown", noJson.Action);
        Assert.True(noJson.Reply.Contains("没有返回可执行的动作"), noJson.Reply);
        Assert.False(noJson.Known);

        var badJson = AiCommandService.ParsePlan("{\"action\": 坏 json}");
        Assert.Equal("unknown", badJson.Action);
        Assert.True(badJson.Reply.Contains("不是合法 JSON"), badJson.Reply);

        var empty = AiCommandService.ParsePlan(null);
        Assert.Equal("unknown", empty.Action);
        var empty2 = AiCommandService.ParsePlan("   ");
        Assert.Equal("unknown", empty2.Action);

        // 数值型参数（非字符串）也要转成字符串保存
        var numeric = AiCommandService.ParsePlan("{\"action\":\"set_course\",\"args\":{\"day\":\"monday\",\"period\":3,\"course\":\"语文\"},\"reply\":\"\"}");
        Assert.Equal("3", numeric.Args.GetValueOrDefault("period"));
        Assert.Equal("set_course", numeric.Action);
    }

    // =========================================================================
    // I5：DeepSeek API 安全（Base URL / DPAPI / 脱敏 / 中文失败原因）
    // =========================================================================

    [ClassPilotTest]
    public static void V115接口安全_BaseUrl校验仅https或本机http()
    {
        Assert.True(AiApiSecurity.ValidateBaseUrl("https://api.deepseek.com/v1", out _));
        Assert.True(AiApiSecurity.ValidateBaseUrl("  https://api.deepseek.com/v1/  ", out _));
        Assert.True(AiApiSecurity.ValidateBaseUrl("http://localhost:11434/v1", out _), "http+localhost 应允许");
        Assert.True(AiApiSecurity.ValidateBaseUrl("http://127.0.0.1:8080/v1", out _), "http+127.0.0.1 应允许");
        Assert.True(AiApiSecurity.ValidateBaseUrl("http://[::1]:8080/v1", out _), "http+::1 应允许");

        var remoteHttp = "http://api.deepseek.com/v1";
        Assert.False(AiApiSecurity.ValidateBaseUrl(remoteHttp, out var msg1), "远程 http 必须拒绝");
        Assert.True(msg1.Contains("https"), "应提示改用 https，实际：" + msg1);
        Assert.False(AiApiSecurity.ValidateBaseUrl("http://192.168.1.10:8080/v1", out _), "局域网 http 也要拒绝");
        Assert.False(AiApiSecurity.ValidateBaseUrl("ftp://example.com/v1", out var msg2));
        Assert.True(msg2.Contains("http/https"), msg2);
        Assert.False(AiApiSecurity.ValidateBaseUrl("file:///C:/Windows/win.ini", out _));
        Assert.False(AiApiSecurity.ValidateBaseUrl("javascript:alert(1)", out _));
        Assert.False(AiApiSecurity.ValidateBaseUrl("", out _));
        Assert.False(AiApiSecurity.ValidateBaseUrl(null, out _));
        Assert.False(AiApiSecurity.ValidateBaseUrl("not a url", out _));
        Assert.False(AiApiSecurity.ValidateBaseUrl("https://user:pass@api.deepseek.com/v1", out var msg3),
            "不能把账号密码塞进 URL");
        Assert.True(msg3.Contains("用户名或密码"), msg3);
        Assert.False(AiApiSecurity.ValidateBaseUrl("https://api.deepseek.com/v1?x=1", out _));
        Assert.False(AiApiSecurity.ValidateBaseUrl("https://api.deepseek.com/v1#frag", out _));

        Assert.Equal("https://api.deepseek.com/v1/models",
            AiApiSecurity.BuildEndpoint("https://api.deepseek.com/v1/", "/models"));
        Assert.Equal("https://api.deepseek.com/v1/chat/completions",
            AiApiSecurity.BuildEndpoint("https://api.deepseek.com/v1", "chat/completions"));
        Assert.Equal("https://api.deepseek.com/v1", AiApiSecurity.NormalizeBaseUrl(" https://api.deepseek.com/v1/// "));
    }

    [ClassPilotTest]
    public static void V115接口安全_ApiKey用DPAPI加密且兼容旧明文()
    {
        Assert.Equal("", AiApiSecurity.ProtectApiKey(""));
        Assert.Equal("", AiApiSecurity.ProtectApiKey("   "));
        Assert.Equal("", AiApiSecurity.ProtectApiKey(null));
        Assert.Equal("", AiApiSecurity.UnprotectApiKey(""));
        Assert.Equal("", AiApiSecurity.UnprotectApiKey(null));

        // 旧版明文：读取时原样兼容（不因为还没迁移就读不到）
        Assert.Equal("sk-legacy-plaintext-key", AiApiSecurity.UnprotectApiKey("sk-legacy-plaintext-key"));
        Assert.True(AiApiSecurity.HasUsableApiKey("sk-legacy-plaintext-key"));
        Assert.False(AiApiSecurity.IsProtected("sk-legacy-plaintext-key"));
        Assert.False(AiApiSecurity.HasUsableApiKey(""));
        Assert.False(AiApiSecurity.HasUsableApiKey(null));

        const string key = "sk-test-1234567890abcdef";
        var protectedValue = AiApiSecurity.ProtectApiKey(key);
        Assert.True(AiApiSecurity.IsProtected(protectedValue), "Windows 上应输出 dpapi:<base64>，实际：" + protectedValue);
        Assert.True(protectedValue.StartsWith("dpapi:", StringComparison.Ordinal));
        Assert.False(protectedValue.Contains(key, StringComparison.Ordinal), "密文里不应出现 Key 明文");
        Assert.Equal(key, AiApiSecurity.UnprotectApiKey(protectedValue), "DPAPI 解密应还原原 Key");
        Assert.True(AiApiSecurity.HasUsableApiKey(protectedValue));
        Assert.Equal(protectedValue, AiApiSecurity.ProtectApiKey(protectedValue), "已是密文时不应二次加密");

        // 两次加密的密文可以不同（DPAPI 每次随机盐），但都能解回同一个 Key
        var protectedAgain = AiApiSecurity.ProtectApiKey(key);
        Assert.Equal(key, AiApiSecurity.UnprotectApiKey(protectedAgain));
        Assert.Equal("", AiApiSecurity.UnprotectApiKey("dpapi:" + Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5 })));

        // 非法 Base64 / 被篡改的密文：返回空串、不抛异常、不把密文写进返回值
        Assert.Equal("", AiApiSecurity.UnprotectApiKey("dpapi:not-base64!!!"));
        Assert.Equal("", AiApiSecurity.UnprotectApiKey(protectedValue[..^4] + "AAAA"));
        Assert.False(AiApiSecurity.HasUsableApiKey("dpapi:AAAA"));
    }

    [ClassPilotTest]
    public static void V115接口安全_日志脱敏与HTTP失败中文原因()
    {
        const string secret = "sk-test-secret-xyz987";
        var text = "Authorization: Bearer sk-abcdef123456 failed; api_key=sk-test-secret-xyz987; raw=" + secret;
        var redacted = AiApiSecurity.RedactSecret(text, secret);
        Assert.False(redacted.Contains(secret), "脱敏后不应包含 Key 原文：" + redacted);
        Assert.False(redacted.Contains("sk-abcdef123456"), "sk- 形式的 Key 也要遮住：" + redacted);
        Assert.True(redacted.Contains("***"), redacted);
        Assert.Equal("", AiApiSecurity.RedactSecret(null, secret));
        Assert.Equal("", AiApiSecurity.RedactSecret("", null));

        var longText = new string('x', 500);
        Assert.True(AiApiSecurity.RedactSecret(longText, null).Length <= 301, "日志片段最长 300 字 + 省略号");

        var body401 = "{\"error\":{\"message\":\"Authentication Fails, Your api key: sk-abcdef123456 is invalid\"}}";
        var reason401 = AiApiSecurity.DescribeHttpFailure(System.Net.HttpStatusCode.Unauthorized, body401);
        Assert.True(reason401.Contains("401") && reason401.Contains("API Key"), reason401);
        Assert.False(reason401.Contains("sk-abcdef123456"), "服务端说明里的 Key 片段也要脱敏：" + reason401);

        Assert.True(AiApiSecurity.DescribeHttpFailure(System.Net.HttpStatusCode.PaymentRequired, null).Contains("余额不足"));
        Assert.True(AiApiSecurity.DescribeHttpFailure(System.Net.HttpStatusCode.NotFound, null).Contains("模型名"));
        Assert.True(AiApiSecurity.DescribeHttpFailure(System.Net.HttpStatusCode.TooManyRequests, null).Contains("频繁"));
        Assert.True(AiApiSecurity.DescribeHttpFailure(System.Net.HttpStatusCode.InternalServerError, null).Contains("暂时不可用"));
        Assert.True(AiApiSecurity.DescribeHttpFailure(System.Net.HttpStatusCode.ServiceUnavailable, null).Contains("503"));
        Assert.True(AiApiSecurity.DescribeHttpFailure((System.Net.HttpStatusCode)418, null).Contains("418"));

        var htmlReason = AiApiSecurity.DescribeHttpFailure(System.Net.HttpStatusCode.BadGateway, "<html><body>502 Bad Gateway</body></html>");
        Assert.False(htmlReason.Contains("<html"), "非 JSON 错误页不应原样透传：" + htmlReason);

        Assert.Equal("bad request", AiApiSecurity.ExtractApiErrorMessage("{\"error\":\"bad request\"}"));
        Assert.Equal("quota exceeded", AiApiSecurity.ExtractApiErrorMessage("{\"error\":{\"message\":\"quota exceeded\"}}"));
        Assert.Equal("oops", AiApiSecurity.ExtractApiErrorMessage("{\"message\":\"oops\"}"));
        Assert.Equal("", AiApiSecurity.ExtractApiErrorMessage("<html>oops</html>"));
        Assert.Equal("", AiApiSecurity.ExtractApiErrorMessage(null));
    }

    [ClassPilotTest]
    public static void V115接口安全_测试连接对非法参数立即失败且不联网()
    {
        // 这些用例都在发请求之前就返回，不会触网、不会调用真实 DeepSeek API
        var badUrl = AiApiSecurity.TestConnectionAsync("http://api.deepseek.com/v1", "deepseek-chat", "sk-x").GetAwaiter().GetResult();
        Assert.False(badUrl.Success);
        Assert.True(badUrl.Message.Contains("https"), badUrl.Message);

        var noKey = AiApiSecurity.TestConnectionAsync("https://api.deepseek.com/v1", "deepseek-chat", "").GetAwaiter().GetResult();
        Assert.False(noKey.Success);
        Assert.True(noKey.Message.Contains("API Key"), noKey.Message);

        var badScheme = AiApiSecurity.TestConnectionAsync("ftp://example.com", "m", "k").GetAwaiter().GetResult();
        Assert.False(badScheme.Success);

        var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var canceledResult = AiApiSecurity.TestConnectionAsync("ftp://example.com", "m", "k", canceled.Token)
            .GetAwaiter().GetResult();
        Assert.False(canceledResult.Success);
    }

    // =========================================================================
    // I6：聊天取消语义与聊天历史策略
    // =========================================================================

    [ClassPilotTest]
    public static void V115聊天取消_未加载模型或已取消令牌时服务直接返回null()
    {
        using var service = new AiService(new FakeSettingsService());
        var msgs = new List<AiChatMessage> { new() { Role = AiChatRole.User, Content = "你好" } };

        // 未加载模型：即使令牌已取消也直接返回 null（不进入推理、不抛异常）
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var reply = service.GenerateChatReplyAsync(msgs, null, canceled.Token).GetAwaiter().GetResult();
        Assert.Null(reply);

        // 空历史：先于一切返回 null
        Assert.Null(service.GenerateChatReplyAsync(Array.Empty<AiChatMessage>(), null, CancellationToken.None)
            .GetAwaiter().GetResult());
        Assert.Null(service.GenerateRawAsync("sys", "user", 32, 0.1, canceled.Token).GetAwaiter().GetResult());
    }

    [ClassPilotTest]
    public static void V115聊天取消_服务层取消向上抛出而聊天窗口保留停止分支()
    {
        var serviceSource = File.ReadAllText(FindSourceFile("Core", "Ai", "AiService.cs")!);
        var cancelLog = serviceSource.IndexOf("AI 生成已被取消", StringComparison.Ordinal);
        Assert.True(cancelLog >= 0, "找不到聊天取消日志");
        var cancelCatch = serviceSource.Substring(cancelLog, Math.Min(500, serviceSource.Length - cancelLog));
        Assert.True(cancelCatch.Contains("throw;"), "GenerateChatReplyAsync 的取消 catch 必须重新抛出 OCE");
        Assert.False(cancelCatch.Contains("return AiTextSanitizer.IsUsableReply(partial)"), "取消时不应把部分文本当正常结果返回");

        // ChatWindow：未加载提示必须发生在把 user 消息写入历史之前；并保留“已停止生成”分支与历史占位
        var chatSource = File.ReadAllText(FindSourceFile("Views", "ChatWindow.xaml.cs")!);
        var sendStart = chatSource.IndexOf("private async void SendAsync()", StringComparison.Ordinal);
        Assert.True(sendStart >= 0, "找不到 ChatWindow.SendAsync");
        var sendEnd = chatSource.IndexOf("private ChatMessageVm AddMessage", sendStart, StringComparison.Ordinal);
        var send = chatSource[sendStart..sendEnd];
        var notLoaded = send.IndexOf("if (!_ai.IsModelLoaded)", StringComparison.Ordinal);
        var addUser = send.IndexOf("_history.Add(new AiChatMessage { Role = AiChatRole.User, Content = text });", StringComparison.Ordinal);
        Assert.True(notLoaded >= 0 && addUser > notLoaded, "未加载模型的提示必须在 user 消息写入历史之前返回");
        Assert.True(send.Contains("catch (OperationCanceledException)"), "缺少取消分支");
        Assert.True(send.Contains("（已停止生成）"));
        Assert.True(send.Contains("_history.RemoveAt(_history.Count - 1)"), "生成前被卸载时应撤回刚写入的用户消息");
        Assert.True(send.Contains("（上一条回复生成失败）"), "异常时应补中性助手占位以保持角色交替");
    }

    // =========================================================================
    // I7：AiPromptBuilder 丢弃计数与极小预算
    // =========================================================================

    [ClassPilotTest]
    public static void V115提示词_丢弃计数包含所有被丢弃的较早消息()
    {
        var history = new List<AiChatMessage>();
        for (var i = 0; i < 20; i++)
        {
            history.Add(new AiChatMessage
            {
                Role = i % 2 == 0 ? AiChatRole.User : AiChatRole.Assistant,
                Content = $"历史第{i}条：这是一段用来测试截断计数的中文内容。"
            });
        }

        const int budget = 260;
        var prompt = AiPromptBuilder.BuildChatPrompt(history, budget, AiPromptBuilder.EstimateTokens, out var dropped);
        var present = 0;
        for (var i = 0; i < history.Count; i++)
        {
            if (prompt.Contains($"历史第{i}条：", StringComparison.Ordinal)) present++;
        }
        Assert.True(present >= 1 && present < history.Count, "应只保留最近若干条，实际保留 " + present);
        Assert.Equal(history.Count - present, dropped, "droppedMessages 必须等于所有被丢弃的较早消息数（不止 1 条）");
        Assert.True(prompt.Contains("历史第19条："), "最新消息必须保留");
        Assert.True(AiPromptBuilder.EstimateTokens(prompt) <= budget,
            $"prompt 超预算：{AiPromptBuilder.EstimateTokens(prompt)} > {budget}");

        // 中等预算：保留最新几条、丢弃最旧几条，计数仍等于 总数 − 实际出现条数
        var history2 = new List<AiChatMessage>();
        for (var i = 0; i < 12; i++)
        {
            history2.Add(new AiChatMessage
            {
                Role = i % 2 == 0 ? AiChatRole.User : AiChatRole.Assistant,
                Content = $"消息编号{i}：请帮我看看这一条课堂记录。"
            });
        }
        const int budget2 = 520;
        var prompt2 = AiPromptBuilder.BuildChatPrompt(history2, budget2, AiPromptBuilder.EstimateTokens, out var dropped2);
        var present2 = 0;
        for (var i = 0; i < history2.Count; i++)
        {
            if (prompt2.Contains($"消息编号{i}：", StringComparison.Ordinal)) present2++;
        }
        Assert.True(present2 >= 1 && present2 < history2.Count, "应只保留最近若干条，实际保留 " + present2);
        Assert.Equal(history2.Count - present2, dropped2, "droppedMessages 与未出现条数不一致");
        Assert.False(prompt2.Contains("消息编号0："), "最旧消息应被丢弃");
        Assert.True(AiPromptBuilder.EstimateTokens(prompt2) <= budget2);

        // 最新一条自身超长时被截断保留：它不算“被丢弃”
        var one = new List<AiChatMessage> { new() { Role = AiChatRole.User, Content = new string('学', 800) } };
        var promptOne = AiPromptBuilder.BuildChatPrompt(one, 300, AiPromptBuilder.EstimateTokens, out var droppedOne);
        Assert.Equal(0, droppedOne, "唯一一条只是截断时不应计入 dropped");
        Assert.True(promptOne.Contains('学') && promptOne.Contains('…'));
        Assert.True(AiPromptBuilder.EstimateTokens(promptOne) <= 300);

        // 极小预算连消息包装都放不下：最新一条也丢弃，计数等于总条数
        var two = new List<AiChatMessage>
        {
            new() { Role = AiChatRole.User, Content = "你好呀今天过得怎么样" },
            new() { Role = AiChatRole.User, Content = "再问一句很长很长的问题内容" }
        };
        var promptTiny = AiPromptBuilder.BuildChatPrompt(two, 16, AiPromptBuilder.EstimateTokens, out var droppedTiny);
        Assert.Equal(2, droppedTiny, "两条都没放进去时应计 2 条");
        Assert.True(AiPromptBuilder.EstimateTokens(promptTiny) <= 16);
    }

    [ClassPilotTest]
    public static void V115提示词_极小预算下prompt也不超过预算()
    {
        var history = new List<AiChatMessage>
        {
            new() { Role = AiChatRole.User, Content = "第一问：今天有什么课？" },
            new() { Role = AiChatRole.Assistant, Content = "第一答：今天有语文、数学和英语课。" },
            new() { Role = AiChatRole.User, Content = "第二问：请用三句话总结今天的重点内容。" }
        };
        var context = "【当前动态信息】\n今天是 2026年12月26日 星期六，单周，值日组：第 2 组。";

        foreach (var budget in new[] { 0, 1, 2, 3, 5, 8, 12, 16, 24, 32, 48, 64, 80, 100, 150, 200, 260, 400, 800 })
        {
            var prompt = AiPromptBuilder.BuildChatPrompt(history, budget, AiPromptBuilder.EstimateTokens, out var dropped, context);
            var tokens = AiPromptBuilder.EstimateTokens(prompt);
            Assert.True(tokens <= budget, $"budget={budget} 时 prompt 超预算：{tokens} > {budget}");
            Assert.True(prompt.Length == 0 || prompt.EndsWith(AiPromptBuilder.AssistantOpen, StringComparison.Ordinal),
                $"budget={budget} 时 prompt 结尾不是助手开头");
            Assert.True(dropped >= 0 && dropped <= history.Count, $"budget={budget} 时 dropped={dropped} 越界");
        }

        // 预算充足：完整保留人设、动态上下文和全部历史
        var full = AiPromptBuilder.BuildChatPrompt(history, 2048, AiPromptBuilder.EstimateTokens, out var droppedFull, context);
        Assert.Equal(0, droppedFull);
        Assert.True(full.Contains("你是「ClassPilot」"), "应保留完整 system 人设");
        Assert.True(full.Contains("【当前动态信息】"), "预算充足应保留动态上下文");
        Assert.True(full.Contains("第一问") && full.Contains("第二问"), "预算充足应保留全部对话");
        Assert.True(AiPromptBuilder.EstimateTokens(full) <= 2048);

        // 预算紧张时先丢动态上下文，再截断 system 人设，优先保住用户最新问题
        var hugeContext = "【当前动态信息】\n" + new string('值', 2000);
        var tight = AiPromptBuilder.BuildChatPrompt(history, 400, AiPromptBuilder.EstimateTokens, out _, hugeContext);
        Assert.False(tight.Contains("【当前动态信息】"), "预算紧张时应丢掉动态上下文");
        Assert.True(tight.Contains("ClassPilot"), "截断 system 后仍应保留开头的身份说明");
        Assert.True(tight.Contains("第二问"), "预算紧张时应优先保住用户最新问题");
        Assert.True(AiPromptBuilder.EstimateTokens(tight) <= 400);

        // 截断函数自身在小预算下也不能超预算（预算 1 时连省略号都放不下 → 空串）
        foreach (var b in new[] { 0, 1, 2, 3, 5, 10 })
        {
            var t = AiPromptBuilder.TruncateToTokenBudget(new string('数', 200), b);
            Assert.True(AiPromptBuilder.EstimateTokens(t) <= b, $"TruncateToTokenBudget 预算 {b} 超预算：{AiPromptBuilder.EstimateTokens(t)}");
        }
        Assert.Equal("", AiPromptBuilder.TruncateToTokenBudget(new string('数', 200), 1));
    }

    // =========================================================================
    // I9：小修（边界统一 / 设置同步写回 / 原生库重试与 DLL 目录恢复）
    // =========================================================================

    [ClassPilotTest]
    public static void V115边界_已下载与可加载统一使用大于等于10MiB()
    {
        Assert.Equal(10L * 1024 * 1024, AiModelCatalog.MinGgufSizeBytes);
        Assert.True(AiModelCatalog.HasMinimumGgufSize(AiModelCatalog.MinGgufSizeBytes), "恰好 10 MiB 算可加载（≥）");
        Assert.False(AiModelCatalog.HasMinimumGgufSize(AiModelCatalog.MinGgufSizeBytes - 1));
        Assert.True(AiModelCatalog.HasMinimumGgufSize(AiModelCatalog.MinGgufSizeBytes + 1));

        var dir = NewTempDir("size-boundary");
        try
        {
            var below = Path.Combine(dir, "below.gguf");
            var equal = Path.Combine(dir, "equal.gguf");
            var above = Path.Combine(dir, "above.gguf");
            using (var fs = File.Create(below)) fs.SetLength(AiModelCatalog.MinGgufSizeBytes - 1);
            using (var fs = File.Create(equal)) fs.SetLength(AiModelCatalog.MinGgufSizeBytes);
            using (var fs = File.Create(above)) fs.SetLength(AiModelCatalog.MinGgufSizeBytes + 1);

            Assert.False(AiModelCatalog.IsUsableModelFile(below));
            Assert.True(AiModelCatalog.IsUsableModelFile(equal), "恰好 10 MiB 应算已下载/可加载");
            Assert.True(AiModelCatalog.IsUsableModelFile(above));
            Assert.False(AiModelCatalog.IsUsableModelFile(Path.Combine(dir, "missing.gguf")));
            Assert.False(AiModelCatalog.IsUsableModelFile(null));

            Assert.False(AiModelCatalog.ValidateGgufFile(below, out var belowMsg));
            Assert.True(belowMsg.Contains("太小"), belowMsg);
            Assert.True(AiModelCatalog.ValidateGgufFile(equal, out var equalMsg),
                "恰好 10 MiB 应通过 ValidateGgufFile（与 IsModelDownloaded 的 ≥ 边界统一）：" + equalMsg);
            Assert.True(AiModelCatalog.ValidateGgufFile(above, out _));

            var wrongExt = Path.Combine(dir, "model.bin");
            using (var fs = File.Create(wrongExt)) fs.SetLength(AiModelCatalog.MinGgufSizeBytes);
            Assert.False(AiModelCatalog.ValidateGgufFile(wrongExt, out var extMsg));
            Assert.True(extMsg.Contains(".gguf"));
            Assert.False(AiModelCatalog.ValidateGgufFile(null, out _));
            Assert.False(AiModelCatalog.ValidateGgufFile("   ", out _));
            Assert.False(AiModelCatalog.ValidateGgufFile(Path.Combine(dir, "missing.gguf"), out _));
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    [ClassPilotTest]
    public static void V115设置_更新时同步写回并立即保存()
    {
        var settings = new FakeSettingsService();
        using var service = new AiService(settings);
        var before = settings.SaveCount; // 构造时迁移/清理可能已保存 0~1 次
        var method = typeof(AiService).GetMethod("UpdateSettingsSafe", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method, "找不到 AiService.UpdateSettingsSafe");
        method!.Invoke(service, new object[] { (Action<AppSettings>)(x => x.Ai.ModelName = "同步写回测试.gguf") });
        Assert.Equal("同步写回测试.gguf", settings.Current.Ai.ModelName,
            "UpdateSettingsSafe 应同步完成写回（不再只排进异步队列）");
        Assert.Equal(before + 1, settings.SaveCount, "写回后应立即调用 Settings.Save()");
    }

    [ClassPilotTest]
    public static void V115设置_启动时把旧版明文Key迁移为DPAPI密文()
    {
        var settings = new FakeSettingsService();
        settings.Current.Ai.ApiKey = "sk-legacy-migrate-123456";
        using var service = new AiService(settings);
        var stored = settings.Current.Ai.ApiKey;
        Assert.True(AiApiSecurity.IsProtected(stored), "启动后 settings 里的明文 Key 应迁移成 dpapi:<base64>，实际：" + stored);
        Assert.False(stored.Contains("sk-legacy-migrate-123456"));
        Assert.Equal("sk-legacy-migrate-123456", AiApiSecurity.UnprotectApiKey(stored), "迁移后应能解回原 Key");
        Assert.True(settings.SaveCount >= 1, "迁移后应立即落盘");
    }

    [ClassPilotTest]
    public static void V115原生库_失败可重试且加载后恢复Dll目录()
    {
        var path = FindSourceFile("Core", "Ai", "AiNativeLoader.cs");
        Assert.NotNull(path, "找不到 AiNativeLoader.cs");
        var source = File.ReadAllText(path!);
        Assert.False(source.Contains("if (_attempted) return _loaded;"), "首次失败不应永久缓存（旧实现）");
        Assert.True(source.Contains("if (_loaded) return true;"));
        Assert.True(source.Contains("public static void Reset()"), "应提供 Reset 供重试");
        Assert.True(source.Contains("Marshal.PtrToStringUni(previous)"), "SetDllDirectoryW 后应恢复原目录");
        Assert.True(source.Contains("SetDllDirectoryW(restore)"));
        Assert.True(source.Contains("internal static extern IntPtr SetDllDirectoryW(string? lpPathName)"));
        // Reset 可重复调用且不抛
        AiNativeLoader.Reset();
        AiNativeLoader.Reset();
    }

    // =========================================================================
    // I10：AI 日志隐私
    // =========================================================================

    [ClassPilotTest]
    public static void V115日志隐私_AI服务与指令服务不记录用户和模型文本()
    {
        var ai = File.ReadAllText(FindSourceFile("Core", "Ai", "AiService.cs")!);
        Assert.False(ai.Contains("TruncateForLog"), "旧的“截取前 300 字写日志”辅助应删除");
        Assert.False(ai.Contains("AI 动态上下文：\" +"), "动态上下文内容不应写日志");
        Assert.False(ai.Contains("string.Join(\" / \", lines)"), "生成台词内容不应写日志");
        Assert.False(ai.Contains("Log.Info(\"AI 开场白：\" + greeting)"), "开场白内容不应写日志");
        Assert.False(ai.Contains("Log.Info($\"AI 回复（"), "旧的带回复内容的日志格式应移除");
        Assert.False(ai.Contains("Log.Info($\"AI 原始生成（"), "旧的带原始生成内容的日志格式应移除");
        Assert.True(ai.Contains("（内容不写日志）"), "应明确标注日志不写内容");

        var cmd = File.ReadAllText(FindSourceFile("Core", "Ai", "AiCommandService.cs")!);
        // 指令服务日志只允许状态/原因/脱敏后的服务端说明；不允许把 user/system/模型输出直接拼进日志
        foreach (var forbidden in new[]
                 {
                     "Log.Info(user", "Log.Info(system", "Log.Info(raw", "Log.Info(text",
                     "Log.Warn(user", "Log.Warn(text", "+ user)", "+ system)"
                 })
            Assert.False(cmd.Contains(forbidden, StringComparison.Ordinal), "指令服务不应记录原文：" + forbidden);
        Assert.True(cmd.Contains("AiApiSecurity.RedactSecret"), "日志/错误信息应经过脱敏");

        var provider = File.ReadAllText(FindSourceFile("Views", "AiProviderWindow.xaml.cs")!);
        Assert.False(provider.Contains("Log.Info(ApiKeyBox") || provider.Contains("Log.Warn(ApiKeyBox"), "不应记录 Key 输入框");
        Assert.True(provider.Contains("AiApiSecurity.RedactSecret"), "测试连接异常显示前应脱敏");
    }

    // =========================================================================
    // I11：AiTextSanitizer / 模型选项 / 服务安全行为
    // =========================================================================

    [ClassPilotTest]
    public static void V115文本清洗_去标记控制字符与角色前缀()
    {
        Assert.Equal("", AiTextSanitizer.CleanReply(null));
        Assert.Equal("", AiTextSanitizer.CleanReply("   "));
        Assert.Equal("你好世界", AiTextSanitizer.CleanReply("你好<|im_start|>世界"));
        Assert.Equal("第一行\n\n第二行", AiTextSanitizer.CleanReply("第一行\r\n\r\n\r\n\r\n第二行"));
        Assert.Equal("无控制字符", AiTextSanitizer.CleanReply("无\u0001控制\u0002字符"));
        Assert.Equal("尾巴", AiTextSanitizer.CleanReply("<|im_end|>尾巴<|im_start|>"));
        Assert.Equal("你好呀", AiTextSanitizer.CleanAssistantText("assistant:\n你好呀<|im_end|>"));
        Assert.Equal("你好呀", AiTextSanitizer.CleanAssistantText("  assistant:  \n你好呀"));
        Assert.Equal("ClassPilot 是宠物", AiTextSanitizer.CleanAssistantText("ClassPilot 是宠物"),
            "只有完整前缀才当角色名前缀去掉");
        Assert.Equal("正文", AiTextSanitizer.CleanAssistantText("ClassPilot：\n正文"), "ClassPilot 中文冒号前缀应被去掉");
        Assert.Equal("正文", AiTextSanitizer.CleanAssistantText("ClassPilot:\n正文"));
        Assert.Equal("", AiTextSanitizer.CleanAssistantText("assistant:"));
    }

    [ClassPilotTest]
    public static void V115文本清洗_台词规范化与长度限制()
    {
        Assert.Equal("数学课别走神，我在看着你", AiTextSanitizer.NormalizeQuipLine("1. 数学课别走神，我在看着你"));
        Assert.Equal("下课啦，去接杯水吧！", AiTextSanitizer.NormalizeQuipLine("2、“下课啦，去接杯水吧！”"));
        Assert.Equal("记得喝水", AiTextSanitizer.NormalizeQuipLine("（3）记得喝水"));
        Assert.Equal("", AiTextSanitizer.NormalizeQuipLine("meaningless english line"), "纯英文不合格");
        Assert.Equal("", AiTextSanitizer.NormalizeQuipLine("好"), "少于 2 个字不合格");
        Assert.Equal("", AiTextSanitizer.NormalizeQuipLine(new string('长', 31)), "超过 maxChars 不合格");
        Assert.Equal("", AiTextSanitizer.NormalizeQuipLine("   "));
        Assert.Equal("", AiTextSanitizer.NormalizeQuipLine(null));

        var lines = AiTextSanitizer.ParseQuipLines("1. 上课要坐直 2. 记得喝水 3. 别熬夜", 5, 30);
        Assert.True(lines.Count >= 2, "单行内编号应能拆出多条");
        Assert.Equal(lines.Count, lines.Distinct().Count());
        Assert.True(lines.All(l => l.Length >= 2 && l.Length <= 30 && l.Any(c => c >= 0x4E00 && c <= 0x9FFF)));

        var many = AiTextSanitizer.ParseQuipLines(
            "第一条台词\n第一条台词\n第二条台词\n第三条台词\n第四条台词\n第五条台词\n第六条台词", 3);
        Assert.Equal(3, many.Count, "去重且最多取 maxLines 条");
        Assert.Equal(1, many.Count(x => x == "第一条台词"), "重复台词只出现一次");
        Assert.True(many.Contains("第二条台词") && many.Contains("第三条台词"));
        Assert.False(many.Contains("第四条台词"));
        Assert.Equal(0, AiTextSanitizer.ParseQuipLines(null, 5).Count);

        Assert.Equal("短句", AiTextSanitizer.LimitLength("短句", 10));
        Assert.Equal("", AiTextSanitizer.LimitLength(null, 10));
        var limited = AiTextSanitizer.LimitLength("一二三四五六七八九十", 5);
        Assert.Equal("一二三四五…", limited);
        Assert.True(limited.EndsWith('…') && limited.Length <= 6);

        Assert.True(AiTextSanitizer.IsUsableReply("好的"));
        Assert.False(AiTextSanitizer.IsUsableReply(""));
        Assert.False(AiTextSanitizer.IsUsableReply(null));
        Assert.False(AiTextSanitizer.IsUsableReply(" 啊 "), "仅 1 个字不算可用回复");
        Assert.False(AiTextSanitizer.IsUsableReply("   "));
    }

    [ClassPilotTest]
    public static void V115模型选项_三档配置与查找()
    {
        var options = AiModelCatalog.CreateOptions();
        Assert.Equal(3, options.Count);
        Assert.Equal(3, options.Select(o => o.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.True(options.All(o => o.Url.StartsWith("https://hf-mirror.com/", StringComparison.Ordinal)));
        Assert.True(options.All(o => o.FileName.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)));
        Assert.True(options.All(o => o.SizeBytes > AiModelCatalog.MinGgufSizeBytes));
        Assert.Equal(1, options.Count(o => o.Recommended));
        Assert.NotNull(AiModelCatalog.FindById(options, AiModelCatalog.DefaultModelId));
        Assert.NotNull(AiModelCatalog.FindById(options, "  QWEN2.5-3B "), "按 Id 查找应忽略大小写和首尾空白");
        Assert.Null(AiModelCatalog.FindById(options, "not-exist"));
        Assert.Null(AiModelCatalog.FindById(null, "qwen2.5-1.5b"));
        Assert.Null(AiModelCatalog.FindById(options, "   "));
        Assert.NotNull(AiModelCatalog.FindByFileName(options, @"C:\models\QWEN2.5-3B-INSTRUCT-Q4_K_M.GGUF"));
        Assert.Null(AiModelCatalog.FindByFileName(options, "other.gguf"));
        Assert.Null(AiModelCatalog.FindByFileName(null, "a.gguf"));
        Assert.Equal("469 MB", options[0].SizeText);
        Assert.Equal("未知", new AiModelOption().SizeText);
        Assert.Equal("已就绪", AiModelCatalog.StatusText(AiModelStatus.Ready));
        Assert.Equal("加载中…", AiModelCatalog.StatusText(AiModelStatus.Loading));
        Assert.Equal("加载失败", AiModelCatalog.StatusText(AiModelStatus.Failed));
        Assert.Equal("未安装", AiModelCatalog.StatusText(AiModelStatus.NotInstalled));
        Assert.Equal("已完成", AiModelCatalog.DownloadPhaseText(100, 100));
        Assert.Equal("下载中", AiModelCatalog.DownloadPhaseText(10, 100));
        Assert.Equal("下载中", AiModelCatalog.DownloadPhaseText(0, 0));
    }

    [ClassPilotTest]
    public static void V115服务安全_未加载模型时取消不抛且等待释放可完成()
    {
        var settings = new FakeSettingsService();
        using var service = new AiService(settings);
        Assert.Equal(AiModelStatus.NotInstalled, service.Status);
        Assert.False(service.IsModelLoaded);
        Assert.Equal(3, service.ModelOptions.Count);
        Assert.True(service.ModelDirectory.EndsWith("models", StringComparison.OrdinalIgnoreCase));
        // 用一个极大的时间阈值：只验证实例方法可调用，不会误删真实模型目录里可用于续传的 .part
        Assert.True(service.CleanupStaleParts(TimeSpan.FromDays(36500)) >= 0);

        var wait = service.WaitForWeightsReleaseAsync();
        Assert.True(wait.Wait(TimeSpan.FromSeconds(3)));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var reply = service.GenerateChatReplyAsync(
            new List<AiChatMessage> { new() { Role = AiChatRole.User, Content = "你好" } }, null, cts.Token)
            .GetAwaiter().GetResult();
        Assert.Null(reply);
        Assert.Null(service.TryGenerateQuipAsync("数学课").GetAwaiter().GetResult());
        Assert.Null(service.TryGenerateGreetingAsync().GetAwaiter().GetResult());

        Assert.False(service.DownloadModelAsync(null!).GetAwaiter().GetResult());
        var badOption = new AiModelOption { Id = "bad", Name = "坏模型", Url = "ftp://example.com/x.gguf", FileName = "x.gguf" };
        var badResult = service.DownloadModelWithResultAsync(badOption).GetAwaiter().GetResult();
        Assert.Equal(AiDownloadOutcome.Failed, badResult.Outcome);
        Assert.False(badResult.DownloadSucceeded);
        Assert.False(badResult.Loaded);
    }

    // =========================================================================
    // I2 / I3：权重释放链与“可等待卸载”
    // =========================================================================

    [ClassPilotTest]
    public static void V115权重释放_没有已加载模型时等待立即完成且不抛()
    {
        using var service = new AiService(new FakeSettingsService());
        var wait = service.WaitForWeightsReleaseAsync();
        Assert.True(wait.Wait(TimeSpan.FromSeconds(3)), "没有待释放权重时 WaitForWeightsReleaseAsync 应立即完成");

        // Unload 空模型后再等待也必须立即完成（UI 删除模型前会无条件走这条路径）
        service.Unload();
        var wait2 = service.WaitForWeightsReleaseAsync();
        Assert.True(wait2.Wait(TimeSpan.FromSeconds(3)));
    }

    [ClassPilotTest]
    public static void V115权重释放_加载路径不再直接Dispose旧权重而走统一释放链()
    {
        // 静态核对：LoadModelAsync 内不允许直接 old.Dispose()（必须经过 ReleaseWeights → 等生成锁后释放）
        var path = FindSourceFile("Core", "Ai", "AiService.cs");
        Assert.NotNull(path, "找不到 AiService.cs 源码");
        var source = File.ReadAllText(path!);
        Assert.False(source.Contains("old?.Dispose()"), "LoadModelAsync 不应直接 Dispose 旧权重");
        Assert.True(source.Contains("ReleaseWeights(old)"), "LoadModelAsync/Unload 应共用 ReleaseWeights");
        Assert.True(source.Contains("await _generateLock.WaitAsync()"), "后台释放必须等待生成锁");
        Assert.True(source.Contains("public async Task WaitForWeightsReleaseAsync()"), "缺少可等待的权重释放方法");
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();

        public event EventHandler? Changed;

        public int SaveCount { get; private set; }

        public void Update(Action<AppSettings> mutate)
        {
            mutate?.Invoke(Current);
            Current.Normalize();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Save() => SaveCount++;

        public void ResetToDefaults()
        {
            var fresh = new AppSettings();
            fresh.Normalize();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>从测试输出目录向上定位仓库源码文件（只读，用于“静态核对”类断言）。</summary>
    private static string? FindSourceFile(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(new[] { dir.FullName, "src", "ClassPilot" }.Concat(relativeParts).ToArray());
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string NewTempDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"classpilot-v115-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* ignore */ }
    }
}
