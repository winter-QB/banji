using System.IO.Compression;
using System.Xml.Linq;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Duty;
using ClassPilot.Core.Grouping;
using ClassPilot.Core.Growth;
using ClassPilot.Core.IO;
using ClassPilot.Core.Models;
using ClassPilot.Core.Rosters;
using ClassPilot.Core.Seating;

namespace ClassPilot.Tests;

/// <summary>
/// v1.15 花名册/座位/分组/值日域回归测试（纯逻辑/存储，不弹窗口、不依赖网络与真实时间）。
/// 对应任务树 B2：D8–D21。
/// </summary>
public static class RegressionV115Domain
{
    private static readonly DateTime FixedNow = new(2026, 12, 26, 9, 0, 0);

    // =========================================================================
    // D8 座位表撤销：快照只含座位安排
    // =========================================================================

    [ClassPilotTest]
    public static void 座位撤销_快照只还原座位安排_不回滚提醒讲台护法开关()
    {
        var cfg = new SeatChartSettings
        {
            RosterId = "r1",
            LayoutPattern = "12|34",
            RowCount = 2,
            ColumnDirection = SeatOverallDirection.Right,
            RowMode = SeatRowMode.Overall,
            RowDirection = SeatRowDirection.Backward,
            ReminderEnabled = true,
            ReminderMode = SeatReminderMode.FixedInterval,
            ReminderIntervalWeeks = 3,
            PodiumAtBottom = false,
            LeftGuardianEnabled = true,
            LeftGuardianCount = 2,
            RightGuardianEnabled = false,
            Seats = new List<SeatAssignment>
            {
                new() { Column = 0, Row = 0, StudentKey = "A", StudentName = "甲" },
                new() { Column = 1, Row = 0, StudentKey = "B", StudentName = "乙" }
            },
            GuardianSeats = new List<GuardianSeatAssignment>
            {
                new() { Side = "left", Slot = 0, StudentKey = "G", StudentName = "护法" }
            }
        };

        // 压栈
        var snapshot = SeatArrangementSnapshot.Capture(cfg);

        // 之后修改座位安排 + 修改偏好（偏好不进撤销栈）
        cfg.Seats = new List<SeatAssignment>
        {
            new() { Column = 3, Row = 1, StudentKey = "C", StudentName = "丙" }
        };
        cfg.GuardianSeats.Clear();
        cfg.LayoutPattern = "1234";
        cfg.RowCount = 3;
        cfg.ColumnDirection = SeatOverallDirection.None;
        cfg.RowMode = SeatRowMode.Front3Back4;
        cfg.ReminderEnabled = false;
        cfg.ReminderMode = SeatReminderMode.EveryWeek;
        cfg.ReminderIntervalWeeks = 7;
        cfg.PodiumAtBottom = true;
        cfg.LeftGuardianEnabled = false;
        cfg.LeftGuardianCount = 0;
        cfg.RightGuardianEnabled = true;
        cfg.RightGuardianCount = 1;

        // 撤销：只还原座位安排
        snapshot.RestoreTo(cfg);

        Assert.Equal("r1", cfg.RosterId);
        Assert.Equal("12|34", cfg.LayoutPattern);
        Assert.Equal(2, cfg.RowCount);
        Assert.Equal(SeatOverallDirection.Right, cfg.ColumnDirection);
        Assert.Equal(SeatRowMode.Overall, cfg.RowMode);
        Assert.Equal(SeatRowDirection.Backward, cfg.RowDirection);
        Assert.Equal(2, cfg.Seats.Count);
        Assert.Equal("A", cfg.Seats[0].StudentKey);
        Assert.Equal(1, cfg.GuardianSeats.Count);
        Assert.Equal("G", cfg.GuardianSeats[0].StudentKey);

        // 偏好保持“当前值”，没有被快照回滚
        Assert.False(cfg.ReminderEnabled, "提醒开关不应被撤销回滚");
        Assert.Equal(SeatReminderMode.EveryWeek, cfg.ReminderMode);
        Assert.Equal(7, cfg.ReminderIntervalWeeks);
        Assert.True(cfg.PodiumAtBottom, "讲台方向不应被撤销回滚");
        Assert.False(cfg.LeftGuardianEnabled, "护法开关不应被撤销回滚");
        Assert.True(cfg.RightGuardianEnabled);
        Assert.Equal(1, cfg.RightGuardianCount);

        // 快照里的座位是深拷贝：改回去的座位对象不影响快照本身
        cfg.Seats[0].StudentName = "改";
        Assert.Equal("甲", snapshot.Seats[0].StudentName);
    }

    // =========================================================================
    // D9 座位算法 / 导出
    // =========================================================================

    private static SeatChartSettings MakeSeatConfig(string layout, int rows, int studentCount = -1)
    {
        var cfg = new SeatChartSettings { LayoutPattern = layout, RowCount = rows };
        var students = Enumerable.Range(1, studentCount < 0 ? 40 : studentCount)
            .Select(i => ($"S{i:00}", $"学生{i:00}"))
            .ToList();
        SeatChartLogic.FillFromRoster(cfg, students);
        return cfg;
    }

    [ClassPilotTest]
    public static void 座位轮换_左右换列只在同一桌组内循环_不跨过道()
    {
        // 布局 6|54|32|1：组内列 [6] [5,4] [3,2] [1]；向右换列：5→4、4→5，3→2、2→3，单列组不动
        var cfg = MakeSeatConfig("6|54|32|1", 2);
        cfg.ColumnDirection = SeatOverallDirection.Right;
        var before = cfg.Seats.ToDictionary(s => (s.Column, s.Row), s => s.StudentKey);
        SeatChartLogic.ApplyRotation(cfg);

        var columnCount = SeatChartLogic.ParseColumns("6|54|32|1").Count;
        foreach (var group in new[] { new[] { 1, 2 }, new[] { 3, 4 } })
        {
            var a = group[0];
            var b = group[1];
            for (var row = 0; row < 2; row++)
            {
                // 向右轮换：原 a 列的学生到 b 列，原 b 列的学生到 a 列
                Assert.Equal(before[(a, row)], SeatChartLogic.FindSeat(cfg, b, row)!.StudentKey, $"第 {a + 1} 列的学生应换到第 {b + 1} 列");
                Assert.Equal(before[(b, row)], SeatChartLogic.FindSeat(cfg, a, row)!.StudentKey, $"第 {b + 1} 列的学生应换到第 {a + 1} 列");
            }
        }
        for (var row = 0; row < 2; row++)
        {
            Assert.Equal(before[(0, row)], SeatChartLogic.FindSeat(cfg, 0, row)!.StudentKey, "单独一列的桌组不换列");
            Assert.Equal(before[(columnCount - 1, row)], SeatChartLogic.FindSeat(cfg, columnCount - 1, row)!.StudentKey, "单独一列的桌组不换列");
        }
        // 换列后每个学生仍在自己原来的桌组内
        var cols = SeatChartLogic.ParseColumns(cfg.LayoutPattern);
        foreach (var s in cfg.Seats)
        {
            // 用学生编号反推原列号（FillFromRoster 按列顺序依次编号）
            var originalIndex = int.Parse(s.StudentKey[1..]) - 1;
            var originalGroup = SeatChartLogic.ParseColumns("6|54|32|1")[originalIndex % columnCount].GroupIndex;
            Assert.Equal(originalGroup, cols[s.Column].GroupIndex, "换列不能把学生换到其他桌组（跨过道）");
        }

        // 三列一组内向左换列：123 的左移是 1→3、2→1、3→2
        var wide = MakeSeatConfig("123", 1, 3);
        wide.ColumnDirection = SeatOverallDirection.Left;
        var wideBefore = wide.Seats.ToDictionary(s => s.Column, s => s.StudentKey);
        SeatChartLogic.ApplyRotation(wide);
        Assert.Equal(wideBefore[0], SeatChartLogic.FindSeat(wide, 2, 0)!.StudentKey);
        Assert.Equal(wideBefore[1], SeatChartLogic.FindSeat(wide, 0, 0)!.StudentKey);
        Assert.Equal(wideBefore[2], SeatChartLogic.FindSeat(wide, 1, 0)!.StudentKey);
    }

