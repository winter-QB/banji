using System.Text;
using ClassPilot.Core.Abstractions;

namespace ClassPilot.Core.Ai;

/// <summary>
/// 端侧 AI 的提示词构造（Qwen2.5 / ChatML 格式）与历史截断。
/// 全部为纯函数，方便单测；运行期用模型真实 tokenizer 计数，测试可注入估算器。
/// </summary>
public static class AiPromptBuilder
{
    /// <summary>「ClassPilot」的系统提示词：方形雾蓝课堂宠物，中文、简短、温和幽默，不编造事实。</summary>
    public const string SystemPrompt =
        "你是「ClassPilot」，一个方形、雾蓝色的小方块，是同学们桌面上陪伴上课的课堂宠物。\n" +
        "请遵守以下规则：\n" +
        "1. 一律使用简体中文，语气温和、轻松、带一点点幽默，像坐在旁边的同学，而不是客服；\n" +
        "2. 回答简短：一般 1~3 句话、不超过 100 字，不要长篇大论；\n" +
        "3. 话题围绕高中课堂、学习、作息、校园生活和同学们的小情绪；\n" +
        "4. 不编造事实、数据和新闻，不知道就坦率说不知道；\n" +
        "5. 不使用 Markdown 标题、表格或长列表，除非用户明确要求。";

    /// <summary>生成宠物台词时的系统提示词（要求短句、符合课堂场景）。</summary>
    public const string QuipSystemPrompt =
        "你在替课堂桌面宠物「ClassPilot」写台词。ClassPilot是一个方形、雾蓝色的小方块，住在教室电脑里，性格温和、机灵、有点冷幽默。\n" +
        "台词要求：简体中文，每条不超过 24 个字，口语化、自然，不要解释、不要引号、不要表情符号。";

    /// <summary>生成开场白时的系统提示词。</summary>
    public const string GreetingSystemPrompt =
        "你是课堂桌面宠物「ClassPilot」，一个方形、雾蓝色的小方块。请用简体中文说一句 20 字以内的开场白，温和、轻松、有点幽默，可以顺带提一句课堂或学习，不要用引号。";

    /// <summary>ChatML 的开始标记。</summary>
    public const string ImStart = "<|im_start|>";

    /// <summary>ChatML 的结束标记。</summary>
    public const string ImEnd = "<|im_end|>";

    /// <summary>为回复预留的安全余量（tokens）：避免 prompt 顶满上下文导致无法生成。</summary>
    public const int SafetyMarginTokens = 32;

    /// <summary>上下文至少要有这么多 token 才值得生成。</summary>
    public const int MinPromptTokenBudget = 64;

    /// <summary>角色转 ChatML 角色名。</summary>
    public static string RoleName(AiChatRole role) => role switch
    {
        AiChatRole.System => "system",
        AiChatRole.Assistant => "assistant",
        _ => "user"
    };

    /// <summary>把一条消息格式化成 ChatML 片段（含结尾换行）。</summary>
    public static string FormatMessage(AiChatRole role, string? content)
        => $"{ImStart}{RoleName(role)}\n{(content ?? "").Trim()}{ImEnd}\n";

    /// <summary>ChatML 里“轮到助手说话”的结尾标记。</summary>
    public const string AssistantOpen = "<|im_start|>assistant\n";

    /// <summary>
    /// 按“上下文长度 − 回复预留 − 安全余量”计算 prompt 预算（token）。
    /// </summary>
    public static int ComputePromptBudget(int contextSize, int maxResponseTokens)
    {
        var budget = contextSize - maxResponseTokens - SafetyMarginTokens;
        return Math.Max(MinPromptTokenBudget, budget);
    }

