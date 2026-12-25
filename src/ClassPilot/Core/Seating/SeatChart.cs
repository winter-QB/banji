using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ClassPilot.Core.Seating;

public enum SeatReminderMode
{
    Off = 0,
    EveryWeek = 1,
    OddWeeks = 2,
    EvenWeeks = 3,
    FixedInterval = 4
}

public enum SeatOverallDirection
{
    None = 0,
    Left = 1,
    Right = 2
}

public enum SeatRowMode
{
    None = 0,
    Overall = 1,
    Front3Back4 = 2
}

public enum SeatRowDirection
{
    Forward = 0,
    Backward = 1
}

public sealed class SeatAssignment
{
    /// <summary>从窗到门的列序号（0 基）。</summary>
    public int Column { get; set; }
    /// <summary>从讲台往后的排号（0 基，0 = 第一排）。</summary>
    public int Row { get; set; }
    public string StudentKey { get; set; } = "";
    public string StudentName { get; set; } = "";
}

public sealed class GuardianSeatAssignment
{
    public string Side { get; set; } = "left";
    public int Slot { get; set; }
    public string StudentKey { get; set; } = "";
    public string StudentName { get; set; } = "";
}

/// <summary>座位表持久化设置。放在 AppSettings.SeatChart 里，随 settings.json 一起保存。</summary>
public sealed class SeatChartSettings
{
    public bool ReminderEnabled { get; set; } = false;
    public SeatReminderMode ReminderMode { get; set; } = SeatReminderMode.OddWeeks;
    public DayOfWeek ReminderDay { get; set; } = DayOfWeek.Monday;
    public int ReminderIntervalWeeks { get; set; } = 2;
    public DateOnly? ReminderAnchorDate { get; set; }
    public DateOnly? LastRotationDate { get; set; }

    public string RosterId { get; set; } = "";
    /// <summary>从窗到门的列布局；数字是列号，| 表示过道。例如 6|54|32|1。</summary>
    public string LayoutPattern { get; set; } = "6|54|32|1";
    public int RowCount { get; set; } = 7;
    public SeatOverallDirection ColumnDirection { get; set; } = SeatOverallDirection.None;
    public SeatRowMode RowMode { get; set; } = SeatRowMode.None;
    public SeatRowDirection RowDirection { get; set; } = SeatRowDirection.Backward;

    public List<SeatAssignment> Seats { get; set; } = new();
    public bool LeftGuardianEnabled { get; set; } = false;
    public bool RightGuardianEnabled { get; set; } = false;
    public int LeftGuardianCount { get; set; } = 1;
    public int RightGuardianCount { get; set; } = 1;
    public List<GuardianSeatAssignment> GuardianSeats { get; set; } = new();

    /// <summary>导出/预览时讲台是否在纸张下方；下方时学生姓名旋转 180°。</summary>
    public bool PodiumAtBottom { get; set; } = false;

    public SeatChartSettings Clone()
    {
        var copy = (SeatChartSettings)MemberwiseClone();
        copy.Seats = Seats.Select(s => new SeatAssignment
        {
            Column = s.Column, Row = s.Row, StudentKey = s.StudentKey, StudentName = s.StudentName
        }).ToList();
        copy.GuardianSeats = GuardianSeats.Select(s => new GuardianSeatAssignment
        {
            Side = s.Side, Slot = s.Slot, StudentKey = s.StudentKey, StudentName = s.StudentName
        }).ToList();
        return copy;
    }

    public void Normalize()
    {
        Seats ??= new List<SeatAssignment>();
        GuardianSeats ??= new List<GuardianSeatAssignment>();
        Seats.RemoveAll(s => s is null);
        GuardianSeats.RemoveAll(s => s is null);
        ReminderIntervalWeeks = Math.Clamp(ReminderIntervalWeeks, 1, 26);
        RowCount = Math.Clamp(RowCount, 1, 16);
        LeftGuardianCount = Math.Clamp(LeftGuardianCount, 0, 3);
        RightGuardianCount = Math.Clamp(RightGuardianCount, 0, 3);
        if (!LeftGuardianEnabled) LeftGuardianCount = 0;
        if (!RightGuardianEnabled) RightGuardianCount = 0;
        var cols = SeatChartLogic.ParseColumns(LayoutPattern);
        if (cols.Count == 0)
        {
            LayoutPattern = "6|54|32|1";
            cols = SeatChartLogic.ParseColumns(LayoutPattern);
        }
        Seats.RemoveAll(s => s.Column < 0 || s.Column >= cols.Count || s.Row < 0 || s.Row >= RowCount);
        GuardianSeats.RemoveAll(s => s.Slot < 0 || s.Slot >= 3 || (s.Side != "left" && s.Side != "right"));
    }
}

