using System.Text.RegularExpressions;
using ClassPilot.Core.IO;

namespace ClassPilot.Core.Rosters;

/// <summary>花名册表格里一列的角色。</summary>
public enum RosterColumnKind
{
    Unknown = 0,
    StudentId = 1,
    Name = 2,
    Score = 3
}

/// <summary>单个工作表的自动识别结果（导入窗口展示/校验用）。</summary>
public sealed class RosterSheetAnalysis
{
    /// <summary>表头所在行（0-based）；-1 表示无表头。</summary>
    public int HeaderRow { get; init; } = -1;

    /// <summary>表头文字（无表头时为“第1列/第2列…”）。</summary>
    public IReadOnlyList<string> Headers { get; init; } = Array.Empty<string>();

    public int? IdColumn { get; init; }
    public int? NameColumn { get; init; }
    public int? ScoreColumn { get; init; }

    /// <summary>识别出的数据行数（不含表头、不含空行）。</summary>
    public int DataRowCount { get; init; }

    /// <summary>样例数据行（表头下方最多 12 行）。</summary>
    public IReadOnlyList<IReadOnlyList<string>> SampleRows { get; init; } = Array.Empty<IReadOnlyList<string>>();

    public IReadOnlyList<RosterColumnKind> ColumnKinds { get; init; } = Array.Empty<RosterColumnKind>();

    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    public bool HasRequiredColumns => IdColumn.HasValue || NameColumn.HasValue;
}

/// <summary>
/// 花名册表格启发式分析器：自动识别表头行、姓名/学号/成绩列，支持无表头自动推断。
/// 同时被 <see cref="RosterService.PreviewImport"/> 与导入窗口使用。
/// 姓名不再按“2~4 个汉字”限定，而是按内容特征判断（1~30 字符，可含汉字、拉丁字母、空格、间隔号、连字符、撇号、括号等），
/// 因此 10 多个字的中文名、少数民族长名、带空格的英文全名都能逐行正常识别。
/// </summary>
public static class RosterImportAnalyzer
{
    public const int MaxSampleRows = 12;
    public const int MinNameLength = 1;
    public const int MaxNameLength = 30;
    public const double MaxScoreValue = 1000;

    private const int ScanRows = 40;

    // 表头同义词（匹配前会去掉空白/括号内容/常见标点并转小写）
    private static readonly string[] NameWords =
    {
        "姓名", "名字", "学生姓名", "学生名字", "学生", "name", "studentname", "student_name", "fullname"
    };

    private static readonly string[] IdWords =
    {
        "学号", "学籍号", "学生学号", "考号", "编号", "id", "studentid", "student_id", "sid", "学籍", "班内学号"
    };

    private static readonly string[] ScoreWords =
    {
        "成绩", "分数", "得分", "总分", "score", "grade", "point", "分"
    };

    /// <summary>成绩表头里可出现在任意位置的强关键词（“分”单独处理，避免“分组/分层”误判）。</summary>
    private static readonly string[] ScoreHeaderWords =
    {
        "成绩", "分数", "得分", "总分", "score", "grade", "point"
    };