    [ClassPilotTest]
    public static void 座位规范化_同坐标与同一学生去重保留先出现()
    {
        var cfg = new SeatChartSettings
        {
            LayoutPattern = "12|34",
            RowCount = 2,
            Seats = new List<SeatAssignment>
            {
                new() { Column = 0, Row = 0, StudentKey = "A", StudentName = "甲" }, // 先出现：保留
                new() { Column = 0, Row = 0, StudentKey = "B", StudentName = "乙" }, // 同坐标，丢弃
                new() { Column = 1, Row = 0, StudentKey = "A", StudentName = "甲" }, // 同一学生重复，丢弃
                new() { Column = 1, Row = 1, StudentKey = "C", StudentName = "丙" }, // 保留
                new() { Column = 9, Row = 0, StudentKey = "D", StudentName = "丁" }, // 越界，丢弃
                new() { Column = 2, Row = 0, StudentKey = "", StudentName = "" }     // 空记录，丢弃
            },
            GuardianSeats = new List<GuardianSeatAssignment>
            {
                new() { Side = "left", Slot = 0, StudentKey = "G1", StudentName = "护一" }, // 保留
                new() { Side = "left", Slot = 0, StudentKey = "G2", StudentName = "护二" }, // 同槽位，丢弃
                new() { Side = "right", Slot = 0, StudentKey = "G1", StudentName = "护一" }, // 同一学生重复，丢弃
                new() { Side = "right", Slot = 1, StudentKey = "G3", StudentName = "护三" }, // 保留
                new() { Side = "middle", Slot = 0, StudentKey = "G4", StudentName = "护四" } // 非法侧，丢弃
            }
        };
        cfg.Normalize();

        Assert.Equal(2, cfg.Seats.Count);
        Assert.Equal("A", SeatChartLogic.FindSeat(cfg, 0, 0)!.StudentKey);
        Assert.Equal("C", SeatChartLogic.FindSeat(cfg, 1, 1)!.StudentKey);
        Assert.Equal(1, cfg.Seats.Count(s => s.StudentKey == "A"));
        Assert.Equal(2, cfg.GuardianSeats.Count);
        Assert.Equal("G1", SeatChartLogic.FindGuardian(cfg, "left", 0)!.StudentKey);
        Assert.Equal("G3", SeatChartLogic.FindGuardian(cfg, "right", 1)!.StudentKey);
        Assert.Null(SeatChartLogic.FindGuardian(cfg, "right", 0));
    }

    [ClassPilotTest]
    public static void 座位轮换_前三排后四排在总排数不超过3时的边界()
    {
        // 2 排：整体两排循环（不再因为 RowCount < 3 而完全不轮换）
        var two = MakeSeatConfig("12", 2, 4);
        two.RowMode = SeatRowMode.Front3Back4;
        two.RowDirection = SeatRowDirection.Backward;
        SeatChartLogic.ApplyRotation(two);
        Assert.Equal("S03", SeatChartLogic.FindSeat(two, 0, 0)!.StudentKey, "第 0 排学生后移 1 排到第 1 排（原第 1 排的 S03 到第 0 排）");
        Assert.Equal("S01", SeatChartLogic.FindSeat(two, 0, 1)!.StudentKey);

        // 1 排：等价于不动
        var one = MakeSeatConfig("12", 1, 2);
        one.RowMode = SeatRowMode.Front3Back4;
        SeatChartLogic.ApplyRotation(one);
        Assert.Equal("S01", SeatChartLogic.FindSeat(one, 0, 0)!.StudentKey);
        Assert.Equal("S02", SeatChartLogic.FindSeat(one, 1, 0)!.StudentKey);

        // 3 排：前三排内部循环
        var three = MakeSeatConfig("1", 3, 3);
        three.RowMode = SeatRowMode.Front3Back4;
        three.RowDirection = SeatRowDirection.Backward;
        SeatChartLogic.ApplyRotation(three);
        Assert.Equal("S03", SeatChartLogic.FindSeat(three, 0, 0)!.StudentKey);
        Assert.Equal("S01", SeatChartLogic.FindSeat(three, 0, 1)!.StudentKey);
        Assert.Equal("S02", SeatChartLogic.FindSeat(three, 0, 2)!.StudentKey);

        // 5 排：前 3 排一组、后 2 排一组，各自内部循环
        var five = MakeSeatConfig("1", 5, 5);
        five.RowMode = SeatRowMode.Front3Back4;
        five.RowDirection = SeatRowDirection.Backward;
        SeatChartLogic.ApplyRotation(five);
        Assert.Equal("S03", SeatChartLogic.FindSeat(five, 0, 0)!.StudentKey);
        Assert.Equal("S01", SeatChartLogic.FindSeat(five, 0, 1)!.StudentKey);
        Assert.Equal("S02", SeatChartLogic.FindSeat(five, 0, 2)!.StudentKey);
        Assert.Equal("S05", SeatChartLogic.FindSeat(five, 0, 3)!.StudentKey);
        Assert.Equal("S04", SeatChartLogic.FindSeat(five, 0, 4)!.StudentKey);
    }

    [ClassPilotTest]
    public static void 座位导出_讲台在下时行高按实际物理行_座位样式旋转180度()
    {
        var cfg = new SeatChartSettings
        {
            LayoutPattern = "12|3",
            RowCount = 3,
            PodiumAtBottom = true,
            Seats = new List<SeatAssignment>
            {
                new() { Column = 0, Row = 0, StudentKey = "A", StudentName = "甲" },
                new() { Column = 1, Row = 0, StudentKey = "B", StudentName = "乙" },
                new() { Column = 2, Row = 2, StudentKey = "C", StudentName = "丙" }
            }
        };
        using var ws = new TempWorkspace();
        var bottom = ws.File("seat-bottom.xlsx");
        SeatChartExporter.Export(cfg, bottom);
        var doc = LoadSheetXml(bottom);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        var rows = doc.Root!.Element(ns + "sheetData")!.Elements(ns + "row").ToList();
        Assert.Equal(4, rows.Count, "3 排学生 + 1 行讲台");
        Assert.Equal("50.0", rows[0].Attribute("ht")!.Value, "讲台在下时第 1 行是学生行，行高 50");
        Assert.Equal("50.0", rows[1].Attribute("ht")!.Value);
        Assert.Equal("50.0", rows[2].Attribute("ht")!.Value);
        Assert.Equal("42.0", rows[3].Attribute("ht")!.Value, "讲台在下时讲台在最后一行，行高 42");

        // 位置：讲台在下时“第 1 排（离讲台最近）”在纸张最下面（第 3 行）；第 3 排在最上面（第 1 行）
        // 第 1 排：甲在 A3、乙在 B3；第 3 排：丙在第 3 列（组 2）前有过道空列 C，座位在 D 列第 1 行
        Assert.Equal("丙", CellText(rows[0], "D1", ns), "第 3 排学生在第 1 行、D 列");
        Assert.Equal("甲", CellText(rows[2], "A3", ns), "第 1 排学生（离讲台最近）在第 3 行、A 列");
        Assert.Equal("乙", CellText(rows[2], "B3", ns));
        Assert.Equal("讲 台", CellText(rows[3], "A4", ns));
        Assert.True(string.IsNullOrEmpty(CellText(rows[2], "C3", ns)), "过道列不写学生");
        Assert.Equal("3.0", doc.Root!.Element(ns + "cols")!.Elements(ns + "col").ElementAt(2).Attribute("width")!.Value, "C 列是过道，宽 3.0");

        // 倒转样式：座位/护法单元格样式 s=3（textRotation=180），讲台样式 s=1
        Assert.Equal("3", CellStyle(rows[2], "A3", ns));
        Assert.Equal("3", CellStyle(rows[0], "D1", ns));
        Assert.Equal("1", CellStyle(rows[3], "A4", ns));

        // 对照：讲台在上时第 1 行是讲台（42），其余学生行 50，座位样式 s=2
        cfg.PodiumAtBottom = false;
        var top = ws.File("seat-top.xlsx");
        SeatChartExporter.Export(cfg, top);
        var topRows = LoadSheetXml(top).Root!.Element(ns + "sheetData")!.Elements(ns + "row").ToList();
        Assert.Equal("42.0", topRows[0].Attribute("ht")!.Value);
        Assert.Equal("50.0", topRows[1].Attribute("ht")!.Value);
        Assert.Equal("讲 台", CellText(topRows[0], "A1", ns));
        Assert.Equal("甲", CellText(topRows[1], "A2", ns));
        Assert.Equal("2", CellStyle(topRows[1], "A2", ns));
    }

    private static XDocument LoadSheetXml(string xlsxPath)
    {
        using var zip = ZipFile.OpenRead(xlsxPath);
        using var stream = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        return XDocument.Load(stream);
    }

    private static string? CellText(XElement row, string reference, XNamespace ns)
    {
        var c = row.Elements(ns + "c").FirstOrDefault(x => x.Attribute("r")?.Value == reference);
        return c?.Element(ns + "is")?.Element(ns + "t")?.Value;
    }

    private static string? CellStyle(XElement row, string reference, XNamespace ns)
        => row.Elements(ns + "c").FirstOrDefault(x => x.Attribute("r")?.Value == reference)?.Attribute("s")?.Value;

    // =========================================================================
    // D10 花名册编辑副本隔离
    // =========================================================================

