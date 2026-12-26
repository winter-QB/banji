using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;
using ClassPilot.Core.Seating;

namespace ClassPilot.Core.Ai;

public sealed class AiCommandPlan
{
    public string Action { get; init; } = "unknown";
    public Dictionary<string, string> Args { get; init; } = new();
    public string Reply { get; init; } = "";
    public string Summary { get; init; } = "";
    public string Raw { get; init; } = "";
    public bool Known => Action != "unknown";
}

/// <summary>
/// v1.10.0 的第一步 AI 深绑定：自然语言 → 受限 JSON 动作 → 预览 → 确定性执行。
/// AI 不直接接触文件系统/注册表/shell；只能调用这里白名单里的动作。
/// </summary>
public sealed class AiCommandService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(120) };
    /// <summary>v1.15：单次积分变化上限（与 RosterService.AddPoints 的 ±1000 夹取保持一致）。</summary>
    private const int MaxPointsDelta = 1000;
    /// <summary>v1.15：课程节次合理上限（1..30）。</summary>
    private const int MaxCoursePeriod = 30;
    private readonly AppServices _svc;

    public AiCommandService(AppServices? services = null)
    {
        _svc = services ?? AppServices.Current;
    }

    private const string ActionSystemPrompt = """
你是 ClassPilot 的指令解析器。只输出一个 JSON 对象，不要 Markdown，不要解释。
格式：{"action":"动作名","args":{...},"reply":"简短中文说明"}
可用动作：
- open_seat：打开座位表，args {}
- open_bigpick：打开大屏抽签，args {}
- open_groupscore：打开小组积分榜，args {}
- open_endday：打开今日收尾，args {}
- open_roster：打开花名册管理，args {}
- open_roster_import：打开花名册导入窗口，args {}
- rotate_seats：轮换座位。args: column=left|right|none, row=none|overall|front3back4, direction=forward|backward
- set_seat_reminder：设置换座位提醒。args: enabled=true|false, mode=off|every_week|odd_weeks|even_weeks|fixed, weekday=monday..sunday, interval=整数
- start_timer：开始计时。args: kind=countdown|stopwatch, minutes=整数
- cancel_timer：取消计时，args {}
- set_course：改某天某节课。args: day=monday..sunday, period=整数(从1开始), course=课程名
- change_points：给学生加/减积分。args: student=姓名或学号, delta=整数（正数加，负数减）
- duty_checkin：今日值日打卡，args {}
- switch_roster：切换当前花名册。args: name=花名册名
- show_notice：在桌面显示气泡通知。args: message=通知内容
如果无法理解，action 用 unknown，reply 用一句中文询问。
""";

    public async Task<string?> CompleteAsync(string system, string user, int maxTokens = 256, double temperature = 0.1,
        CancellationToken ct = default)
    {
        var ai = _svc.Settings.Current.Ai;
        // v1.15：Key 可能是 DPAPI 密文，必须解密后判断可用性（不能只看字符串非空）
        if (string.Equals(ai.Provider, "deepseek", StringComparison.OrdinalIgnoreCase) && AiApiSecurity.HasUsableApiKey(ai.ApiKey))
            return await CallOpenAiCompatibleAsync(ai, system, user, maxTokens, temperature, ct);
        return await _svc.Ai.GenerateRawAsync(system, user, maxTokens, temperature, ct);
    }

    public async Task<AiCommandPlan> PlanAsync(string userText, CancellationToken ct = default)
    {
        var text = (userText ?? "").Trim();
        if (text.Length == 0)
            return new AiCommandPlan { Reply = "请先说你要做什么。" };
        string? raw = await CompleteAsync(ActionSystemPrompt, text, 256, 0.1, ct);
        if (string.IsNullOrWhiteSpace(raw))
            return new AiCommandPlan { Reply = "没有拿到模型的回答。请先确认本地模型已加载，或填写 API Key。" };

        return ApplyGuardrails(ParsePlan(raw), text);
    }

    /// <summary>确定性护栏：小模型经常把 schema 里的枚举原样抄出来；用用户原话校正参数并阻止误动作。</summary>
    private static AiCommandPlan ApplyGuardrails(AiCommandPlan plan, string text)
    {
        var args = new Dictionary<string, string>(plan.Args, StringComparer.OrdinalIgnoreCase);
        var action = plan.Action;
        // 小模型把 schema 的 "a|b" 原样抄出来时，按用户原话选一个合法值
        if (action == "rotate_seats")
        {
            if (text.Contains("向右") || text.Contains("右移") || text.Contains("往右")) args["column"] = "right";
            else if (text.Contains("向左") || text.Contains("左移") || text.Contains("往左")) args["column"] = "left";
            if (text.Contains("前三") || text.Contains("后四") || text.Contains("前3") || text.Contains("后4")) args["row"] = "front3back4";
            else if (text.Contains("全体")) args["row"] = "overall";
            else if (text.Contains("只换列") || text.Contains("不轮换")) args["row"] = "none";
            else if (!args.TryGetValue("row", out var row0) || row0.Contains('|') || !new[] { "none", "overall", "front3back4" }.Contains(row0))
                args["row"] = "none";
            if (text.Contains("向前") || text.Contains("往前")) args["direction"] = "forward";
            else if (text.Contains("向后") || text.Contains("往后")) args["direction"] = "backward";
            if (!new[] { "left", "right", "none" }.Contains(args.GetValueOrDefault("column", "none")))
                args["column"] = "none";
            if (!new[] { "forward", "backward" }.Contains(args.GetValueOrDefault("direction", "backward")))
                args["direction"] = "backward";
        }
        else if (action == "set_seat_reminder")
        {
            if (text.Contains("关闭") || text.Contains("不要提醒") || text.Contains("取消提醒")) args["mode"] = "off";
            else if (text.Contains("单周")) args["mode"] = "odd_weeks";
            else if (text.Contains("双周")) args["mode"] = "even_weeks";
            else if (text.Contains("固定") || text.Contains("每") && System.Text.RegularExpressions.Regex.IsMatch(text, @"每\s*\d+\s*周")) args["mode"] = "fixed";
            else if (text.Contains("每周")) args["mode"] = "every_week";
            args["enabled"] = args.GetValueOrDefault("mode", "odd_weeks") != "off" ? "true" : "false";
            var m = System.Text.RegularExpressions.Regex.Match(text, @"每\s*(\d+)\s*周");
            if (m.Success) args["interval"] = m.Groups[1].Value;
            if (!int.TryParse(args.GetValueOrDefault("interval", "2"), out _)) args["interval"] = "2";
        }
        else if (action == "start_timer")
        {
            // v1.15：用统一提取器支持“N分钟/N秒/半小时/一个半小时/N小时/正计时”，原话里的数字优先于模型参数。
            if (text.Contains("正计时") || text.Contains("秒表")) args["kind"] = "stopwatch";
            else if (text.Contains("倒计时")) args["kind"] = "countdown";
            if (TryExtractTimerFromText(text, out var timerKind, out var timerMinutes, out var timerSeconds))
            {
                if (timerKind == "stopwatch" && (text.Contains("正计时") || text.Contains("秒表"))) args["kind"] = "stopwatch";
                if (timerMinutes is not null) args["minutes"] = timerMinutes;
                if (timerSeconds is not null) args["seconds"] = timerSeconds;
            }
        }

        // 动作与用户原话完全不相关时，拒绝执行（防止 0.5B 把“我今天有点累”识别成取消计时）。
        var plausible = action switch
        {
            "rotate_seats" => text.Contains("座位") || text.Contains("轮换") || text.Contains("换座"),
            "set_seat_reminder" => text.Contains("提醒") && (text.Contains("座位") || text.Contains("换")),
            "start_timer" => text.Contains("计时") || text.Contains("倒计时") || text.Contains("分钟") || text.Contains("秒"),
            "cancel_timer" => text.Contains("取消") || text.Contains("停止") || text.Contains("结束"),
            "set_course" => text.Contains("节") || text.Contains("改") || text.Contains("课"),
            "open_seat" => text.Contains("座位"),
            "open_bigpick" => text.Contains("大屏") || text.Contains("抽签"),
            "open_groupscore" => text.Contains("积分") && text.Contains("小组") || text.Contains("积分榜"),
            // v1.15：仅凭“今日”太宽（“今天有什么课”也会误触发），必须是明确的收尾/放学意图
            "open_endday" => text.Contains("收尾") || text.Contains("放学"),
            "open_roster" => text.Contains("花名册") && !text.Contains("导入"),
            "open_roster_import" => text.Contains("导入") && text.Contains("花名册"),
            "change_points" => text.Contains("分") && (text.Contains("加") || text.Contains("扣") || text.Contains("减")),
            "duty_checkin" => text.Contains("值日") && (text.Contains("打卡") || text.Contains("完成")),
            "switch_roster" => text.Contains("切换") && text.Contains("花名册"),
            // v1.15：避免“提醒我值日”被误判成桌面通知；需要明确的通知/带冒号的提醒/提醒大家/发通知
            "show_notice" => text.Contains("通知") || text.Contains("提醒大家") || text.Contains("发提醒")
                             || System.Text.RegularExpressions.Regex.IsMatch(text, @"提醒\s*[:：]"),
            "unknown" => true,
            _ => false
        };
        if (!plausible)
        {
            action = "unknown";
            args.Clear();
        }

        // 原话里的明确命令优先于模型乱判的 unknown。
        if (action == "unknown")
        {
            if (text.Contains("大屏") && text.Contains("抽签")) action = "open_bigpick";
            else if (text.Contains("导入") && text.Contains("花名册")) action = "open_roster_import";
            else if (text.Contains("花名册") && text.Contains("打开")) action = "open_roster";
            else if (text.Contains("值日") && (text.Contains("打卡") || text.Contains("完成"))) action = "duty_checkin";
            else if (text.Contains("座位") && text.Contains("打开")) action = "open_seat";
            else if (text.Contains("积分") && text.Contains("打开")) action = "open_groupscore";
            else if (text.Contains("收尾") || text.Contains("放学")) action = "open_endday";
            else if (text.Contains("取消") && text.Contains("计时")) action = "cancel_timer";
            else if (!text.Contains("取消") && !text.Contains("停止") && !text.Contains("结束")
                     && (text.Contains("开始") || text.Contains("启动") || text.Contains("开个") || text.Contains("来个"))
                     && TryExtractTimerFromText(text, out var timerKind, out var timerMinutes, out var timerSeconds))
            {
                // v1.15：模型输出 unknown 时，“开始N分钟/秒倒计时/正计时/半小时”等原话兜底也能识别
                action = "start_timer";
                args["kind"] = timerKind;
                if (timerMinutes is not null) args["minutes"] = timerMinutes;
                if (timerSeconds is not null) args["seconds"] = timerSeconds;
            }
            else if (text.Contains("座位") && text.Contains("提醒")) action = "set_seat_reminder";
            else if (text.Contains("座位") && (text.Contains("轮换") || text.Contains("换"))) action = "rotate_seats";
            else
            {
                var pm = System.Text.RegularExpressions.Regex.Match(text, @"给(.+?)(加|扣|减)(\d+)分");
                if (pm.Success)
                {
                    action = "change_points";
                    args["student"] = pm.Groups[1].Value.Trim();
                    // v1.15：长整型解析 + ±1000 夹取，避免超长数字溢出或越界
                    if (TryParsePointAmount(pm.Groups[3].Value, pm.Groups[2].Value != "加", out var pointDelta))
                        args["delta"] = pointDelta.ToString();
                }
                else
                {
                    var nm = System.Text.RegularExpressions.Regex.Match(text, @"(?:通知|提醒)[:：]\s*(.+)");
                    if (nm.Success)
                    {
                        action = "show_notice";
                        args["message"] = nm.Groups[1].Value.Trim();
                    }
                    else
                    {
                        var cm = System.Text.RegularExpressions.Regex.Match(text, @"(?:周|星期)([一二三四五六日天]).*?第\s*(\d+)\s*节.*?改成\s*([^\s，。]+)");
                        if (cm.Success)
                        {
                            action = "set_course";
                            args["day"] = cm.Groups[1].Value switch
                            {
                                "一" => "monday", "二" => "tuesday", "三" => "wednesday", "四" => "thursday",
                                "五" => "friday", "六" => "saturday", _ => "sunday"
                            };
                            args["period"] = cm.Groups[2].Value;
                            args["course"] = cm.Groups[3].Value;
                        }
                    }
                }
            }
        }

        if (action == "change_points")
        {
            var pm = System.Text.RegularExpressions.Regex.Match(text, @"给(.+?)(加|扣|减)(\d+)分");
            if (pm.Success)
            {
                args["student"] = pm.Groups[1].Value.Trim();
                // v1.15：长整型解析 + ±1000 夹取，避免超长数字溢出或越界
                if (TryParsePointAmount(pm.Groups[3].Value, pm.Groups[2].Value != "加", out var pointDelta))
                    args["delta"] = pointDelta.ToString();
            }
            // 归一化模型自己给出的 delta：数值有效则夹到 ±1000；无效值保留给执行阶段拒绝，绝不抛溢出
            if (TryParsePointsDelta(args.GetValueOrDefault("delta"), out var normalizedDelta))
                args["delta"] = normalizedDelta.ToString();
        }

        // v1.15：课程节次必须在 1..30；越界/非数字视为模型误判，拒绝执行（不静默改成其他节次）。
        if (action == "set_course")
        {
            if (!int.TryParse(args.GetValueOrDefault("period"), out var period) || period < 1 || period > MaxCoursePeriod)
            {
                action = "unknown";
                args.Clear();
            }
            else
            {
                args["period"] = period.ToString();
            }
        }

        // 如果是根据原话补出的 rotate（模型原本输出非法 JSON/unknown），这里再填一次参数。
        if (action == "rotate_seats")
        {
            if (text.Contains("向右") || text.Contains("右移") || text.Contains("往右")) args["column"] = "right";
            else if (text.Contains("向左") || text.Contains("左移") || text.Contains("往左")) args["column"] = "left";
            if (text.Contains("前三") || text.Contains("后四") || text.Contains("前3") || text.Contains("后4")) args["row"] = "front3back4";
            else if (text.Contains("全体")) args["row"] = "overall";
            if (text.Contains("向前") || text.Contains("往前")) args["direction"] = "forward";
            else if (text.Contains("向后") || text.Contains("往后")) args["direction"] = "backward";
            if (!args.ContainsKey("column")) args["column"] = "none";
            if (!args.ContainsKey("row")) args["row"] = "none";
            if (!args.ContainsKey("direction")) args["direction"] = "backward";
        }

        var normalized = new AiCommandPlan { Action = action, Args = args, Reply = plan.Reply, Raw = plan.Raw };
        var summary = BuildSummary(normalized);
        var finalReply = action == "unknown"
            ? (plan.Action == "unknown" ? plan.Reply : "这句话我还没听懂，请换成明确的教室操作指令。")
            : ((plan.Action == "unknown" || plan.Reply.Contains("不是合法 JSON")) ? "我将执行：" + summary : plan.Reply);
        return new AiCommandPlan
        {
            Action = action,
            Args = args,
            Reply = finalReply,
            Raw = plan.Raw,
            Summary = summary
        };
    }

    /// <summary>
    /// v1.15：从用户原话提取计时意图（纯函数）。
    /// 支持 “N分钟/N分”“N秒”“半小时/半个小时”“一个半小时/1个半小时/两个半小时”“N小时/N个钟头”“正计时/秒表”。
    /// 返回 false 表示原话里没有可用的计时信息（正计时/秒表无需数字也算识别成功）。
    /// </summary>
    internal static bool TryExtractTimerFromText(string? text, out string kind, out string? minutes, out string? seconds)
    {
        kind = "countdown";
        minutes = null;
        seconds = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (text.Contains("正计时") || text.Contains("秒表"))
        {
            kind = "stopwatch";
            return true;
        }

        var totalMinutes = 0;
        var hasAny = false;

        // “一个半小时 / 1个半小时 / 两个半小时” → 90 / 90 / 150 分钟（必须先于“半小时”判断，否则只算 30 分钟）
        var halfHour = System.Text.RegularExpressions.Regex.Match(text,
            @"(\d+|[一二两三四五六七八九十]+)\s*个?\s*半\s*(?:小时|钟头)");
        if (halfHour.Success)
        {
            var hours = ParseSmallNumber(halfHour.Groups[1].Value);
            if (hours > 0)
            {
                totalMinutes += hours * 60 + 30;
                hasAny = true;
            }
        }
        else if (text.Contains("半小时") || text.Contains("半个小时") || text.Contains("半个钟头"))
        {
            totalMinutes += 30;
            hasAny = true;
        }

        // 整小时（不会命中“半小时 / 一个半小时”，因为数字与“小时”之间隔着“半”）
        var hour = System.Text.RegularExpressions.Regex.Match(text, @"(\d+)\s*(?:个)?\s*(?:小时|钟头)");
        if (hour.Success && int.TryParse(hour.Groups[1].Value, out var h) && h > 0)
        {
            totalMinutes += h * 60;
            hasAny = true;
        }

        var minute = System.Text.RegularExpressions.Regex.Match(text, @"(\d+)\s*分(?:钟)?");
        if (minute.Success && int.TryParse(minute.Groups[1].Value, out var m) && m > 0)
        {
            totalMinutes += m;
            hasAny = true;
        }

        var second = System.Text.RegularExpressions.Regex.Match(text, @"(\d+)\s*秒");
        if (second.Success && int.TryParse(second.Groups[1].Value, out var s) && s > 0)
        {
            seconds = s.ToString();
            hasAny = true;
        }

        if (totalMinutes > 0) minutes = totalMinutes.ToString();
        return hasAny;
    }

    private static int ParseSmallNumber(string text) => text switch
    {
        "一" => 1, "二" or "两" => 2, "三" => 3, "四" => 4, "五" => 5,
        "六" => 6, "七" => 7, "八" => 8, "九" => 9, "十" => 10,
        _ => int.TryParse(text, out var n) ? n : 0
    };

    /// <summary>
    /// v1.15：把原话里的积分数字转成带符号的变化量（长整型解析防溢出，再夹到 ±1000）。
    /// 解析失败或为 0 返回 false（调用方不覆盖模型参数，交给后续归一化/执行阶段拒绝）。
    /// </summary>
    private static bool TryParsePointAmount(string? digits, bool negative, out int delta)
    {
        delta = 0;
        var text = (digits ?? "").Trim();
        if (text.Length == 0 || !text.All(char.IsDigit)) return false;
        // 超出 long 范围的超长数字：按“正数→+1000 / 负数→-1000”夹取，既不溢出也不会静默退回默认值
        if (!long.TryParse(text, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var amount)) amount = long.MaxValue;
        amount = Math.Clamp(amount, 0, MaxPointsDelta);
        if (amount == 0) return false;
        delta = (int)(negative ? -amount : amount);
        return true;
    }

    /// <summary>v1.15：解析并归一化积分变化量（长整型解析、夹到 ±1000；无效或 0 返回 false）。</summary>
    private static bool TryParsePointsDelta(string? raw, out int delta)
    {
        delta = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var text = raw.Trim();
        if (!long.TryParse(text, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            // 超出 long 范围但形状是带符号整数：按符号夹到上下限（防溢出，也不静默变成默认值）
            if (!System.Text.RegularExpressions.Regex.IsMatch(text, @"^[+-]?\d+$")) return false;
            delta = text.StartsWith('-') ? -MaxPointsDelta : MaxPointsDelta;
            return true;
        }
        if (value == 0) return false;
        value = Math.Clamp(value, -MaxPointsDelta, MaxPointsDelta);
        delta = (int)value;
        return true;
    }

    private static string BuildPointsSummary(AiCommandPlan plan)
    {
        // 长整型解析 + 夹取后再取绝对值，避免 int.MinValue 时 Math.Abs 溢出
        var raw = Arg(plan, "delta", "1");
        var value = long.TryParse(raw, out var parsed) ? Math.Clamp(parsed, -MaxPointsDelta, MaxPointsDelta) : 1;
        return $"给 {Arg(plan, "student", "?")} {(value < 0 ? "扣" : "加")} {Math.Abs(value)} 分";
    }

    public static AiCommandPlan ParsePlan(string? raw)
    {
        var text = AiTextSanitizer.CleanReply(raw);
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            return new AiCommandPlan { Raw = text, Reply = "模型没有返回可执行的动作，请换一种说法。" };
        var json = text[start..(end + 1)];
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var action = root.TryGetProperty("action", out var a) ? (a.GetString() ?? "unknown").Trim().ToLowerInvariant() : "unknown";
            var args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("args", out var argsEl) && argsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in argsEl.EnumerateObject())
                {
                    var v = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString();
                    args[p.Name] = v.Trim();
                }
            }
            var reply = root.TryGetProperty("reply", out var r) ? (r.GetString() ?? "").Trim() : "";
            var plan = new AiCommandPlan { Action = action, Args = args, Reply = reply, Raw = text };
            return new AiCommandPlan
            {
                Action = plan.Action,
                Args = plan.Args,
                Reply = plan.Reply,
                Raw = plan.Raw,
                Summary = BuildSummary(plan)
            };
        }
        catch (Exception)
        {
            return new AiCommandPlan { Raw = text, Reply = "模型输出不是合法 JSON，请重试或换一种说法。" };
        }
    }

    private static string BuildSummary(AiCommandPlan plan) => plan.Action switch
    {
        "open_seat" => "打开座位表",
        "open_bigpick" => "打开大屏抽签",
        "open_groupscore" => "打开小组积分榜",
        "open_endday" => "打开今日收尾",
        "open_roster" => "打开花名册管理",
        "open_roster_import" => "打开花名册导入",
        "change_points" => BuildPointsSummary(plan),
        "duty_checkin" => "今日值日打卡",
        "switch_roster" => $"切换花名册到 {Arg(plan, "name", "?")}",
        "show_notice" => $"显示气泡通知：{Arg(plan, "message", "")}",
        "rotate_seats" => $"轮换座位（column={Arg(plan, "column", "none")}, row={Arg(plan, "row", "none")}, direction={Arg(plan, "direction", "backward")}）",
        "set_seat_reminder" => $"设置换座位提醒（enabled={Arg(plan, "enabled", "false")}, mode={Arg(plan, "mode", "off")}, weekday={Arg(plan, "weekday", "monday")}, interval={Arg(plan, "interval", "2")}）",
        "start_timer" => Arg(plan, "kind", "countdown") == "stopwatch"
            ? "开始正计时"
            : (plan.Args.ContainsKey("seconds")
                ? $"开始 {Arg(plan, "minutes", "0")} 分 {Arg(plan, "seconds", "0")} 秒倒计时"
                : $"开始 {Arg(plan, "minutes", "5")} 分钟倒计时"),
        "cancel_timer" => "取消当前计时",
        "set_course" => $"把 {Arg(plan, "day", "monday")} 第 {Arg(plan, "period", "1")} 节改成 {Arg(plan, "course", "")}",
        _ => "暂时无法理解"
    };

    private static string Arg(AiCommandPlan p, string key, string fallback)
        => p.Args.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

    // v1.15：DeepSeek 兼容接口：单次请求 60 秒超时；失败（网络/超时/429/5xx）最多重试 1 次；
    // response_format=json_object 若被接口/代理拒绝（400/422）则去掉该字段回退重试一次。
    private static readonly TimeSpan ApiRequestTimeout = TimeSpan.FromSeconds(60);
    private const int ApiMaxAttempts = 3;

    private async Task<string?> CallOpenAiCompatibleAsync(ClassPilot.Core.Settings.AiSettings ai, string system, string user,
        int maxTokens, double temperature, CancellationToken ct)
    {
        var key = AiApiSecurity.UnprotectApiKey(ai.ApiKey);
        if (string.IsNullOrWhiteSpace(key))
        {
            Log.Warn("DeepSeek API 调用跳过：没有可用的 API Key（未填写或密文解密失败）");
            return null;
        }
        if (!AiApiSecurity.ValidateBaseUrl(ai.ApiBaseUrl, out var urlError))
        {
            Log.Warn("DeepSeek API 调用跳过：" + urlError);
            return null;
        }
        var endpoint = AiApiSecurity.BuildEndpoint(ai.ApiBaseUrl, "/chat/completions");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri))
        {
            Log.Warn("DeepSeek API 调用跳过：接口地址不合法");
            return null;
        }
        var model = string.IsNullOrWhiteSpace(ai.ApiModel) ? "deepseek-chat" : ai.ApiModel.Trim();

        var useJsonFormat = true;   // 先带 response_format 请求
        var formatRetried = false;  // 去掉 response_format 的回退只做一次
        var failureRetried = false; // 网络/超时/429/5xx 失败重试最多一次

        for (var attempt = 1; attempt <= ApiMaxAttempts; attempt++)
        {
            try
            {
                var payload = new Dictionary<string, object?>
                {
                    ["model"] = model,
                    ["messages"] = new[]
                    {
                        new { role = "system", content = system }, new { role = "user", content = user }
                    },
                    ["temperature"] = temperature,
                    ["max_tokens"] = maxTokens,
                    ["stream"] = false
                };
                if (useJsonFormat)
                    payload["response_format"] = new Dictionary<string, string> { ["type"] = "json_object" };

                using var req = new HttpRequestMessage(HttpMethod.Post, endpointUri);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(ApiRequestTimeout);
                using var resp = await Http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
                var body = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    var content = ExtractChatContent(body);
                    if (string.IsNullOrWhiteSpace(content))
                    {
                        Log.Warn("DeepSeek API 返回成功但内容为空");
                        return null;
                    }
                    return content;
                }

                var status = (int)resp.StatusCode;
                var reason = AiApiSecurity.DescribeHttpFailure(resp.StatusCode, body);
                // 只记录状态码/中文原因/服务端一句话说明（已脱敏），绝不记录 Key 或 Authorization 头
                Log.Warn($"DeepSeek API 请求失败（第 {attempt} 次）：{AiApiSecurity.RedactSecret(reason, key)}");

                // 请求格式/参数被拒绝时优先怀疑 response_format 不被该（代理/兼容）服务支持：去掉后重试一次
                if (useJsonFormat && !formatRetried && (status == 400 || status == 422))
                {
                    useJsonFormat = false;
                    formatRetried = true;
                    continue;
                }
                // 限流/服务端错误：最多重试一次
                if (!failureRetried && (status == 429 || status >= 500))
                {
                    failureRetried = true;
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    continue;
                }
                return null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Log.Info("DeepSeek API 请求已被调用方取消");
                throw;
            }
            catch (OperationCanceledException)
            {
                Log.Warn($"DeepSeek API 请求超时（{ApiRequestTimeout.TotalSeconds:0} 秒），第 {attempt} 次");
                if (!failureRetried) { failureRetried = true; continue; }
                return null;
            }
            catch (HttpRequestException ex)
            {
                Log.Warn($"DeepSeek API 网络错误（第 {attempt} 次）：" +
                         AiApiSecurity.RedactSecret(AiApiSecurity.ShortMessage(ex), key));
                if (!failureRetried) { failureRetried = true; continue; }
                return null;
            }
            catch (Exception ex)
            {
                Log.Warn("DeepSeek API 调用异常：" +
                         AiApiSecurity.RedactSecret(ex.GetType().Name + ": " + AiApiSecurity.ShortMessage(ex), key));
                return null;
            }
        }
        return null;
    }

    /// <summary>从 OpenAI 兼容的 chat/completions 响应里取 choices[0].message.content；结构不符返回 null。</summary>
    private static string? ExtractChatContent(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0) return null;
            var first = choices[0];
            if (first.ValueKind != JsonValueKind.Object
                || !first.TryGetProperty("message", out var message)
                || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("content", out var content)) return null;
            return content.ValueKind == JsonValueKind.String ? content.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>执行已确认的动作。执行器是确定性的；AI 只提供参数。</summary>
    public async Task<string> ExecuteAsync(AiCommandPlan plan, CancellationToken ct = default)
    {
        switch (plan.Action)
        {
            case "open_seat":
                _svc.ShowSeatChartWindow();
                return "已打开座位表。";
            case "open_bigpick":
                _svc.ShowBigPickWindow();
                return "已打开大屏抽签。";
            case "open_groupscore":
                _svc.ShowGroupScoreWindow();
                return "已打开小组积分榜。";
            case "open_endday":
                _svc.ShowEndOfDayWindow();
                return "已打开今日收尾。";
            case "open_roster":
                _svc.ShowRosterManager();
                return "已打开花名册管理。";
            case "open_roster_import":
                _svc.ShowRosterImport();
                return "已打开花名册导入窗口。";
            case "duty_checkin":
                _svc.Duty.CheckIn(DateOnly.FromDateTime(DateTime.Today));
                return "今日值日已打卡。";
            case "switch_roster":
            {
                var name = Arg(plan, "name", "").Trim();
                var roster = _svc.Rosters.Rosters.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))
                             ?? _svc.Rosters.Rosters.FirstOrDefault(r => r.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
                if (roster is null) return $"没有找到花名册“{name}”。";
                _svc.Rosters.SetActive(roster.Id);
                return $"已切换到花名册“{roster.Name}”。";
            }
            case "show_notice":
            {
                var msg = Arg(plan, "message", "").Trim();
                if (msg.Length == 0) return "通知内容为空。";
                _svc.Notices.ShowToast(new NoticeToast { Title = "ClassPilot", Message = msg, HoldMilliseconds = Math.Max(2000, _svc.Settings.Current.NoticeBubbleHoldSeconds * 1000) });
                return "已显示气泡通知。";
            }
            case "change_points":
            {
                var roster = _svc.Rosters.Active ?? _svc.Rosters.Rosters.FirstOrDefault();
                if (roster is null) return "还没有花名册。";
                var who = Arg(plan, "student", "").Trim();
                // v1.15：长整型解析 + ±1000 夹取（即使绕过护栏直接执行，也不会溢出/越界）
                if (!TryParsePointsDelta(Arg(plan, "delta", "1"), out var delta)) return "积分变化量不正确。";
                var target = roster.Students.FirstOrDefault(s => string.Equals(s.Name, who, StringComparison.OrdinalIgnoreCase) || string.Equals(s.Id, who, StringComparison.OrdinalIgnoreCase));
                if (target is null) return $"没有在“{roster.Name}”里找到“{who}”。";
                var before = target.Points;
                // 走 RosterService.AddPoints：会做单次 ±1000 与总分上下限夹取并广播 Changed，避免绕过积分边界。
                _svc.Rosters.AddPoints(roster.Id, target.Key, delta);
                var after = _svc.Rosters.Get(roster.Id)?.Students.FirstOrDefault(s => string.Equals(s.Key, target.Key, StringComparison.Ordinal))?.Points ?? target.Points;
                var applied = after - before;
                return $"已给 {target.DisplayName} {(applied >= 0 ? "加" : "扣")} {Math.Abs(applied)} 分，当前 {after} 分。";
            }
            case "rotate_seats":
            {
                var cfg = _svc.Settings.Current.SeatChart.Clone();
                if (cfg.Seats.Count == 0)
                {
                    var roster = _svc.Rosters.Get(cfg.RosterId) ?? _svc.Rosters.Active ?? _svc.Rosters.Rosters.FirstOrDefault();
                    if (roster is not null)
                        SeatChartLogic.FillFromRoster(cfg, roster.SortedStudents().Select(s => (s.Key, s.DisplayName)).ToList());
                }
                cfg.ColumnDirection = ParseColumnDirection(Arg(plan, "column", "none"));
                cfg.RowMode = ParseRowMode(Arg(plan, "row", "none"));
                cfg.RowDirection = Arg(plan, "direction", "backward").Equals("forward", StringComparison.OrdinalIgnoreCase)
                    ? SeatRowDirection.Forward : SeatRowDirection.Backward;
                if (cfg.ColumnDirection == SeatOverallDirection.None && cfg.RowMode == SeatRowMode.None)
                    return "没有选择轮换方式。";
                SeatChartLogic.ApplyRotation(cfg);
                cfg.LastRotationDate = DateOnly.FromDateTime(DateTime.Today);
                _svc.Settings.Update(s => s.SeatChart = cfg);
                _svc.Settings.Save();
                return "座位表已按规则轮换，今日换座位提醒已完成。";
            }
            case "set_seat_reminder":
            {
                var cfg = _svc.Settings.Current.SeatChart.Clone();
                var enabled = Arg(plan, "enabled", "true").Equals("true", StringComparison.OrdinalIgnoreCase);
                cfg.ReminderMode = ParseReminderMode(Arg(plan, "mode", "odd_weeks"));
                cfg.ReminderEnabled = enabled && cfg.ReminderMode != SeatReminderMode.Off;
                cfg.ReminderDay = ParseWeekday(Arg(plan, "weekday", "monday"));
                if (int.TryParse(Arg(plan, "interval", "2"), out var interval)) cfg.ReminderIntervalWeeks = Math.Clamp(interval, 1, 26);
                cfg.ReminderAnchorDate ??= _svc.Settings.Current.SemesterFirstWeekMonday ?? SeatChartLogic.WeekMonday(DateOnly.FromDateTime(DateTime.Today));
                _svc.Settings.Update(s => s.SeatChart = cfg);
                _svc.Settings.Save();
                return $"换座位提醒已设置为：{SeatChartLogic.DescribeReminder(cfg)}。";
            }
            case "start_timer":
            {
                var kind = Arg(plan, "kind", "countdown").ToLowerInvariant();
                if (kind == "stopwatch")
                {
                    _svc.Timers.StartStopwatch();
                    return "正计时已开始。";
                }
                var hasMinutes = int.TryParse(Arg(plan, "minutes", ""), out var minutes);
                var hasSeconds = int.TryParse(Arg(plan, "seconds", ""), out var seconds);
                if (!hasMinutes && !hasSeconds) minutes = 5;
                var totalSeconds = (int)Math.Clamp((long)minutes * 60 + seconds, 1, 180 * 60);
                _svc.Timers.StartCountdown(TimeSpan.FromSeconds(totalSeconds));
                var mm = totalSeconds / 60;
                var ss = totalSeconds % 60;
                if (mm > 0 && ss > 0) return $"已开始 {mm} 分 {ss} 秒倒计时。";
                if (mm > 0) return $"已开始 {mm} 分钟倒计时。";
                return $"已开始 {ss} 秒倒计时。";
            }
            case "cancel_timer":
                _svc.Timers.Cancel();
                return "计时已取消。";
            case "set_course":
            {
                var day = ParseWeekday(Arg(plan, "day", "monday"));
                // v1.15：节次上限 30（与护栏一致；执行阶段再兜底一次）
                if (!int.TryParse(Arg(plan, "period", "1"), out var period) || period < 1 || period > MaxCoursePeriod)
                    return $"节次不正确（应在 1–{MaxCoursePeriod} 之间）。";
                var course = Arg(plan, "course", "").Trim();
                if (course.Length == 0) return "课程名为空。";
                _svc.Timetable.SetCourse(day, period, course);
                _svc.Timetable.Save();
                return $"已把{DayText(day)}第 {period} 节改成“{course}”。";
            }
            default:
                return plan.Reply.Length > 0 ? plan.Reply : "这个指令我还没学会，请换一种说法。";
        }
    }

    private static SeatOverallDirection ParseColumnDirection(string s) => s.ToLowerInvariant() switch
    {
        "right" or "向右" => SeatOverallDirection.Right,
        "left" or "向左" => SeatOverallDirection.Left,
        _ => SeatOverallDirection.None
    };

    private static SeatRowMode ParseRowMode(string s) => s.ToLowerInvariant() switch
    {
        "overall" or "全体" => SeatRowMode.Overall,
        "front3back4" or "前三后四" => SeatRowMode.Front3Back4,
        _ => SeatRowMode.None
    };

    private static SeatReminderMode ParseReminderMode(string s) => s.ToLowerInvariant() switch
    {
        "every_week" or "weekly" => SeatReminderMode.EveryWeek,
        "odd_weeks" or "odd" => SeatReminderMode.OddWeeks,
        "even_weeks" or "even" => SeatReminderMode.EvenWeeks,
        "fixed" or "fixed_interval" => SeatReminderMode.FixedInterval,
        _ => SeatReminderMode.Off
    };

    private static DayOfWeek ParseWeekday(string s) => s.Trim().ToLowerInvariant() switch
    {
        "tuesday" or "tue" or "周二" => DayOfWeek.Tuesday,
        "wednesday" or "wed" or "周三" => DayOfWeek.Wednesday,
        "thursday" or "thu" or "周四" => DayOfWeek.Thursday,
        "friday" or "fri" or "周五" => DayOfWeek.Friday,
        "saturday" or "sat" or "周六" => DayOfWeek.Saturday,
        "sunday" or "sun" or "周日" or "周天" => DayOfWeek.Sunday,
        _ => DayOfWeek.Monday
    };

    private static string DayText(DayOfWeek d) => d switch
    {
        DayOfWeek.Monday => "周一", DayOfWeek.Tuesday => "周二", DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四", DayOfWeek.Friday => "周五", DayOfWeek.Saturday => "周六", _ => "周日"
    };
}