    private static readonly Regex PureDigitsRegex = new(@"^\d+$", RegexOptions.Compiled);
    private static readonly Regex DigitRunRegex = new(@"\d{3,}", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    /// <summary>姓名里允许出现的分隔符（间隔号/点）；分段后每段都必须至少含一个汉字或字母。</summary>
    private static readonly char[] NameSegmentSeparators = { '·', '•', '・', '.', '．' };

    /// <summary>姓名里允许出现的标点（连字符、撇号、常见括号）。</summary>
    private static readonly HashSet<char> NamePunctuation = new()
    {
        '\'', '’', '‘', '`', '-', '－', '–', '—', '(', ')', '（', '）', '[', ']', '【', '】'
    };

    /// <summary>明显属于学号/成绩列的词，出现在候选姓名里直接排除。</summary>
    private static readonly string[] NameRejectWords =
    {
        "成绩", "分数", "得分", "学号", "考号", "排名", "总分", "score", "grade"
    };

    private static readonly Regex StripHeaderRegex = new(@"[\s\(\)（）\[\]【】:：,，.。\-_/\\]+", RegexOptions.Compiled);

    /// <summary>把表头单元格归一化：去空白、去括号内容、去标点、转小写。</summary>
    public static string NormalizeHeader(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = text.Trim();
        // 去掉括号内的说明，如 “姓名（必填）”
        s = Regex.Replace(s, @"[\(（\[【].*?[\)）\]】]", "");
        s = StripHeaderRegex.Replace(s, "");
        return s.ToLowerInvariant();
    }

    /// <summary>
    /// 判断一个单元格内容是否像“人的姓名”（内容特征，不限定 2~4 个汉字）：
    /// 长度 1~30；可含汉字/拉丁字母（含带音标字母与组合音标）/空格/间隔号/点/连字符/撇号/常见括号；
    /// 至少一个汉字或字母；首尾不能是分隔符；不能是纯数字或以数字为主；不能含 3 位以上连续数字或“成绩/学号”等词。
    /// </summary>
    public static bool LooksLikePersonName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        // 连续空白压成一个空格再判长度（"John  Smith" 与 "John Smith" 等价）
        var s = WhitespaceRegex.Replace(raw.Trim(), " ");
        if (s.Length < MinNameLength || s.Length > MaxNameLength) return false;

        // 纯数字、长数字串（学号/序号/考号）和“95分/100分”这类成绩形态直接排除
        if (PureDigitsRegex.IsMatch(s)) return false;
        if (DigitRunRegex.IsMatch(s)) return false;

        var lower = s.ToLowerInvariant();
        if (NameRejectWords.Any(w => lower.Contains(w, StringComparison.Ordinal))) return false;

        var letters = 0;
        var digits = 0;
        var roundOpen = 0;
        var roundClose = 0;
        var squareOpen = 0;
        var squareClose = 0;
        foreach (var ch in s)
        {
            if (IsHan(ch) || char.IsLetter(ch))
            {
                letters++;
            }
            else if (ch >= '0' && ch <= '9')
            {
                digits++;
            }
            else if (char.IsWhiteSpace(ch) || IsCombiningMark(ch))
            {
                // 空格与组合音标（é = e + ́ 这种分解形式）允许，不计数
            }
            else if (ch == '(' || ch == '（') roundOpen++;
            else if (ch == ')' || ch == '）') roundClose++;
            else if (ch == '[' || ch == '【') squareOpen++;
            else if (ch == ']' || ch == '】') squareClose++;
            else if (Array.IndexOf(NameSegmentSeparators, ch) >= 0 || NamePunctuation.Contains(ch))
            {
                // 间隔号/点/连字符/撇号等允许
            }
            else
            {
                // 逗号、分号、冒号、感叹号、问号、括号以外的符号等 → 不是姓名（更像备注/句子）
                return false;
            }
        }

        if (letters == 0) return false; // 至少要有一个汉字或字母

        // 数字只能占少数：纯数字/数字为主/一半是数字都不算姓名（如 "20260101张三"、"张三12345"）
        if (digits > 0 && digits * 2 >= letters) return false;

        // 括号要成对（允许“张三（大）”“李四(小名)”这种带括号说明的姓名）
        if (roundOpen != roundClose || squareOpen != squareClose) return false;

        // 首尾必须是汉字/字母，或成对的括号（不能以间隔号、连字符、空格、数字开头/结尾）
        var first = s[0];
        var last = s[^1];
        var firstOk = IsHan(first) || char.IsLetter(first) || first == '(' || first == '（' || first == '[' || first == '【';
        var lastOk = IsHan(last) || char.IsLetter(last) || last == ')' || last == '）' || last == ']' || last == '】';
        if (!firstOk || !lastOk) return false;

        // 用间隔号/点分出的每一段都至少要有 1 个汉字或字母（"阿卜杜勒··热合曼" 不算姓名）
        var segmentHasLetter = false;
        foreach (var ch in s)
        {
            if (Array.IndexOf(NameSegmentSeparators, ch) >= 0)
            {
                if (!segmentHasLetter) return false;
                segmentHasLetter = false;
            }
            else if (IsHan(ch) || char.IsLetter(ch))
            {
                segmentHasLetter = true;
            }
        }
        return segmentHasLetter;
    }

    private static bool IsHan(char ch) => (ch >= '\u4e00' && ch <= '\u9fff') || (ch >= '\u3400' && ch <= '\u4dbf');

    /// <summary>组合音标/变音符（char 没有 IsMark，用 UnicodeCategory 判断）。</summary>
    private static bool IsCombiningMark(char ch)
    {
        var category = CharUnicodeInfo.GetUnicodeCategory(ch);
        return category == UnicodeCategory.NonSpacingMark
               || category == UnicodeCategory.SpacingCombiningMark
               || category == UnicodeCategory.EnclosingMark;
    }