    [ClassPilotTest]
    public static void 花名册编辑副本_Clone深拷贝且保存前不渗漏()
    {
        using var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        var svc = new RosterService(settings, ws.File("rosters.json"), () => FixedNow);
        var created = svc.CreateManual("高一(1)班", new[]
        {
            new Student { Id = "20260101", Name = "王浩然", Score = 95 },
            new Student { Id = "20260102", Name = "李思远", Score = 88 }
        });
        svc.AddPoints(created.Id, "20260101", 3);

        // 编辑副本（RosterWindow.LoadDetail 的行为）
        var copy = svc.Get(created.Id)!.SortedStudents().Select(s => s.Clone()).ToList();
        copy[0].Name = "未保存的新名字";
        copy[0].Score = 10;

        // 未保存：服务内部/重新读取仍是原值
        var fromService = svc.Get(created.Id)!;
        Assert.Equal("王浩然", fromService.Students[0].Name, "未保存的副本编辑不能渗漏到服务内部对象");
        Assert.Equal<double?>(95, fromService.Students[0].Score);

        // 模拟“保存修改”：按原始顺序组装新列表后 Update
        fromService.Students = fromService.Students
            .Select(s => s.Key == "20260101" ? copy[0] : s.Clone())
            .ToList();
        svc.Update(fromService);
        var saved = svc.Get(created.Id)!;
        Assert.Equal("未保存的新名字", saved.Students[0].Name, "点击保存后修改应落盘生效");
        Assert.Equal<double?>(10, saved.Students[0].Score);
        Assert.Equal(3, saved.Students[0].Points, "保存学生信息不应丢积分");

        // 重新加载确认真的写进了文件
        var reloaded = new RosterService(settings, ws.File("rosters.json"), () => FixedNow);
        Assert.Equal("未保存的新名字", reloaded.Get(created.Id)!.Students[0].Name);
    }

    // =========================================================================
    // D11 表头/姓名/成绩识别 + 长姓名支持
    // =========================================================================

    [ClassPilotTest]
    public static void 导入识别_学生成绩识别为成绩列而不是姓名()
    {
        Assert.Equal(RosterColumnKind.Score, RosterImportAnalyzer.MatchHeaderCell("学生成绩"));
        Assert.Equal(RosterColumnKind.Score, RosterImportAnalyzer.MatchHeaderCell("学生分数"));
        Assert.Equal(RosterColumnKind.Score, RosterImportAnalyzer.MatchHeaderCell("语文成绩"));
        Assert.Equal(RosterColumnKind.Score, RosterImportAnalyzer.MatchHeaderCell("成绩"));
        Assert.Equal(RosterColumnKind.Score, RosterImportAnalyzer.MatchHeaderCell("总分"));
        Assert.Equal(RosterColumnKind.Name, RosterImportAnalyzer.MatchHeaderCell("学生姓名"));
        Assert.Equal(RosterColumnKind.Name, RosterImportAnalyzer.MatchHeaderCell("姓名"));
        Assert.Equal(RosterColumnKind.Name, RosterImportAnalyzer.MatchHeaderCell("学生"));
        Assert.Equal(RosterColumnKind.StudentId, RosterImportAnalyzer.MatchHeaderCell("学生学号"));
        Assert.Equal(RosterColumnKind.StudentId, RosterImportAnalyzer.MatchHeaderCell("学号"));
        Assert.Equal(RosterColumnKind.Unknown, RosterImportAnalyzer.MatchHeaderCell("分组"), "“分组”不能因为含“分”被当成成绩列");
        Assert.Equal(RosterColumnKind.Unknown, RosterImportAnalyzer.MatchHeaderCell("95分"), "数据形态的“95分”不是表头");
        Assert.Equal(RosterColumnKind.Unknown, RosterImportAnalyzer.MatchHeaderCell("20260101"));

        var sheet = MakeSheet(
            new[] { "学号", "姓名", "学生成绩" },
            new[] { "20260101", "王浩然", "95" },
            new[] { "20260102", "李思远", "88" });
        var analysis = RosterImportAnalyzer.Analyze(sheet);
        Assert.Equal(0, analysis.HeaderRow);
        Assert.Equal(0, analysis.IdColumn);
        Assert.Equal(1, analysis.NameColumn);
        Assert.Equal(2, analysis.ScoreColumn, "“学生成绩”必须映射到成绩列");
    }

    [ClassPilotTest]
    public static void 导入识别_数据行仅命中分字不会被误判为表头()
    {
        // 没有表头，第三列数据是“分”字；不能把第 1 行数据当表头
        var sheet = MakeSheet(
            new[] { "20260101", "王浩然", "分" },
            new[] { "20260102", "李思远", "分" },
            new[] { "20260103", "张雨桐", "分" });
        var analysis = RosterImportAnalyzer.Analyze(sheet);
        Assert.Equal(-1, analysis.HeaderRow, "仅命中“分”的数据行不能当表头");
        Assert.Equal(0, analysis.IdColumn);
        Assert.Equal(1, analysis.NameColumn);
        Assert.Null(analysis.ScoreColumn, "“分”不是数值，不应识别为成绩列");

        // 分数带“分”字的数据行也不应被当表头
        var sheet2 = MakeSheet(
            new[] { "20260101", "王浩然", "95分" },
            new[] { "20260102", "李思远", "88分" });
        Assert.Equal(-1, RosterImportAnalyzer.Analyze(sheet2).HeaderRow);
        Assert.Equal(1, RosterImportAnalyzer.Analyze(sheet2).NameColumn);

        // 无表头 + 长姓名 + 学号 + 成绩：姓名/学号/成绩各自归位
        var sheet3 = MakeSheet(
            new[] { "20260101", "阿卜杜勒热合曼买买提", "95" },
            new[] { "20260102", "爱新觉罗玄烨玄烨玄烨", "88" },
            new[] { "20260103", "John Smith", "76" },
            new[] { "20260104", "Mary Jane Watson", "61" });
        var a3 = RosterImportAnalyzer.Analyze(sheet3);
        Assert.Equal(-1, a3.HeaderRow);
        Assert.Equal(0, a3.IdColumn, "纯数字学号列应识别为学号");
        Assert.Equal(1, a3.NameColumn, "长中文名/英文名混排列应识别为姓名，不能被学号/成绩列抢占");
        Assert.Equal(2, a3.ScoreColumn);
    }