    /// <summary>
    /// 构造 ChatML prompt：
    /// system 段 = 内置系统提示词 + 动态上下文（v1.4：日期/单双周/值日）+ 调用方传入的 system 消息（若有）；
    /// 对话段按时间顺序；从最新消息往前截断历史，放不下更早的消息就丢弃（<paramref name="droppedMessages"/> 计入所有被丢弃的较早消息）。
    /// v1.15：预算极小时先截断系统提示词以保住最新一条；最新一条自身超预算时截断内容保留开头（尽量保留开头），
    /// 连消息包装都放不下则省略该条；任何情况下返回的 prompt 都不超过 <paramref name="promptTokenBudget"/>（按 <paramref name="countTokens"/> 计）。
    /// </summary>
    /// <param name="history">对话历史（可含 System 消息；最后一条一般是当前用户输入）。</param>
    /// <param name="promptTokenBudget">prompt 允许的最大 token 数。</param>
    /// <param name="countTokens">token 计数函数；为 null 时用 <see cref="EstimateTokens"/>。</param>
    /// <param name="droppedMessages">被丢弃的历史消息条数。</param>
    /// <param name="dynamicSystemContext">
    /// v1.4.0 动态上下文块（由 <see cref="AiPromptContextBuilder.BuildSystemContext"/> 生成）；
    /// 为 null/空时完全保持原有 prompt 行为。提示词预算连基础 system 都放不下时会自动去掉它。
    /// </param>
    public static string BuildChatPrompt(
        IReadOnlyList<AiChatMessage>? history,
        int promptTokenBudget,
        Func<string, int>? countTokens,
        out int droppedMessages,
        string? dynamicSystemContext = null)
    {
        droppedMessages = 0;
        var counter = countTokens ?? EstimateTokens;
        // v1.15：尊重调用方给的预算，不再无条件抬到 MinPromptTokenBudget（极小预算时也保证 prompt 不超过预算）。
        var budget = Math.Max(0, promptTokenBudget);

        var systemParts = new List<string> { SystemPrompt.Trim() };
        var hasDynamicContext = !string.IsNullOrWhiteSpace(dynamicSystemContext);
        if (hasDynamicContext) systemParts.Add(dynamicSystemContext!.Trim());

        var dialog = new List<AiChatMessage>();
        if (history is not null)
        {
            foreach (var m in history)
            {
                if (m is null || string.IsNullOrWhiteSpace(m.Content)) continue;
                if (m.Role == AiChatRole.System)
                {
                    var text = m.Content.Trim();
                    if (!systemParts.Contains(text)) systemParts.Add(text);
                }
                else
                {
                    dialog.Add(m);
                }
            }
        }

        // 连“轮到助手说话”的开头标记都放不下：返回空 prompt（绝不超预算）。
        var tailCost = counter(AssistantOpen);
        if (budget <= 0 || budget < tailCost) return "";

        // 预算够时才预留 4 token 的拼接余量；极小预算不预留，保证还能放下开头标记。
        var slack = budget >= tailCost + 4 ? 4 : 0;
        var available = budget - tailCost - slack; // 系统段 + 对话段可用的预算
        if (available <= 0) return AssistantOpen;

        // v1.15：给最新一条消息预留空间（最多占可用的 3/4，至少给系统段留 1/4）。
        // 这样预算紧张时会先截断 system 提示词，而不是把用户当前这句话整个挤掉。
        var newest = dialog.Count > 0 ? dialog[^1] : null;
        var newestCost = newest is null ? 0 : counter(FormatMessage(newest.Role, newest.Content));
        var reserveForNewest = newest is null ? 0 : Math.Min(newestCost, available * 3 / 4);
        var systemAllowance = Math.Max(0, available - reserveForNewest);

        // 系统段：优先完整保留；放不下先丢动态上下文，再截断 system 内容，额度为 0 时省略。
        var systemBlock = BuildSystemBlockWithinBudget(systemParts, hasDynamicContext, systemAllowance, counter);
        var used = counter(systemBlock) + tailCost + slack;
        var remaining = Math.Max(0, budget - used);

        // 从最新往旧收集，直到超出预算；某条放不下时，它和所有更早的消息都算被丢弃（v1.15：不能只 +1）。
        var included = new List<AiChatMessage>();
        for (var i = dialog.Count - 1; i >= 0; i--)
        {
            var msg = dialog[i];
            var formatted = FormatMessage(msg.Role, msg.Content);
            var cost = counter(formatted);
            if (cost <= remaining)
            {
                included.Add(msg);
                remaining -= cost;
            }
            else
            {
                droppedMessages += i + 1;
                break;
            }
        }

        // 一条都放不下（或最新用户消息自身超预算）：在“剩余预算 − 消息包装开销”内截断最新一条保留开头。
        // v1.15：不再用 Math.Max(8, remaining) 无条件超预算；连包装都放不下就不加入这条消息。
        if (included.Count == 0 && dialog.Count > 0)
        {
            var target = dialog[^1];
            droppedMessages = dialog.Count; // 默认最新一条也放不下，全部丢弃
            var wrapperCost = counter(FormatMessage(target.Role, ""));
            var contentBudget = remaining - wrapperCost;
            if (contentBudget > 0)
            {
                var content = TruncateToTokenBudget(target.Content, contentBudget, counter);
                if (!string.IsNullOrEmpty(content))
                {
                    included.Add(new AiChatMessage { Role = target.Role, Content = content, Time = target.Time });
                    droppedMessages = dialog.Count - 1; // 最新一条以截断形式保留，其余都算丢弃
                }
            }
        }

        // included 是倒序收集的，恢复成时间顺序
        included.Reverse();

        // 最终校验：逐段计数与整体计数在真实 tokenizer 下可能有细微差异；仍超预算就从最旧的对话继续丢/再缩短。
        string result;
        while (true)
        {
            var sb = new StringBuilder(systemBlock.Length + included.Count * 32 + AssistantOpen.Length);
            sb.Append(systemBlock);
            foreach (var msg in included)
            {
                sb.Append(FormatMessage(msg.Role, msg.Content));
            }
            sb.Append(AssistantOpen);
            result = sb.ToString();
            if (counter(result) <= budget) break;

            if (included.Count > 1)
            {
                included.RemoveAt(0);
                droppedMessages++;
                continue;
            }
            if (included.Count == 1)
            {
                var only = included[0];
                var over = counter(result) - budget;
                var shorterBudget = counter(only.Content) - over - 1;
                var shorter = shorterBudget > 0
                    ? TruncateToTokenBudget(only.Content, shorterBudget, counter)
                    : "";
                if (string.IsNullOrEmpty(shorter) || shorter.Length >= only.Content.Length)
                {
                    included.Clear();
                    droppedMessages++;
                }
                else
                {
                    included[0] = new AiChatMessage { Role = only.Role, Content = shorter, Time = only.Time };
                }
                continue;
            }
            // 连系统段都超预算：极端兜底只保留尽量短的“助手开头”，保证不超过预算。
            result = budget >= tailCost + 4 ? AssistantOpen : "";
            break;
        }
        return result;
    }