    /// <summary>按表头文字匹配列角色（不支持时返回 Unknown）。</summary>
    public static RosterColumnKind MatchHeaderCell(string? text)
    {
        var h = NormalizeHeader(text);
        if (h.Length == 0) return RosterColumnKind.Unknown;

        // 含数字的单元格更像数据（“95分”“20260101”“1”“100”），不能当表头关键词
        if (h.Any(char.IsAsciiDigit)) return RosterColumnKind.Unknown;

        // 精确匹配顺序：学号 → 成绩 → 姓名。
        // “学生成绩/学生分数”这类包含“学生”的列必须先命中成绩，否则会被泛化的“学生”抢成姓名列。
        if (IdWords.Any(w => h == w)) return RosterColumnKind.StudentId;
        if (ScoreWords.Any(w => h == w)) return RosterColumnKind.Score;
        if (NameWords.Any(w => h == w)) return RosterColumnKind.Name;

        // 包含匹配：学号词优先；成绩词（成绩/分数/得分/总分/score/grade/point 或“××分”）优先于泛化的“学生/姓名”；
        // 最后才把包含“姓名/名字/学生”的列当姓名。
        if (IdWords.Any(w => w.Length >= 2 && h.Contains(w, StringComparison.Ordinal) && !h.Contains("序号", StringComparison.Ordinal)))
            return RosterColumnKind.StudentId;
        if (IsScoreHeader(h)) return RosterColumnKind.Score;
        if (NameWords.Any(w => w.Length >= 2 && h.Contains(w, StringComparison.Ordinal) && !h.Contains("课", StringComparison.Ordinal)))
            return RosterColumnKind.Name;
        return RosterColumnKind.Unknown;
    }

    private static bool IsScoreHeader(string h)
    {
        if (ScoreHeaderWords.Any(w => h.Contains(w, StringComparison.Ordinal))) return true;
        // 单独的“分”或以“分”结尾的成绩列名（语文分/考试分）；“分组/分层/积分榜”等不在这里误判
        return h == "分" || h.EndsWith("分", StringComparison.Ordinal);
    }

    /// <summary>分析一个工作表。</summary>
    public static RosterSheetAnalysis Analyze(SheetData sheet) => AnalyzeCore(sheet, null);

    /// <summary>按指定表头行分析（导入窗口里用户手动切换“表头行”时用；-1 表示无表头）。</summary>
    public static RosterSheetAnalysis Analyze(SheetData sheet, int headerRowOverride) => AnalyzeCore(sheet, headerRowOverride);