public sealed class SeatColumnInfo
{
    public int Number { get; set; }
    public int GroupIndex { get; set; }
}

public static class SeatChartLogic
{
    public const string DefaultLayout = "6|54|32|1";

    /// <summary>
    /// 解析布局：如 6|54|32|1 表示 窗 → 6 | 5 4 | 3 2 | 1 → 门。
    /// | 是过道；相邻数字属于同一桌组；最多 9 列、12 组。
    /// </summary>
    public static IReadOnlyList<SeatColumnInfo> ParseColumns(string? pattern)
    {
        var raw = (pattern ?? "").Trim();
        if (raw.Length == 0) raw = DefaultLayout;
        var result = new List<SeatColumnInfo>();
        var groups = raw.Split('|');
        var groupIndex = 0;
        var used = new HashSet<int>();
        foreach (var group in groups)
        {
            var digits = group.Where(c => char.IsDigit(c)).ToList();
            if (digits.Count == 0) continue;
            var added = false;
            foreach (var ch in digits)
            {
                var n = ch - '0';
                if (n < 1 || n > 9) continue;
                if (result.Count >= 9) break;
                if (!used.Add(n)) continue;
                result.Add(new SeatColumnInfo { Number = n, GroupIndex = groupIndex });
                added = true;
            }
            if (added) groupIndex++;
        }
        return result;
    }

    public static string NormalizePattern(string? pattern)
    {
        var cols = ParseColumns(pattern);
        if (cols.Count == 0) return DefaultLayout;
        var sb = new StringBuilder();
        var lastGroup = -1;
        foreach (var c in cols)
        {
            if (c.GroupIndex != lastGroup)
            {
                if (sb.Length > 0) sb.Append('|');
                lastGroup = c.GroupIndex;
            }
            sb.Append(c.Number);
        }
        return sb.ToString();
    }

    /// <summary>按花名册顺序逐排逐列填入主座位（列从窗到门）。</summary>
    public static void FillFromRoster(SeatChartSettings cfg, IReadOnlyList<(string Key, string Name)> students)
    {
        cfg.Normalize();
        var cols = ParseColumns(cfg.LayoutPattern);
        cfg.Seats.Clear();
        var i = 0;
        for (var row = 0; row < cfg.RowCount && i < students.Count; row++)
        {
            for (var col = 0; col < cols.Count && i < students.Count; col++)
            {
                cfg.Seats.Add(new SeatAssignment
                {
                    Column = col,
                    Row = row,
                    StudentKey = students[i].Key,
                    StudentName = students[i].Name
                });
                i++;
            }
        }
        cfg.Normalize();
    }

    /// <summary>在现有座位上执行一次轮换（先整体换列，再排内轮换）。</summary>
    public static void ApplyRotation(SeatChartSettings cfg)
    {
        cfg.Normalize();
        var cols = ParseColumns(cfg.LayoutPattern);
        if (cols.Count == 0) return;
        var byGrid = new Dictionary<(int Col, int Row), SeatAssignment>();
        foreach (var s in cfg.Seats)
        {
            if (s.Column < 0 || s.Column >= cols.Count || s.Row < 0 || s.Row >= cfg.RowCount) continue;
            byGrid[(s.Column, s.Row)] = s;
        }

        var rotated = new Dictionary<(int Col, int Row), SeatAssignment>();
        foreach (var kv in byGrid)
        {
            var col = kv.Key.Col;
            var row = kv.Key.Row;
            var s = kv.Value;

            if (cfg.ColumnDirection == SeatOverallDirection.Right)
                col = (col + 1 + cols.Count) % cols.Count;
            else if (cfg.ColumnDirection == SeatOverallDirection.Left)
                col = (col - 1 + cols.Count) % cols.Count;

            if (cfg.RowMode == SeatRowMode.Overall)
            {
                var delta = cfg.RowDirection == SeatRowDirection.Backward ? 1 : -1;
                row = ((row + delta) % cfg.RowCount + cfg.RowCount) % cfg.RowCount;
            }
            else if (cfg.RowMode == SeatRowMode.Front3Back4)
            {
                var delta = cfg.RowDirection == SeatRowDirection.Backward ? 1 : -1;
                if (row < 3 && cfg.RowCount >= 3)
                    row = ((row + delta) % 3 + 3) % 3;
                else if (row >= 3 && cfg.RowCount > 3)
                {
                    var count = cfg.RowCount - 3;
                    row = 3 + (((row - 3 + delta) % count + count) % count);
                }
            }

            s.Column = col;
            s.Row = row;
            rotated[(col, row)] = s;
        }

        cfg.Seats = rotated.Values
            .OrderBy(s => s.Row).ThenBy(s => s.Column)
            .ToList();
        cfg.LastRotationDate = null; // 由调用方写入“今天”
    }