    /// <summary>
    /// v1.15：在给定额度内构造 system 段。优先完整保留；放不下先丢动态上下文，再截断 system 内容，额度不够则省略。
    /// </summary>
    private static string BuildSystemBlockWithinBudget(List<string> systemParts, bool hasDynamicContext, int allowance,
        Func<string, int> counter)
    {
        if (allowance <= 0 || systemParts.Count == 0) return "";
        var block = BuildSystemBlock(systemParts);
        if (counter(block) <= allowance) return block;

        // 极端情况：预算紧张时先丢掉“动态上下文”，保住基础人设与正常对话能力。
        if (hasDynamicContext && systemParts.Count >= 2)
        {
            systemParts.RemoveAt(1);
            block = BuildSystemBlock(systemParts);
            if (counter(block) <= allowance) return block;
        }

        // 极小预算：截断 system 内容并保留开头（身份说明），省略号也计入额度。
        var wrapperCost = counter(BuildSystemBlock(new[] { "" }));
        var contentBudget = allowance - wrapperCost;
        if (contentBudget <= 0) return "";
        var joined = string.Join("\n", systemParts.Select(p => p.Trim()));
        var truncated = TruncateToTokenBudget(joined, contentBudget, counter);
        if (string.IsNullOrWhiteSpace(truncated)) return "";
        return BuildSystemBlock(new[] { truncated });
    }

    /// <summary>构造 ChatML prompt（用内置估算器计数，单测/无 tokenizer 场景用）。</summary>
    public static string BuildChatPrompt(IReadOnlyList<AiChatMessage>? history, int promptTokenBudget,
        out int droppedMessages, string? dynamicSystemContext = null)
        => BuildChatPrompt(history, promptTokenBudget, null, out droppedMessages, dynamicSystemContext);