    private static RosterSheetAnalysis AnalyzeCore(SheetData sheet, int? headerRowOverride)
    {
        var warnings = new List<string>();
        var rows = sheet.Rows;
        if (rows.Count == 0)
        {
            return new RosterSheetAnalysis
            {
                Warnings = new[] { "这个工作表是空的。" }
            };
        }

        int headerRow;
        Dictionary<int, RosterColumnKind> headerKinds;
        if (headerRowOverride is { } forced)
        {
            headerRow = forced >= rows.Count ? -1 : forced;
            headerKinds = new Dictionary<int, RosterColumnKind>();
            if (headerRow >= 0)
            {
                var headerCells = rows[headerRow];
                for (var c = 0; c < headerCells.Count; c++)
                {
                    var kind = MatchHeaderCell(headerCells[c]);
                    if (kind != RosterColumnKind.Unknown) headerKinds[c] = kind;
                }
            }
        }
        else
        {
            headerRow = DetectHeaderRow(rows, out headerKinds);
        }
        var columnCount = Math.Max(rows.Max(r => r.Count), headerRow >= 0 && headerRow < rows.Count ? rows[headerRow].Count : 0);
        if (columnCount == 0) columnCount = 1;

        int? idColumn = null;
        int? nameColumn = null;
        int? scoreColumn = null;

        if (headerRow >= 0)
        {
            for (var c = 0; c < columnCount; c++)
            {
                switch (headerKinds.TryGetValue(c, out var kind) ? kind : RosterColumnKind.Unknown)
                {
                    case RosterColumnKind.StudentId when idColumn is null:
                        idColumn = c;
                        break;
                    case RosterColumnKind.Name when nameColumn is null:
                        nameColumn = c;
                        break;
                    case RosterColumnKind.Score when scoreColumn is null:
                        scoreColumn = c;
                        break;
                }
            }
        }

        var dataStart = headerRow >= 0 ? headerRow + 1 : 0;
        if (idColumn is null && nameColumn is null)
        {
            var inferred = InferColumnsFromData(rows, dataStart, columnCount);
            idColumn = inferred.Id;
            nameColumn = inferred.Name;
            scoreColumn = inferred.Score;
        }
        else if (scoreColumn is null)
        {
            scoreColumn = InferScoreColumn(rows, dataStart, columnCount, idColumn, nameColumn);
        }

        var headers = new List<string>(columnCount);
        for (var c = 0; c < columnCount; c++)
        {
            var text = headerRow >= 0 ? sheet.Cell(headerRow, c).Trim() : "";
            headers.Add(string.IsNullOrWhiteSpace(text) ? $"第{c + 1}列" : text);
        }

        var sample = new List<IReadOnlyList<string>>();
        var dataRowCount = 0;
        for (var r = dataStart; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            dataRowCount++;
            if (sample.Count < MaxSampleRows)
                sample.Add(Pad(row, columnCount));
        }

        if (!nameColumn.HasValue && !idColumn.HasValue)
        {
            warnings.Add("没有自动识别到姓名或学号列，请在下方手动选择列。");
        }
        else if (!nameColumn.HasValue)
        {
            warnings.Add("只识别到学号列，抽签时将显示学号。");
        }
        else if (!idColumn.HasValue)
        {
            warnings.Add("只识别到姓名列，抽签时将显示姓名。");
        }
        if (dataRowCount == 0) warnings.Add("表头下方没有数据行。");

        var columnKinds = Enumerable.Repeat(RosterColumnKind.Unknown, columnCount).ToArray();
        if (idColumn.HasValue && idColumn < columnCount) columnKinds[idColumn.Value] = RosterColumnKind.StudentId;
        if (nameColumn.HasValue && nameColumn < columnCount) columnKinds[nameColumn.Value] = RosterColumnKind.Name;
        if (scoreColumn.HasValue && scoreColumn < columnCount) columnKinds[scoreColumn.Value] = RosterColumnKind.Score;

        return new RosterSheetAnalysis
        {
            HeaderRow = headerRow,
            Headers = headers,
            IdColumn = idColumn,
            NameColumn = nameColumn,
            ScoreColumn = scoreColumn,
            DataRowCount = dataRowCount,
            SampleRows = sample,
            ColumnKinds = columnKinds,
            Warnings = warnings
        };
    }

    /// <summary>生成“列下拉框”的选项文字。</summary>
    public static IReadOnlyList<string> BuildColumnLabels(SheetData sheet, int headerRow)
    {
        var columnCount = Math.Max(sheet.RowCount == 0 ? 0 : sheet.Rows.Max(r => r.Count), 1);
        var labels = new List<string>(columnCount);
        for (var c = 0; c < columnCount; c++)
        {
            var header = headerRow >= 0 && headerRow < sheet.RowCount ? sheet.Cell(headerRow, c).Trim() : "";
            labels.Add(string.IsNullOrWhiteSpace(header) ? $"第 {c + 1} 列" : $"第 {c + 1} 列：{header}");
        }
        return labels;
    }

    /// <summary>取出数据区样例行（跳过空行，补齐列宽）。</summary>
    public static IReadOnlyList<IReadOnlyList<string>> BuildPreviewRows(SheetData sheet, int headerRow, int maxRows = MaxSampleRows)
    {
        var columnCount = Math.Max(sheet.RowCount == 0 ? 0 : sheet.Rows.Max(r => r.Count), 1);
        var start = headerRow >= 0 ? headerRow + 1 : 0;
        var result = new List<IReadOnlyList<string>>();
        for (var r = start; r < sheet.RowCount && result.Count < maxRows; r++)
        {
            var row = sheet.Rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            result.Add(Pad(row, columnCount));
        }
        return result;
    }

    /// <summary>取第 n 行的原始文字（用于“表头行”下拉框标签）。</summary>
    public static string DescribeRow(SheetData sheet, int rowIndex, int maxCells = 6)
    {
        if (rowIndex < 0 || rowIndex >= sheet.RowCount) return $"第 {rowIndex + 1} 行";
        var cells = sheet.Rows[rowIndex].Where(v => !string.IsNullOrWhiteSpace(v)).Take(maxCells).ToList();
        var text = string.Join("  |  ", cells);
        if (text.Length > 80) text = text[..80] + "…";
        return string.IsNullOrWhiteSpace(text) ? $"第 {rowIndex + 1} 行（空）" : $"第 {rowIndex + 1} 行：{text}";
    }