    public static SeatAssignment? FindSeat(SeatChartSettings cfg, int col, int row)
        => cfg.Seats.FirstOrDefault(s => s.Column == col && s.Row == row);

    public static GuardianSeatAssignment? FindGuardian(SeatChartSettings cfg, string side, int slot)
        => cfg.GuardianSeats.FirstOrDefault(s => s.Side == side && s.Slot == slot);

    public static void SetSeat(SeatChartSettings cfg, int col, int row, string key, string name)
    {
        cfg.Seats.RemoveAll(s => s.Column == col && s.Row == row);
        if (!string.IsNullOrWhiteSpace(key))
        {
            cfg.Seats.Add(new SeatAssignment { Column = col, Row = row, StudentKey = key, StudentName = name });
        }
    }

    public static void SwapSeats(SeatChartSettings cfg, SeatAssignment a, SeatAssignment b)
    {
        (a.StudentKey, b.StudentKey) = (b.StudentKey, a.StudentKey);
        (a.StudentName, b.StudentName) = (b.StudentName, a.StudentName);
    }

    public static void ClearSeat(SeatChartSettings cfg, int col, int row)
    {
        cfg.Seats.RemoveAll(s => s.Column == col && s.Row == row);
    }

    public static string Display(SeatAssignment? s, string fallback = "")
        => s is null || string.IsNullOrWhiteSpace(s.StudentName) ? fallback : s.StudentName;

    public static DateOnly WeekMonday(DateOnly date)
        => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    public static bool IsReminderDay(SeatChartSettings cfg, DateOnly date, DateOnly? fallbackAnchor = null)
    {
        if (!cfg.ReminderEnabled || cfg.ReminderMode == SeatReminderMode.Off) return false;
        if (date.DayOfWeek != cfg.ReminderDay) return false;
        var anchor = cfg.ReminderAnchorDate ?? fallbackAnchor;
        if (anchor is null) return false;
        var anchorMonday = WeekMonday(anchor.Value);
        var dateMonday = WeekMonday(date);
        var weeks = (dateMonday.DayNumber - anchorMonday.DayNumber) / 7;
        if (weeks < 0) return false;
        switch (cfg.ReminderMode)
        {
            case SeatReminderMode.EveryWeek:
                return true;
            case SeatReminderMode.OddWeeks:
                return weeks % 2 == 0;
            case SeatReminderMode.EvenWeeks:
                return weeks % 2 == 1;
            case SeatReminderMode.FixedInterval:
                return weeks % Math.Max(1, cfg.ReminderIntervalWeeks) == 0;
            default:
                return false;
        }
    }

    public static bool ShouldShowReminder(SeatChartSettings cfg, DateOnly today, DateOnly? fallbackAnchor = null)
    {
        if (!IsReminderDay(cfg, today, fallbackAnchor)) return false;
        return cfg.LastRotationDate != today;
    }

    public static string ReminderText(SeatChartSettings cfg, DateOnly today, DateOnly? fallbackAnchor = null)
    {
        if (!ShouldShowReminder(cfg, today, fallbackAnchor)) return "";
        return "换座位 · 点这里";
    }

    public static string DescribeReminder(SeatChartSettings cfg)
    {
        if (!cfg.ReminderEnabled || cfg.ReminderMode == SeatReminderMode.Off) return "未开启";
        var day = cfg.ReminderDay switch
        {
            DayOfWeek.Monday => "周一", DayOfWeek.Tuesday => "周二", DayOfWeek.Wednesday => "周三",
            DayOfWeek.Thursday => "周四", DayOfWeek.Friday => "周五", DayOfWeek.Saturday => "周六",
            _ => "周日"
        };
        var freq = cfg.ReminderMode switch
        {
            SeatReminderMode.EveryWeek => "每周",
            SeatReminderMode.OddWeeks => "单周",
            SeatReminderMode.EvenWeeks => "双周",
            SeatReminderMode.FixedInterval => $"每{Math.Max(1, cfg.ReminderIntervalWeeks)}周",
            _ => ""
        };
        return $"{freq}{day}";
    }

    public static SeatChartSettings CloneSnapshot(SeatChartSettings cfg)
    {
        var json = JsonSerializer.Serialize(cfg);
        return JsonSerializer.Deserialize<SeatChartSettings>(json) ?? cfg.Clone();
    }
}