    [ClassPilotTest]
    public static void 姓名判定_长短中文名少数民族名英文名连字符撇号带音标()
    {
        // 1 字、普通、5 字、10 字、15 字中文名
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("李"));
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("王浩然"));
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("欧阳娜娜娜娜"));
        var ten = new string('张', 10);
        var fifteen = "阿卜杜" + new string('热', 9) + "买买提"; // 3 + 9 + 3 = 15 个汉字
        Assert.Equal(15, fifteen.Length);
        Assert.True(RosterImportAnalyzer.LooksLikePersonName(ten), "10 字中文名应接受");
        Assert.True(RosterImportAnalyzer.LooksLikePersonName(fifteen), "15 字中文名应接受");

        // 带间隔号的少数民族长名
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("阿依古丽·买买提江"));
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("阿卜杜勒·热合曼·买买提"));
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("买买提•艾力"));
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("爱新觉罗·玄烨"));

        // 英文全名（含空格）、带音标、连字符、撇号、缩写点
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("John Smith"));
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("Mary Jane Watson"));
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("José García"));
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("Müller"));
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("O'Brien"));
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("Jean-Luc Picard"));
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("J. K. Rowling"));
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("张三（大）"), "姓名里允许常见括号");
        Assert.True(RosterImportAnalyzer.LooksLikePersonName("李四(小名)"));

        // 纯数字 / 数字为主 / 学号 / 成绩形态 / 备注句子 / 多余分隔符 / 超长
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("20260101"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("95"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("95分"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("成绩95"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("学号20260101"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("张三12345"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("12345张三"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("张三12"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("阿卜杜勒··热合曼"), "间隔号分段不能有空段");
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("·张三"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("张三·"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("张三，李四"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("张三!"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("2026-01-01"));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName("   "));
        Assert.False(RosterImportAnalyzer.LooksLikePersonName(new string('张', 31)), "超过 30 字符不参与自动姓名推断");
    }

    [ClassPilotTest]
    public static void 导入_CSV与XLSX长姓名逐行完整保留_不被截断()
    {
        using var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        var svc = new RosterService(settings, ws.File("rosters.json"), () => FixedNow);

        var names = new[]
        {
            "欧阳娜娜娜娜",                    // 6 字
            new string('张', 10),             // 10 字
            "阿卜杜" + new string('热', 9) + "买买提", // 15 字
            "阿依古丽·买买提江",              // 带 · 的少数民族名
            "阿卜杜勒·热合曼·买买提",
            "John Smith",                     // 英文全名带空格
            "Mary Jane Watson",
            "O'Brien",                        // 撇号
            "Jean-Luc Picard",                // 连字符
            "José García"                     // 带音标
        };

        var csv = ws.File("长姓名.csv");
        var sb = new StringBuilder();
        sb.AppendLine("学号,姓名,学生成绩");
        for (var i = 0; i < names.Length; i++)
            sb.AppendLine($"{20260101 + i},{names[i]},{95 - i}");
        File.WriteAllText(csv, sb.ToString(), new UTF8Encoding(true));

        var preview = svc.PreviewImport(csv);
        Assert.Equal(0, preview.SuggestedHeaderRow);
        Assert.Equal(0, preview.SuggestedIdColumn);
        Assert.Equal(1, preview.SuggestedNameColumn);
        Assert.Equal(2, preview.SuggestedScoreColumn, "“学生成绩”应识别为成绩列");

        var csvRoster = svc.Import(csv, new RosterImportOptions
        {
            RosterName = "CSV长姓名",
            HeaderRow = preview.SuggestedHeaderRow,
            IdColumn = preview.SuggestedIdColumn,
            NameColumn = preview.SuggestedNameColumn,
            ScoreColumn = preview.SuggestedScoreColumn
        });
        Assert.Equal(names.Length, csvRoster.Students.Count);
        for (var i = 0; i < names.Length; i++)
        {
            Assert.Equal(names[i], csvRoster.Students[i].Name, $"CSV 第 {i + 1} 个姓名必须原样保留（不截断、不按字数过滤）");
            Assert.Equal((20260101 + i).ToString(), csvRoster.Students[i].Id);
            Assert.Equal<double?>(95 - i, csvRoster.Students[i].Score);
        }

        // XLSX 走同一套：Preview + Import 完整保留姓名
        var xlsx = ws.File("长姓名.xlsx");
        var rows = new List<string[]> { new[] { "学号", "姓名", "学生成绩" } };
        for (var i = 0; i < names.Length; i++)
            rows.Add(new[] { (20260101 + i).ToString(), names[i], (95 - i).ToString() });
        CreateXlsx(xlsx, ("学生名单", rows.ToArray()));

        var xPreview = svc.PreviewImport(xlsx);
        Assert.Equal(0, xPreview.SuggestedHeaderRow);
        Assert.Equal(1, xPreview.SuggestedNameColumn);
        Assert.Equal(2, xPreview.SuggestedScoreColumn);
        var xRoster = svc.Import(xlsx, new RosterImportOptions
        {
            RosterName = "XLSX长姓名",
            SheetName = xPreview.SuggestedSheet,
            HeaderRow = xPreview.SuggestedHeaderRow,
            IdColumn = xPreview.SuggestedIdColumn,
            NameColumn = xPreview.SuggestedNameColumn,
            ScoreColumn = xPreview.SuggestedScoreColumn
        });
        Assert.Equal(names.Length, xRoster.Students.Count);
        for (var i = 0; i < names.Length; i++)
        {
            Assert.Equal(names[i], xRoster.Students[i].Name, $"XLSX 第 {i + 1} 个姓名必须原样保留");
            Assert.Equal<double?>(95 - i, xRoster.Students[i].Score);
        }

        // 只映射姓名列（不映射学号/成绩）时，长姓名同样不截断
        var nameOnly = svc.Import(csv, new RosterImportOptions { RosterName = "只导姓名", HeaderRow = 0, NameColumn = 1 });
        Assert.Equal(names.Length, nameOnly.Students.Count);
        for (var i = 0; i < names.Length; i++)
            Assert.Equal(names[i], nameOnly.Students[i].Name, $"只导姓名时第 {i + 1} 个姓名必须原样保留");
    }

    [ClassPilotTest]
    public static void 导入识别_无表头时纯数字学号与成绩列不被误判为姓名()
    {
        // 只有学号 + 成绩（没有姓名列）：不能因为姓名放宽而把学号/成绩当姓名
        var noName = MakeSheet(
            new[] { "20260101", "95" },
            new[] { "20260102", "88" },
            new[] { "20260103", "76" },
            new[] { "20260104", "61" });
        var a1 = RosterImportAnalyzer.Analyze(noName);
        Assert.Null(a1.NameColumn, "纯数字学号/成绩列都不应识别为姓名");
        Assert.Equal(0, a1.IdColumn);
        Assert.Equal(1, a1.ScoreColumn);

        // 带姓名列时：学号、姓名、成绩三列各归其位
        var withName = MakeSheet(
            new[] { "20260101", "王浩然", "95" },
            new[] { "20260102", "李思远", "88" },
            new[] { "20260103", "张雨桐", "76" });
        var a2 = RosterImportAnalyzer.Analyze(withName);
        Assert.Equal(0, a2.IdColumn);
        Assert.Equal(1, a2.NameColumn);
        Assert.Equal(2, a2.ScoreColumn);

        // 成绩范围放宽到 0..1000（如 750 分制），长纯数字（学号）仍被排除
        var wide = MakeSheet(
            new[] { "20260101", "王浩然", "750" },
            new[] { "20260102", "李思远", "820.5" },
            new[] { "20260103", "张雨桐", "1000" });
        var a3 = RosterImportAnalyzer.Analyze(wide);
        Assert.Equal(2, a3.ScoreColumn, "0..1000 的合理成绩应能推断为成绩列");
        Assert.Equal(0, a3.IdColumn);
        Assert.Equal(1, a3.NameColumn);

        // 只有“学号 + 序号”时，连续序号列不应被当成成绩列
        var idsOnly = MakeSheet(
            new[] { "20260101", "1" },
            new[] { "20260102", "2" },
            new[] { "20260103", "3" },
            new[] { "20260104", "4" });
        var a4 = RosterImportAnalyzer.Analyze(idsOnly);
        Assert.Equal(0, a4.IdColumn);
        Assert.Null(a4.ScoreColumn, "连续序号列不是成绩列");
    }

    // =========================================================================
    // D15 花名册服务：克隆返回 / Import 去重 / NormalizeRoster
    // =========================================================================

    [ClassPilotTest]
    public static void 花名册服务_返回克隆_外部修改不影响内部_Update后才生效()
    {
        using var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        var svc = new RosterService(settings, ws.File("rosters.json"), () => FixedNow);
        var created = svc.CreateManual("克隆测试班", new[]
        {
            new Student { Id = "20260101", Name = "甲" },
            new Student { Id = "20260102", Name = "乙" }
        });
        svc.SetActive(created.Id);

        created.Students[0].Name = "外部改名";
        Assert.Equal("甲", svc.Get(created.Id)!.Students[0].Name, "CreateManual 返回值修改不应影响服务内部");

        var fromGet = svc.Get(created.Id)!;
        fromGet.Name = "Get改名";
        fromGet.Students[0].Points = 999;
        fromGet.Students.Clear();
        Assert.Equal("克隆测试班", svc.Get(created.Id)!.Name, "Get 返回值修改不应影响服务内部");
        Assert.Equal(2, svc.Get(created.Id)!.Students.Count);
        Assert.Equal(0, svc.Get(created.Id)!.Students[0].Points);

        svc.Active!.Students[0].Name = "Active改名";
        Assert.Equal("甲", svc.Active!.Students[0].Name, "Active 返回值修改不应影响服务内部");

        var all = svc.Rosters;
        all[0].Name = "列表改名";
        Assert.Equal("克隆测试班", svc.Rosters[0].Name, "Rosters 返回值修改不应影响服务内部");

        // 通过 Update 保存同一个取出的对象才生效（清空显示模式覆盖也要走 Update）
        var toSave = svc.Get(created.Id)!;
        toSave.Name = "保存后的名字";
        toSave.DisplayModeOverride = PickDisplayMode.Name;
        svc.Update(toSave);
        var saved = svc.Get(created.Id)!;
        Assert.Equal("保存后的名字", saved.Name);
        Assert.Equal(PickDisplayMode.Name, saved.DisplayModeOverride);

        var clear = svc.Get(created.Id)!;
        clear.DisplayModeOverride = null;
        svc.Update(clear);
        var reloaded = new RosterService(settings, ws.File("rosters.json"), () => FixedNow);
        Assert.Equal("保存后的名字", reloaded.Get(created.Id)!.Name);
        Assert.Null(reloaded.Get(created.Id)!.DisplayModeOverride, "清空显示模式覆盖后重新加载应为 null");
    }

    [ClassPilotTest]
    public static void 花名册导入_重复学号同名学生去重并给出完整提示()
    {
        using var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        var svc = new RosterService(settings, ws.File("rosters.json"), () => FixedNow);
        var csv = ws.File("重复.csv");
        File.WriteAllText(csv,
            "学号,姓名,成绩\r\n" +
            "20260101,王浩然,95\r\n" +
            "20260101,王浩然,95\r\n" +   // 学号重复 → 跳过（1）
            "20260102,李思远,88\r\n" +
            ",王浩然,60\r\n" +           // 无学号，是第一条无学号的“王浩然” → 保留（旧逻辑 N:王浩然）
            "20260103,,70\r\n" +         // 只有学号也保留
            ",王浩然,66\r\n" +           // 无学号且同名 → 跳过（1）
            ",赵六,77\r\n" +             // 缺学号（有姓名）→ 保留并提示
            ",孙七,50\r\n" +             // 都无学号且同名：先出现者保留
            ",孙七,51\r\n" +             // 都无学号且同名：第二人跳过（2）
            "20260104,王浩然,99\r\n",    // 双胞胎：同名不同学号 → 必须保留，只提示“发现同名”
            new UTF8Encoding(false));

        var preview = svc.PreviewImport(csv);
        var roster = svc.Import(csv, new RosterImportOptions
        {
            HeaderRow = preview.SuggestedHeaderRow,
            IdColumn = preview.SuggestedIdColumn,
            NameColumn = preview.SuggestedNameColumn,
            ScoreColumn = preview.SuggestedScoreColumn
        });

        Assert.Equal(7, roster.Students.Count,
            "去重只针对重复学号、以及“都没有学号”的同名行；同名不同学号（双胞胎）必须保留");
        Assert.Equal(1, roster.Students.Count(s => s.Id == "20260101"));
        Assert.Equal(1, roster.Students.Count(s => s.Id == "20260104"), "同名不同学号的双胞胎第二人不能被丢弃");
        Assert.Equal(3, roster.Students.Count(s => s.Name == "王浩然"), "20260101、20260104 与无学号的王浩然都应保留");
        Assert.True(roster.Students.Any(s => s.Id == "20260103"));
        Assert.True(roster.Students.Any(s => s.Name == "赵六" && s.Id == ""));
        Assert.True(roster.Students.Any(s => s.Name == "王浩然" && s.Id == ""), "无学号但与有学号者同名：旧逻辑按 N:姓名 保留");
        Assert.Equal(1, roster.Students.Count(s => s.Name == "孙七"), "都无学号的同名行只保留先出现的一条");

        Assert.True(svc.LastImportWarnings.Any(w => w.Contains("重复学号") && w.Contains("1")), "应提示跳过 1 行重复学号");
        Assert.True(svc.LastImportWarnings.Any(w => w.Contains("同名且无学号") && w.Contains("2")), "应提示跳过 2 行“同名且无学号”的学生");
        Assert.True(svc.LastImportWarnings.Any(w => w.Contains("同名但学号不同") && w.Contains("1")), "同名不同学号应只提示、不删除");
        Assert.True(svc.LastImportWarnings.Any(w => w.Contains("缺少学号") && w.Contains("3")), "应提示 3 名学生缺少学号");
        Assert.False(svc.LastImportWarnings.Any(w => w.Contains("跳过") && w.Contains("同名但学号不同")), "同名不同学号绝不能计入“跳过”");

        // 重新加载花名册数据也保持去重结果
        var reloaded = new RosterService(settings, ws.File("rosters.json"), () => FixedNow);
        Assert.Equal(7, reloaded.Get(roster.Id)!.Students.Count);
        Assert.True(reloaded.Get(roster.Id)!.Students.Any(s => s.Id == "20260104" && s.Name == "王浩然"));
    }

    [ClassPilotTest]
    public static void 花名册规范化_清理无效与重复键保留先出现()
    {
        using var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        var svc = new RosterService(settings, ws.File("rosters.json"), () => FixedNow);
        var roster = svc.Add(new Roster
        {
            Name = "脏数据",
            Students = new List<Student>
            {
                new() { Id = "20260101", Name = "王浩然" },
                new() { Id = "20260101", Name = "重复学号" },
                new() { Id = "  ", Name = "   " },
                new() { Id = "20260102", Name = " 李思远 " },
                null!
            }
        });

        var loaded = svc.Get(roster.Id)!;
        Assert.Equal(2, loaded.Students.Count, "无效行与重复键应被清理");
        Assert.Equal("王浩然", loaded.Students[0].Name, "重复键保留先出现的一条");
        Assert.Equal("20260102", loaded.Students[1].Id);
        Assert.Equal("李思远", loaded.Students[1].Name, "姓名首尾空白应被清理");

        // 从文件重新加载同样经过 NormalizeRoster
        var reloaded = new RosterService(settings, ws.File("rosters.json"), () => FixedNow);
        Assert.Equal(2, reloaded.Get(roster.Id)!.Students.Count);
    }

    // =========================================================================
    // D16 小组积分：重名小组各自独立
    // =========================================================================

    [ClassPilotTest]
    public static void 小组积分_重名小组按对象独立存储_克隆不共享成员与分数()
    {
        var cfg = new GroupScoreSettings
        {
            RosterId = "r1",
            Groups = new List<GroupScoreItem>
            {
                new() { Name = "同名组", Score = 1, Members = new List<string> { "甲" } },
                new() { Name = "同名组", Score = 2, Members = new List<string> { "乙" } }
            }
        };
        cfg.Normalize();
        Assert.Equal(2, cfg.Groups.Count);

        // 按对象/索引修改：第 2 个“同名组”加分不影响第 1 个
        var second = cfg.Groups[1];
        second.Score += 5;
        Assert.Equal(1, cfg.Groups[0].Score);
        Assert.Equal(7, cfg.Groups[1].Score);

        var copy = cfg.Clone();
        copy.Groups[0].Members.Add("丙");
        copy.Groups[0].Score += 10;
        Assert.Equal(1, cfg.Groups[0].Score, "Clone 后修改分数不应影响原配置");
        Assert.Equal(1, cfg.Groups[0].Members.Count, "Clone 后修改成员不应影响原配置");
        Assert.Equal(7, cfg.Groups[1].Score);
    }

    // =========================================================================
    // D17/D20 分组：12 组上限、人数差 ≤1、无成绩平均分口径
    // =========================================================================

    [ClassPilotTest]
    public static void 分组_上限12组_30人4组与6组人数差不超过1()
    {
        using var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        var svc = new RosterService(settings, ws.File("rosters.json"), () => FixedNow);
        var students = Enumerable.Range(1, 30)
            .Select(i => new Student { Id = (20260101 + i).ToString(), Name = $"学生{i:00}", Score = 100 - i })
            .ToList();
        var roster = svc.CreateManual("分组班", students);
        svc.SetActive(roster.Id);
        var grouping = new GroupingService(svc, () => FixedNow);

        foreach (var count in new[] { 2, 4, 6, 8, 12 })
        {
            var result = grouping.Group(new GroupingOptions { GroupCount = count, BalanceByScore = true }, roster.Id);
            Assert.Equal(count, result.Groups.Count, $"请求 {count} 组应生成 {count} 组");
            Assert.Equal(30, result.Groups.Sum(g => g.Students.Count), "全员覆盖");
            Assert.Equal(30, result.Groups.SelectMany(g => g.Students).Select(s => s.Key).Distinct().Count(), "不能重复");
            var counts = result.Groups.Select(g => g.Students.Count).ToList();
            Assert.True(counts.Max() - counts.Min() <= 1,
                $"{count} 组时人数差应 ≤1（实际 {string.Join("/", counts)}）—— 当前“端点停一拍”的分配有意保证人数均衡，请勿改成严格蛇形");
        }

        // 30 人 / 4 组：8,8,7,7；30 人 / 6 组：5,5,5,5,5,5
        var r4 = grouping.Group(new GroupingOptions { GroupCount = 4, BalanceByScore = true }, roster.Id);
        var c4 = r4.Groups.Select(g => g.Students.Count).ToList();
        Assert.Equal(8, c4.Max());
        Assert.Equal(7, c4.Min());
        var r6 = grouping.Group(new GroupingOptions { GroupCount = 6, BalanceByScore = true }, roster.Id);
        var c6 = r6.Groups.Select(g => g.Students.Count).ToList();
        Assert.Equal(5, c6.Max());
        Assert.Equal(5, c6.Min());

        // 服务支持 2..12：超过 12 收敛到 12
        var capped = grouping.Group(new GroupingOptions { GroupCount = 20, BalanceByScore = true }, roster.Id);
        Assert.Equal(12, capped.Groups.Count, "组数上限为 12（UI 同步放开到 12）");
        var cappedCounts = capped.Groups.Select(g => g.Students.Count).ToList();
        Assert.True(cappedCounts.Max() - cappedCounts.Min() <= 1, "12 组（30 人：3/3/3/3/3/3/2/2/2/2/2/2）人数差应 ≤1");
    }

    [ClassPilotTest]
    public static void 分组_无成绩学生与空组平均分口径()
    {
        using var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        var svc = new RosterService(settings, ws.File("rosters.json"), () => FixedNow);
        var students = Enumerable.Range(1, 7).Select(i => new Student { Id = (20260101 + i).ToString(), Name = $"无成绩{i}" }).ToList();
        var roster = svc.CreateManual("无成绩班", students);
        var grouping = new GroupingService(svc, () => FixedNow);

        var result = grouping.Group(new GroupingOptions { GroupCount = 3, BalanceByScore = true }, roster.Id);
        var counts = result.Groups.Select(g => g.Students.Count).ToList();
        Assert.Equal(7, counts.Sum());
        Assert.True(counts.Max() - counts.Min() <= 1, "无成绩学生也应按人数均衡分配");
        Assert.True(result.Groups.All(g => g.Students.All(s => s.Score is null)));
        Assert.True(result.Groups.All(g => g.AverageScore == 0d), "全组无成绩时 AverageScore 口径为 0");

        var empty = new StudentGroup { Index = 9, Name = "空组" };
        Assert.Equal(0d, empty.AverageScore, "空组 AverageScore 按 DefaultIfEmpty(0).Average() 口径为 0");

        // 混合：有成绩与无成绩同组时，平均分只算有成绩的人
        var mixed = new StudentGroup
        {
            Students = new List<Student>
            {
                new() { Name = "有成绩", Score = 90 },
                new() { Name = "有成绩2", Score = 70 },
                new() { Name = "无成绩", Score = null }
            }
        };
        Assert.Equal(80d, mixed.AverageScore, "无成绩学生不计入平均分分子/分母");
    }

    // =========================================================================
    // D19 DutyService：Daily 按天覆盖、HasIssues、Config 克隆、撤销打卡
    // =========================================================================

    private static readonly DateOnly DutyAnchor = new(2026, 9, 7); // 周一

    private static (RosterService Rosters, Roster Roster, FakeSettingsService Settings) MakeDutyEnv(TempWorkspace ws, int count = 40)
    {
        var settings = new FakeSettingsService();
        var rosters = new RosterService(settings, ws.File("rosters.json"), () => FixedNow);
        var roster = rosters.CreateManual("值日测试班", Enumerable.Range(0, count).Select(i => new Student
        {
            Id = (20260101 + i).ToString(),
            Name = $"学生{i + 1:00}"
        }));
        rosters.SetActive(roster.Id);
        return (rosters, roster, settings);
    }

    private static DutyConfig MakeDutyConfig(
        DateOnly anchor,
        DutyMode mode = DutyMode.Weekly,
        int groupCount = 4,
        int membersPerGroup = 2,
        DutyAssignmentMode assignmentMode = DutyAssignmentMode.FixedPerGroup,
        bool awardPoints = false)
    {
        var config = new DutyConfig
        {
            Mode = mode,
            AssignmentMode = assignmentMode,
            AnchorMonday = anchor,
            AwardPointsOnCheckIn = awardPoints,
            Tasks = new List<DutyTask>
            {
                new() { Id = "t-blackboard", Name = "擦黑板", Category = "卫生", RequiredCount = 1, Sort = 0 },
                new() { Id = "t-sweep", Name = "扫地", Category = "卫生", RequiredCount = 1, Sort = 1 }
            }
        };
        for (var g = 0; g < groupCount; g++)
        {
            var group = new DutyGroup { Id = $"g{g + 1}", Name = $"第{g + 1}组" };
            for (var m = 0; m < membersPerGroup; m++)
            {
                var sid = (20260101 + g * 10 + m).ToString();
                group.MemberIds.Add(sid);
                group.Assignments.Add(new DutyAssignment
                {
                    StudentId = sid,
                    TaskId = config.Tasks[m % config.Tasks.Count].Id
                });
            }
            config.Groups.Add(group);
            config.Order.Add(group.Id);
        }
        return config;
    }

    [ClassPilotTest]
    public static void 值日覆盖_按当天生效_不影响同周其它天_并持久化()
    {
        using var ws = new TempWorkspace();
        var (rosters, roster, settings) = MakeDutyEnv(ws);
        var duty = new DutyService(settings, rosters, ws.File("duty.json"), () => FixedNow);
        var config = MakeDutyConfig(DutyAnchor, DutyMode.Daily, groupCount: 4);
        duty.Save(config);

        var wednesday = DutyAnchor.AddDays(2);
        Assert.Equal("第3组", duty.GetSchedule(wednesday).GroupName);

        // 暂停周三：只影响周三
        duty.SetWeekOverride(wednesday, null, true, "临时暂停");
        Assert.True(duty.GetSchedule(wednesday).IsPaused, "值日模式暂停应按当天生效");
        Assert.Equal("第2组", duty.GetSchedule(wednesday.AddDays(-1)).GroupName, "周二不受影响");
        Assert.Equal("第4组", duty.GetSchedule(wednesday.AddDays(1)).GroupName, "周四不受影响");
        Assert.False(duty.GetSchedule(wednesday.AddDays(7)).IsPaused, "下周三不受影响");
        Assert.False(duty.GetSchedule(DutyAnchor).IsPaused, "本周一不受影响（旧实现会整周暂停）");

        // 换组周三：只影响周三
        duty.SetWeekOverride(wednesday, "g1", false, "换组");
        Assert.Equal("第1组", duty.GetSchedule(wednesday).GroupName);
        Assert.Equal("第4组", duty.GetSchedule(wednesday.AddDays(1)).GroupName, "相邻日期不受影响");

        // 持久化后仍按天
        var reloaded = new DutyService(settings, rosters, ws.File("duty.json"), () => FixedNow);
        Assert.Equal("第1组", reloaded.GetSchedule(wednesday).GroupName);
        Assert.Equal("第4组", reloaded.GetSchedule(wednesday.AddDays(1)).GroupName);
        Assert.False(reloaded.GetSchedule(wednesday.AddDays(1)).IsPaused);

        // 恢复自动只清掉周三这一条
        reloaded.SetWeekOverride(wednesday, null, false, null);
        Assert.Equal("第3组", reloaded.GetSchedule(wednesday).GroupName);
        Assert.False(reloaded.Config.WeekOverrides.Any(w => w.WeekMonday == wednesday), "恢复自动后当天覆盖应被移除");

        // 每日预览也反映按天覆盖
        reloaded.SetWeekOverride(DutyAnchor.AddDays(1), null, true, "周二暂停");
        var preview = reloaded.GetRotationPreview(DutyAnchor, 4);
        Assert.True(preview[1].Paused, "值日预览第 2 项（周二）应为暂停");
        Assert.False(preview[0].Paused);
        Assert.False(preview[2].Paused);
        Assert.Equal("第3组", preview[2].GroupName);
    }

    [ClassPilotTest]
    public static void 值日覆盖_旧版以周一为键的整周覆盖迁移为每天一条_值周仍按周一为键()
    {
        using var ws = new TempWorkspace();
        var (rosters, _, settings) = MakeDutyEnv(ws);
        var path = ws.File("duty.json");

        // 模拟旧版（Version=1）值日数据：覆盖键是周一（第 3 周的周一），当时效果是整周暂停
        var legacy = MakeDutyConfig(DutyAnchor, DutyMode.Daily, groupCount: 4);
        legacy.Version = 1;
        var legacyMonday = DutyAnchor.AddDays(14);
        legacy.WeekOverrides.Add(new DutyWeekOverride { WeekMonday = legacyMonday, Paused = true, Note = "旧版整周暂停" });
        SafeJsonStore.Save(path, legacy);

        var duty = new DutyService(settings, rosters, path, () => FixedNow);
        for (var d = 0; d < 7; d++)
            Assert.True(duty.GetSchedule(legacyMonday.AddDays(d)).IsPaused, $"旧版整周暂停迁移后第 {d} 天也应暂停");
        Assert.False(duty.GetSchedule(legacyMonday.AddDays(-1)).IsPaused);
        Assert.False(duty.GetSchedule(legacyMonday.AddDays(7)).IsPaused);
        Assert.Equal(2, duty.Config.Version, "迁移后配置版本应升到 2，避免下次加载重复展开");

        // 迁移后按天独立：只恢复周三，其它天仍暂停
        var wednesday = legacyMonday.AddDays(2);
        duty.SetWeekOverride(wednesday, null, false, null);
        Assert.False(duty.GetSchedule(wednesday).IsPaused);
        Assert.True(duty.GetSchedule(wednesday.AddDays(1)).IsPaused, "迁移出来的其它天保持暂停");
        Assert.Equal(6, duty.Config.WeekOverrides.Count);

        // 值周模式：即使传入周中日期，覆盖键仍归一到周一，整周生效
        var weeklyDuty = new DutyService(settings, rosters, ws.File("duty-weekly.json"), () => FixedNow);
        weeklyDuty.Save(MakeDutyConfig(DutyAnchor, DutyMode.Weekly, groupCount: 4));
        weeklyDuty.SetWeekOverride(DutyAnchor.AddDays(2), "g3", false, "把周三传入也应按整周处理");
        for (var d = 0; d < 7; d++)
            Assert.Equal("第3组", weeklyDuty.GetSchedule(DutyAnchor.AddDays(d)).GroupName, $"值周覆盖应作用于整周第 {d} 天");
        Assert.Equal("第2组", weeklyDuty.GetSchedule(DutyAnchor.AddDays(7)).GroupName, "下一周按正常轮换为第 2 组（没有被覆盖波及）");
        Assert.Equal(DutyAnchor, weeklyDuty.Config.WeekOverrides[0].WeekMonday, "值周覆盖键归一为周一");
    }

    [ClassPilotTest]
    public static void 值日校验_未分配学生计入HasIssues_自动分配模式下同样生效()
    {
        using var ws = new TempWorkspace();
        var (rosters, _, settings) = MakeDutyEnv(ws);
        var duty = new DutyService(settings, rosters, ws.File("duty.json"), () => FixedNow);

        // 自动分配：2 个岗位坑、3 名组员 → 第 3 人没任务，但岗位都已分配
        var auto = MakeDutyConfig(DutyAnchor, DutyMode.Weekly, groupCount: 1, membersPerGroup: 3, assignmentMode: DutyAssignmentMode.AutoByOrder);
        duty.Save(auto);
        var autoCheck = duty.CheckAssignments("g1");
        Assert.Equal(0, autoCheck.UnassignedTaskNames.Count);
        Assert.Equal(0, autoCheck.MissingStudentIds.Count);
        Assert.Equal(1, autoCheck.UnassignedStudentNames.Count, "应提示 1 名未分配任务的学生");
        Assert.True(autoCheck.HasIssues, "是否存在未分配学生也必须计入 HasIssues");
        Assert.True(autoCheck.Summary.Contains("未分配任务"), "Summary 应包含未分配学生信息");
        Assert.True(autoCheck.Summary.Contains(autoCheck.UnassignedStudentNames[0]));

        // 固定分配：2 名组员各自有岗位 → 没有问题
        var fixedOk = MakeDutyConfig(DutyAnchor, DutyMode.Weekly, groupCount: 1, membersPerGroup: 2);
        duty.Save(fixedOk);
        var fixedCheck = duty.CheckAssignments("g1");
        Assert.False(fixedCheck.HasIssues, "岗位与成员都分配完整时 HasIssues 应为 false");
        Assert.Equal("", fixedCheck.Summary);

        // 缺成员（花名册里找不到）也仍计入
        var missing = MakeDutyConfig(DutyAnchor, DutyMode.Weekly, groupCount: 1, membersPerGroup: 2);
        missing.Groups[0].MemberIds.Add("99999999");
        missing.Groups[0].Assignments.Add(new DutyAssignment { StudentId = "99999999", TaskId = "t-sweep" });
        duty.Save(missing);
        var missingCheck = duty.CheckAssignments("g1");
        Assert.True(missingCheck.MissingStudentIds.Contains("99999999"));
        Assert.True(missingCheck.HasIssues);
        Assert.True(missingCheck.Summary.Contains("已不在花名册"));
    }

    [ClassPilotTest]
    public static void 值日配置_Config返回克隆_外部修改不影响内部()
    {
        using var ws = new TempWorkspace();
        var (rosters, _, settings) = MakeDutyEnv(ws);
        var duty = new DutyService(settings, rosters, ws.File("duty.json"), () => FixedNow);
        duty.Save(MakeDutyConfig(DutyAnchor, DutyMode.Weekly, groupCount: 4));

        var copy = duty.Config;
        copy.Mode = DutyMode.Daily;
        copy.Tasks.Clear();
        copy.Groups[0].Name = "外部改名";
        copy.Groups[0].MemberIds.Clear();
        copy.CheckIns.Add(new DutyCheckInItem { Date = DutyAnchor, StudentIds = new List<string> { "20260101" } });

        var fresh = duty.Config;
        Assert.Equal(DutyMode.Weekly, fresh.Mode, "修改 Config 返回对象不应改变服务内部模式");
        Assert.Equal(2, fresh.Tasks.Count);
        Assert.Equal("第1组", fresh.Groups[0].Name);
        Assert.Equal(2, fresh.Groups[0].MemberIds.Count);
        Assert.Equal(0, fresh.CheckIns.Count);
        Assert.Equal("第1组", duty.GetSchedule(DutyAnchor).GroupName);
    }

    [ClassPilotTest]
    public static void 值日打卡_撤销今日打卡_删除记录并回滚已加积分()
    {
        using var ws = new TempWorkspace();
        var (rosters, roster, settings) = MakeDutyEnv(ws);
        var duty = new DutyService(settings, rosters, ws.File("duty.json"), () => FixedNow);
        var config = MakeDutyConfig(DutyAnchor, DutyMode.Weekly, groupCount: 2, membersPerGroup: 2, awardPoints: false);
        duty.Save(config);

        // 未开启加分：打卡只记录；撤销只删记录
        duty.CheckIn(DutyAnchor);
        Assert.Equal(1, duty.Config.CheckIns.Count);
        Assert.Equal(0, duty.Config.CheckIns[0].Points);
        Assert.True(duty.UndoCheckIn(DutyAnchor), "撤销应返回 true");
        Assert.Equal(0, duty.Config.CheckIns.Count, "撤销后打卡记录应删除");
        Assert.False(duty.UndoCheckIn(DutyAnchor), "没有记录时撤销返回 false");
        Assert.Equal(0, rosters.Get(roster.Id)!.Students.Sum(s => s.Points), "未加过积分，撤销不应改积分");

        // 开启加分：参与学生 +1；撤销后扣回；撤销后可重新打卡
        config.AwardPointsOnCheckIn = true;
        duty.Save(config);
        duty.CheckIn(DutyAnchor);
        Assert.Equal(1, duty.Config.CheckIns.Count);
        Assert.Equal(1, duty.Config.CheckIns[0].Points);
        var afterCheckIn = rosters.Get(roster.Id)!;
        Assert.Equal(1, afterCheckIn.Students.First(s => s.Id == "20260101").Points, "第 1 组参与学生应 +1");
        Assert.Equal(1, afterCheckIn.Students.First(s => s.Id == "20260102").Points, "第 1 组另一名参与学生也应 +1");
        Assert.Equal(0, afterCheckIn.Students.First(s => s.Id == "20260111").Points, "第 2 组未参与不应加分");

        Assert.True(duty.UndoCheckIn(DutyAnchor));
        Assert.Equal(0, duty.Config.CheckIns.Count);
        var afterUndo = rosters.Get(roster.Id)!;
        Assert.Equal(0, afterUndo.Students.First(s => s.Id == "20260101").Points, "撤销打卡应扣回已加的积分");
        Assert.Equal(0, afterUndo.Students.First(s => s.Id == "20260102").Points, "所有参与学生的积分都应扣回");
        Assert.Equal(0, afterUndo.Students.Sum(s => s.Points));

        // 撤销后同日可以重新打卡
        duty.CheckIn(DutyAnchor);
        Assert.Equal(1, duty.Config.CheckIns.Count);
        Assert.Equal(1, rosters.Get(roster.Id)!.Students.First(s => s.Id == "20260101").Points);

        // 持久化：撤销结果落盘
        Assert.True(duty.UndoCheckIn(DutyAnchor));
        var reloaded = new DutyService(settings, rosters, ws.File("duty.json"), () => FixedNow);
        Assert.Equal(0, reloaded.Config.CheckIns.Count, "撤销后的打卡记录不应在重启后复活");
        Assert.Equal(0, rosters.Get(roster.Id)!.Students.Sum(s => s.Points));
    }

    [ClassPilotTest]
    public static void 值日打卡_打卡后切换激活花名册_撤销仍扣原花名册_旧记录回退当前激活()
    {
        using var ws = new TempWorkspace();
        var (rosters, rosterA, settings) = MakeDutyEnv(ws);
        // 第二个班：学号与甲班相同但积分独立，用于验证撤销不会扣到“当前激活”的它
        var rosterB = rosters.CreateManual("第二个班", new[]
        {
            new Student { Id = "20260101", Name = "乙班甲同学" },
            new Student { Id = "20260102", Name = "乙班乙同学" },
            new Student { Id = "20260111", Name = "乙班丙同学" },
            new Student { Id = "20260112", Name = "乙班丁同学" }
        });
        rosters.SetActive(rosterA.Id);

        var duty = new DutyService(settings, rosters, ws.File("duty.json"), () => FixedNow);
        var config = MakeDutyConfig(DutyAnchor, DutyMode.Weekly, groupCount: 2, membersPerGroup: 2, awardPoints: true);
        duty.Save(config);

        // 打卡时激活的是甲班：甲班参与学生 +1，打卡记录保存甲班 Id
        duty.CheckIn(DutyAnchor);
        var checkIn = duty.Config.CheckIns.Single();
        Assert.Equal(rosterA.Id, checkIn.RosterId, "打卡记录应保存打卡当时的花名册 Id");
        Assert.Equal(1, rosters.Get(rosterA.Id)!.Students.First(s => s.Id == "20260101").Points);

        // 打卡后切换激活花名册到乙班，并给乙班同号学生预置 5 分
        rosters.SetActive(rosterB.Id);
        rosters.AddPoints(rosterB.Id, "20260101", 5);
        Assert.Equal(rosterB.Id, rosters.Active!.Id);

        // 撤销：必须扣甲班的积分；乙班同号学生的 5 分不能被动
        Assert.True(duty.UndoCheckIn(DutyAnchor));
        Assert.Equal(0, rosters.Get(rosterA.Id)!.Students.First(s => s.Id == "20260101").Points, "应按记录的花名册（甲班）扣回积分");
        Assert.Equal(0, rosters.Get(rosterA.Id)!.Students.First(s => s.Id == "20260102").Points);
        Assert.Equal(5, rosters.Get(rosterB.Id)!.Students.First(s => s.Id == "20260101").Points, "当前激活的乙班同号学生不能被误扣");
        Assert.Equal(5, rosters.Get(rosterB.Id)!.Students.Sum(s => s.Points));

        // 旧数据兼容：打卡记录没有 RosterId（空）时回退到当前激活花名册
        var legacyConfig = MakeDutyConfig(DutyAnchor, DutyMode.Weekly, groupCount: 2, membersPerGroup: 2, awardPoints: false);
        legacyConfig.CheckIns.Add(new DutyCheckInItem
        {
            Date = DutyAnchor,
            StudentIds = new List<string> { "20260111" }, // 乙班（当前激活）里的学生
            Points = 1,
            RosterId = "" // 旧版记录没有 RosterId
        });
        duty.Save(legacyConfig);
        rosters.AddPoints(rosterB.Id, "20260111", 2); // 乙班该学生先有 2 分，加 5 分已在上面的乙班丙同学？这里同号 20260111 是乙班丙同学
        var before = rosters.Get(rosterB.Id)!.Students.First(s => s.Id == "20260111").Points;
        Assert.True(duty.UndoCheckIn(DutyAnchor));
        Assert.Equal(before - 1, rosters.Get(rosterB.Id)!.Students.First(s => s.Id == "20260111").Points, "旧记录 RosterId 为空时回退当前激活花名册扣回");
        Assert.Equal(0, rosters.Get(rosterA.Id)!.Students.Sum(s => s.Points), "旧记录回退时不应动甲班");
    }

    // =========================================================================
    // D21 宠物成长：累计陪伴自然日文案与成就解锁时间
    // =========================================================================

    [ClassPilotTest]
    public static void 宠物成长_自然日跨度口径与累计陪伴文案不矛盾()
    {
        var dir = Path.Combine(Path.GetTempPath(), "classpilot-growth-v115", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "pet-growth.json");
            var now = new DateTime(2026, 11, 6, 9, 0, 0);
            var service = new PetGrowthService(file, () => now);
            service.RecordSessionStart();
            service.RecordSessionStart();
            Assert.Equal(1, service.Stats.DaysUsed, "同一天多次启动只算 1 个自然日");

            // 隔了 3 天再打开：DaysUsed 是“首次到最后一次使用的自然日跨度”，不是实际打开天数
            now = new DateTime(2026, 11, 10, 8, 0, 0);
            service.RecordSessionStart();
            Assert.Equal(5, service.Stats.DaysUsed, "DaysUsed 口径为自然日跨度（11/6~11/10 = 5 天）");

            // “一周陪伴/满月纪念/老朋友”文案统一为“累计陪伴自然日”，不能再出现“连续使用（累计）”这种矛盾说法
            foreach (var id in new[] { "days_7", "days_30", "days_100" })
            {
                var def = PetGrowthService.Definitions.First(d => d.Id == id);
                Assert.True(def.Description.Contains("累计陪伴自然日"), $"{id} 的描述应统一为“累计陪伴自然日”");
                Assert.False(def.Description.Contains("连续使用"), $"{id} 的描述不应再写“连续使用”");
                Assert.False(def.Description.Contains("连续陪伴"), $"{id} 的描述不应要求连续");
            }
            Assert.True(PetGrowthService.Definitions.Any(d => d.Id == "days_7" && d.Title == "一周陪伴"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }

    [ClassPilotTest]
    public static void 宠物成长_成就解锁时写入UnlockedAt并持久化_旧数据兼容()
    {
        var dir = Path.Combine(Path.GetTempPath(), "classpilot-growth-v115", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "pet-growth.json");
            var now = new DateTime(2026, 11, 6, 9, 0, 0);
            var service = new PetGrowthService(file, () => now);
            service.RecordSessionStart();

            var first = service.Achievements.First(a => a.Id == "first_day");
            Assert.Equal(now, first.UnlockedAt, "成就解锁时应设置 UnlockedAt（注入时钟）");

            // 7 天后再次启动：DaysUsed = 8 → 解锁 days_7，UnlockedAt 为解锁当天
            now = new DateTime(2026, 11, 13, 10, 30, 0);
            service.RecordSessionStart();
            var week = service.Achievements.First(a => a.Id == "days_7");
            Assert.Equal(now, week.UnlockedAt, "days_7 的 UnlockedAt 应是达到阈值的那次启动时间");
            Assert.True(week.Description.Contains("累计陪伴自然日"));

            // 持久化：重新创建服务后 UnlockedAt 保持不变
            var reloaded = new PetGrowthService(file, () => new DateTime(2026, 11, 14, 8, 0, 0));
            Assert.Equal(new DateTime(2026, 11, 6, 9, 0, 0), reloaded.Achievements.First(a => a.Id == "first_day").UnlockedAt);
            Assert.Equal(now, reloaded.Achievements.First(a => a.Id == "days_7").UnlockedAt);
            Assert.False(reloaded.Stats.Achievements.Contains("first_day"), "新格式应带解锁时间（避免与旧格式混淆）");

            // 旧版纯 Id 数据兼容：仍识别为已解锁（UnlockedAt 为 default），不会重复解锁/重复写入
            var legacyFile = Path.Combine(dir, "legacy-pet-growth.json");
            File.WriteAllText(legacyFile,
                "{\"firstUseDate\":\"2026-11-01\",\"lastUseDate\":\"2026-11-02\",\"daysUsed\":2,\"sessionCount\":2," +
                "\"patCount\":9,\"pickCount\":0,\"groupCount\":0,\"noticeCount\":0," +
                "\"achievements\":[\"first_day\"]}");
            var legacy = new PetGrowthService(legacyFile, () => new DateTime(2026, 11, 6, 9, 0, 0));
            Assert.True(legacy.Achievements.Any(a => a.Id == "first_day"), "旧版纯 Id 成就应仍被识别");
            Assert.Equal(default(DateTime), legacy.Achievements.First(a => a.Id == "first_day").UnlockedAt, "旧数据没有解锁时间，UnlockedAt 为 default");
            legacy.RecordPat();
            Assert.Equal(1, legacy.Stats.Achievements.Count(a => a == "first_day" || a.StartsWith("first_day@", StringComparison.Ordinal)), "旧数据已解锁的成就不能重复写入");
            var pat10 = legacy.Stats.Achievements.FirstOrDefault(a => a == "pat_10" || a.StartsWith("pat_10@", StringComparison.Ordinal));
            Assert.NotNull(pat10, "第 10 次摸头应新解锁 pat_10");
            Assert.True(pat10!.StartsWith("pat_10@", StringComparison.Ordinal), "新解锁的成就应带时间戳");
            Assert.Equal(new DateTime(2026, 11, 6, 9, 0, 0), legacy.Achievements.First(a => a.Id == "pat_10").UnlockedAt);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }

    // =========================================================================
    // 辅助
    // =========================================================================

    private static SheetData MakeSheet(params string[][] rows)
        => new() { Rows = rows.Select(r => (IReadOnlyList<string>)r).ToList() };

    /// <summary>测试用最小 XLSX 生成（不依赖第三方库）。</summary>
    private static void CreateXlsx(string path, params (string Name, string[][] Rows)[] sheets)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var contentTypes = new StringBuilder();
        contentTypes.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        contentTypes.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
        contentTypes.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
        contentTypes.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        contentTypes.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
        var workbook = new StringBuilder();
        workbook.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        workbook.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
        var workbookRels = new StringBuilder();
        workbookRels.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        workbookRels.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (var i = 0; i < sheets.Length; i++)
        {
            var index = i + 1;
            contentTypes.Append($"<Override PartName=\"/xl/worksheets/sheet{index}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            workbook.Append($"<sheet name=\"{EscapeXml(sheets[i].Name)}\" sheetId=\"{index}\" r:id=\"rId{index}\"/>");
            workbookRels.Append($"<Relationship Id=\"rId{index}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{index}.xml\"/>");
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
            for (var r = 0; r < sheets[i].Rows.Length; r++)
            {
                sb.Append($"<row r=\"{r + 1}\">");
                for (var c = 0; c < sheets[i].Rows[r].Length; c++)
                {
                    var value = sheets[i].Rows[r][c] ?? "";
                    if (value.Length == 0) continue;
                    sb.Append($"<c r=\"{ColumnName(c)}{r + 1}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{EscapeXml(value)}</t></is></c>");
                }
                sb.Append("</row>");
            }
            sb.Append("</sheetData></worksheet>");
            AddEntry(zip, $"xl/worksheets/sheet{index}.xml", sb.ToString());
        }
        contentTypes.Append("</Types>");
        workbook.Append("</sheets></workbook>");
        workbookRels.Append("</Relationships>");
        AddEntry(zip, "[Content_Types].xml", contentTypes.ToString());
        AddEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>");
        AddEntry(zip, "xl/workbook.xml", workbook.ToString());
        AddEntry(zip, "xl/_rels/workbook.xml.rels", workbookRels.ToString());
    }

    private static string ColumnName(int columnIndex)
    {
        var name = "";
        var n = columnIndex + 1;
        while (n > 0)
        {
            var rem = (n - 1) % 26;
            name = (char)('A' + rem) + name;
            n = (n - 1) / 26;
        }
        return name;
    }

    private static string EscapeXml(string text) => text
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    private static void AddEntry(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }
}