    // =========================================================================
    // 实现细节
    // =========================================================================

    private static int DetectHeaderRow(IReadOnlyList<IReadOnlyList<string>> rows, out Dictionary<int, RosterColumnKind> kinds)
    {
        kinds = new Dictionary<int, RosterColumnKind>();
        var limit = Math.Min(rows.Count, 12);
        for (var r = 0; r < limit; r++)
        {
            var row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            var map = new Dictionary<int, RosterColumnKind>();
            var strongHits = 0;
            for (var c = 0; c < row.Count; c++)
            {
                var kind = MatchHeaderCell(row[c]);
                if (kind == RosterColumnKind.Unknown) continue;
                map[c] = kind;
                // 单独一个“分”字太弱（数据行备注里也可能出现），不能据此把数据行当表头
                if (NormalizeHeader(row[c]) != "分") strongHits++;
            }
            // 表头行本身不应混有纯数字/分数/成绩形态的单元格（避免把数据行误判为表头）
            if (map.Count >= 1 && strongHits >= 1 && !row.Any(IsNumericLikeCell))
            {
                kinds = map;
                return r;
            }
        }

        // 未知词表头兜底：第一非空行全是短文本，且后面几行出现“长数字（学号）”列 → 认作表头
        var first = -1;
        for (var r = 0; r < limit; r++)
        {
            if (rows[r].All(string.IsNullOrWhiteSpace)) continue;
            first = r;
            break;
        }
        if (first >= 0)
        {
            var row = rows[first];
            var texts = row.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            var allText = texts.Count > 0 && texts.All(v => !PureDigitsRegex.IsMatch(v.Trim()) && v.Trim().Length <= 10);
            var hasLongDigitBelow = false;
            for (var r = first + 1; r < rows.Count && r <= first + 8; r++)
            {
                if (rows[r].Any(v => { var t = v.Trim(); return PureDigitsRegex.IsMatch(t) && t.Length >= 7; }))
                {
                    hasLongDigitBelow = true;
                    break;
                }
            }
            if (allText && hasLongDigitBelow) return first;
        }
        return -1;
    }