    /// <summary>
    /// 构造宠物台词生成 prompt（要求多行短句，一行一条）。
    /// <paramref name="dynamicSystemContext"/> 为 v1.4 动态上下文（仅值日相关场景注入）；
    /// <paramref name="dutyFocus"/> 为 true 时要求台词围绕“今天的值日/值周安排”。
    /// </summary>
    public static string BuildQuipPrompt(string? contextHint = null, int maxLines = 5,
        string? dynamicSystemContext = null, bool dutyFocus = false)
    {
        var hint = string.IsNullOrWhiteSpace(contextHint) ? "课堂日常" : contextHint.Trim();
        var lines = Math.Max(1, maxLines);
        var system = QuipSystemPrompt;
        if (!string.IsNullOrWhiteSpace(dynamicSystemContext))
            system = system.TrimEnd() + "\n" + dynamicSystemContext!.Trim();

        string user;
        if (dutyFocus)
        {
            user = $"请以「ClassPilot」的口吻写 {lines} 条与“今天的值日/值周安排”有关的短台词。\n" +
                   "要求：每条不超过 24 个字，可以自然提到值日组或某个岗位（如擦黑板），但不要罗列名单；" +
                   "一行一条，只输出台词本身，不要编号、不要引号、不要解释。";
        }
        else
        {
            user = $"请以「ClassPilot」的口吻写 {lines} 条彼此不同的短台词，场景是：{hint}。\n" +
                   "要求：每条不超过 24 个字，一行一条，只输出台词本身，不要编号、不要引号、不要解释。";
        }

        return $"{ImStart}system\n{system}{ImEnd}\n{ImStart}user\n{user}{ImEnd}\n{AssistantOpen}";
    }

    /// <summary>构造开场白生成 prompt（v1.4：可带日期/单双周/值日动态上下文）。</summary>
    public static string BuildGreetingPrompt(string? contextHint = null, string? dynamicSystemContext = null)
    {
        var hint = string.IsNullOrWhiteSpace(contextHint) ? "" : $"\n（当前场景：{contextHint.Trim()}）";
        var system = GreetingSystemPrompt;
        if (!string.IsNullOrWhiteSpace(dynamicSystemContext))
            system = system.TrimEnd() + "\n" + dynamicSystemContext!.Trim();
        return $"{ImStart}system\n{system}{ImEnd}\n" +
               $"{ImStart}user\n请说一句开场白。{hint}{ImEnd}\n{AssistantOpen}";
    }

    private static string BuildSystemBlock(IReadOnlyList<string> parts)
    {
        var sb = new StringBuilder();
        sb.Append(ImStart).Append("system\n");
        sb.Append(string.Join("\n", parts.Select(p => p.Trim())));
        sb.Append(ImEnd).Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// 把内容截断到大约 token 预算内（按字符二分，保留开头；中文用户问题一般重点在开头）。
    /// 返回的文本可能带省略号。
    /// </summary>
    public static string TruncateToTokenBudget(string? content, int tokenBudget, Func<string, int>? countTokens = null)
    {
        var text = (content ?? "").Trim();
        var counter = countTokens ?? EstimateTokens;
        if (string.IsNullOrEmpty(text) || tokenBudget <= 0) return "";
        if (counter(text) <= tokenBudget) return text;

        // 给结尾的“…”预留 1 个 token，保证截断结果仍在预算内（预算为 1 时连内容都放不下，直接返回空串）
        var searchBudget = Math.Max(0, tokenBudget - 1);

        var lo = 0;
        var hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (counter(text[..mid]) <= searchBudget) lo = mid;
            else hi = mid - 1;
        }

        // 不要从代理对中间截断
        if (lo > 0 && char.IsHighSurrogate(text[lo - 1])) lo--;
        if (lo <= 0) return "";
        return text[..lo].TrimEnd() + "…";
    }

    /// <summary>
    /// 粗略 token 估算（不依赖模型）：CJK 字符约 1 token，ASCII 约 3.5 字符/token，空白/标点更少。
    /// 仅用于截断上限的保守估计与单测；运行期优先用真实 tokenizer。
    /// </summary>
    public static int EstimateTokens(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var tokens = 0.0;
        foreach (var c in text)
        {
            if (c == '\n' || c == '\r') tokens += 0.3;
            else if (char.IsWhiteSpace(c)) tokens += 0.15;
            else if (IsCjk(c)) tokens += 1.0;
            else if (c < 0x80) tokens += 0.3;
            else tokens += 1.0;
        }
        return Math.Max(1, (int)Math.Ceiling(tokens));
    }

    private static bool IsCjk(char c)
        => (c >= 0x4E00 && c <= 0x9FFF)     // 常用汉字
           || (c >= 0x3400 && c <= 0x4DBF)  // 扩展 A
           || (c >= 0xF900 && c <= 0xFAFF)  // 兼容汉字
           || (c >= 0x3000 && c <= 0x303F)  // 中文标点
           || (c >= 0xFF00 && c <= 0xFFEF); // 全角字符
}