    /// <summary>数据形态的单元格：纯数字、小数、或“95分/100 分”这类成绩写法。</summary>
    private static bool IsNumericLikeCell(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var t = raw.Trim();
        if (PureDigitsRegex.IsMatch(t)) return true;
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return true;
        var stripped = t.TrimEnd('分').TrimEnd();
        return stripped != t && stripped.Length > 0 && double.TryParse(stripped, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }

    private static (int? Id, int? Name, int? Score) InferColumnsFromData(
        IReadOnlyList<IReadOnlyList<string>> rows,
        int dataStart,
        int columnCount)
    {
        var stats = new List<ColumnStats>(columnCount);
        for (var c = 0; c < columnCount; c++)
            stats.Add(ColumnStats.Build(rows, dataStart, c));

        int? nameColumn = null;
        int? idColumn = null;
        int? scoreColumn = null;

        // 姓名列：按内容特征判定的“像姓名”比例最高（长中文名/少数民族名/英文全名都算）；
        // 纯数字学号列、数值成绩列这里 NameRatio 为 0，不会被误判为姓名。
        var nameBest = stats
            .Select((s, i) => (s, i))
            .Where(x => x.s.Count >= 1 && x.s.NameRatio >= 0.6)
            .OrderByDescending(x => x.s.NameRatio)
            .ThenByDescending(x => x.s.PureNameHits)
            .ThenBy(x => x.i)
            .ToList();
        if (nameBest.Count > 0) nameColumn = nameBest[0].i;

        // 学号列：长数字优先；其次“整列唯一且基本连续的短数字”（如 1、2、3…）
        var nameIdx = nameColumn;
        var idCandidates = stats
            .Select((s, i) => (s, i))
            .Where(x => x.i != nameIdx && x.s.Count >= 1 && x.s.IdRatio >= 0.6)
            .OrderByDescending(x => x.s.IdRatio)
            .ThenBy(x => x.i)
            .ToList();
        if (idCandidates.Count > 0) idColumn = idCandidates[0].i;

        // 成绩列：0~1000 的数值（排除已选的学号/姓名列、长纯数字和连续序号列）
        var idIdx = idColumn;
        var scoreCandidates = stats
            .Select((s, i) => (s, i))
            .Where(x => x.i != nameIdx && x.i != idIdx && x.s.Count >= 1 && x.s.ScoreRatio >= 0.6 && !x.s.IsSequentialShort)
            .OrderByDescending(x => x.s.ScoreRatio)
            .ThenBy(x => x.i)
            .ToList();
        if (scoreCandidates.Count > 0) scoreColumn = scoreCandidates[0].i;

        return (idColumn, nameColumn, scoreColumn);
    }

    private static int? InferScoreColumn(
        IReadOnlyList<IReadOnlyList<string>> rows,
        int dataStart,
        int columnCount,
        int? idColumn,
        int? nameColumn)
    {
        var best = -1;
        var bestRatio = 0.6;
        for (var c = 0; c < columnCount; c++)
        {
            if (c == idColumn || c == nameColumn) continue;
            var stats = ColumnStats.Build(rows, dataStart, c);
            if (stats.Count > 0 && !stats.IsSequentialShort && stats.ScoreRatio > bestRatio)
            {
                bestRatio = stats.ScoreRatio;
                best = c;
            }
        }
        return best >= 0 ? best : null;
    }

    private static IReadOnlyList<string> Pad(IReadOnlyList<string> row, int columnCount)
    {
        var list = new List<string>(columnCount);
        for (var c = 0; c < columnCount; c++)
            list.Add(c < row.Count ? row[c] ?? "" : "");
        return list;
    }

    private sealed class ColumnStats
    {
        public int Count { get; private set; }
        public double NameRatio { get; private set; }
        /// <summary>命中“像姓名”的绝对数量，姓名比例打平时优先选命中更多的列。</summary>
        public int PureNameHits { get; private set; }
        public double IdRatio { get; private set; }
        public double ScoreRatio { get; private set; }
        /// <summary>整列是基本连续的短数字（1,2,3…），更像序号/短学号而不是成绩。</summary>
        public bool IsSequentialShort { get; private set; }

        public static ColumnStats Build(IReadOnlyList<IReadOnlyList<string>> rows, int dataStart, int column)
        {
            var values = new List<string>();
            for (var r = dataStart; r < rows.Count && values.Count < 200; r++)
            {
                var row = rows[r];
                if (row.All(string.IsNullOrWhiteSpace)) continue;
                var v = column < row.Count ? (row[column] ?? "").Trim() : "";
                if (v.Length > 0) values.Add(v);
            }

            var stats = new ColumnStats { Count = values.Count };
            if (values.Count == 0) return stats;

            var unique = values.Distinct(StringComparer.Ordinal).Count() == values.Count;
            var numeric = new List<double>();
            var nameHits = 0;
            var longIdHits = 0;
            var shortIdHits = 0;
            var sequential = true;
            var allShortDigits = values.All(v => PureDigitsRegex.IsMatch(v) && v.Length >= 1 && v.Length <= 4);
            double? previous = null;

            foreach (var v in values)
            {
                if (LooksLikePersonName(v)) nameHits++;

                var isDigits = PureDigitsRegex.IsMatch(v);
                if (isDigits)
                {
                    if (v.Length >= 5) longIdHits++;
                    else
                    {
                        // 1~4 位纯数字都算“短数字”（连续序号 1,2,3… 也常被当作学号/序号列）
                        shortIdHits++;
                        if (double.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                        {
                            if (previous.HasValue && Math.Abs(n - previous.Value - 1) > 1e-9) sequential = false;
                            previous = n;
                        }
                    }
                }

                // 成绩：0~1000 的数值；排除 5 位及以上的纯数字（学号/考号等长数字）
                if (double.TryParse(v.TrimEnd('分').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                    && d >= 0 && d <= MaxScoreValue && !(isDigits && v.Length >= 5))
                {
                    numeric.Add(d);
                }
            }

            stats.PureNameHits = nameHits;
            stats.NameRatio = (double)nameHits / values.Count;
            stats.ScoreRatio = (double)numeric.Count / values.Count;

            var longRatio = (double)longIdHits / values.Count;
            var shortRatio = (double)shortIdHits / values.Count;
            if (longRatio >= 0.6)
            {
                stats.IdRatio = longRatio;
            }
            else if (unique && shortRatio >= 0.6 && values.Count >= 3)
            {
                // 短数字列（如序号 1、2、3…）也常见作学号；必须“整列唯一且基本连续”，否则更像成绩
                stats.IdRatio = sequential ? 0.9 : 0.3;
                stats.IsSequentialShort = sequential && allShortDigits;
            }
            else
            {
                stats.IdRatio = Math.Min(longRatio, 0.3);
            }
            return stats;
        }
    }
}
