using System.IO.Compression;
using System.Text;
using System.Xml;

namespace ClassPilot.Core.Seating;

/// <summary>座位表 XLSX 导出：A4 横向、讲台在上/下、姓名随方向旋转 180°、过道留空、左右护法位。</summary>
public static class SeatChartExporter
{
    private const string NsMain = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string NsRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static void Export(SeatChartSettings source, string path)
    {
        var cfg = source.Clone();
        cfg.Normalize();
        var cols = SeatChartLogic.ParseColumns(cfg.LayoutPattern);
        var maxGuardianRows = Math.Max(
            cfg.LeftGuardianEnabled ? cfg.LeftGuardianCount : 0,
            cfg.RightGuardianEnabled ? cfg.RightGuardianCount : 0);
        var leftCount = cfg.LeftGuardianEnabled ? cfg.LeftGuardianCount : 0;
        var rightCount = cfg.RightGuardianEnabled ? cfg.RightGuardianCount : 0;
        var hasGuardian = leftCount > 0 || rightCount > 0;

        // 纸张列：左护法列 + 主座位列（组间空列）+ 右护法列
        var leftOffset = hasGuardian ? leftCount : 0;
        var seatMatrixCols = new List<int>();
        var matrixCol = leftOffset;
        var lastGroup = -1;
        foreach (var c in cols)
        {
            if (lastGroup >= 0 && c.GroupIndex != lastGroup) matrixCol++; // 过道空列
            seatMatrixCols.Add(matrixCol);
            lastGroup = c.GroupIndex;
            matrixCol++;
        }
        var centerFirstCol = leftOffset + 1; // 1-based
        var centerLastCol = matrixCol;       // 1-based
        var rightOffset = matrixCol;         // 0-based start for right guardians
        var totalCols = matrixCol + rightCount;

        // 行：讲台行 + 主座位行。先构造成“讲台在上”的序列，再按需要翻转。
        var podiumRowCount = Math.Max(1, maxGuardianRows);
        var bodyRowCount = cfg.RowCount;
        var totalRows = podiumRowCount + bodyRowCount;

        int PodiumRow(int i) => cfg.PodiumAtBottom ? bodyRowCount + i : i;
        int SeatRow(int rowIndexFromPodium) =>
            cfg.PodiumAtBottom ? bodyRowCount - 1 - rowIndexFromPodium : podiumRowCount + rowIndexFromPodium;

        var cells = new Dictionary<(int Row, int Col), string>();
        var cellStyles = new Dictionary<(int Row, int Col), int>();
        var merges = new List<string>();

        // 讲台文字（合并主座位区）
        cells[(PodiumRow(0), centerFirstCol - 1)] = "讲 台";
        cellStyles[(PodiumRow(0), centerFirstCol - 1)] = 1;
        if (podiumRowCount > 1)
            merges.Add($"{ColName(centerFirstCol)}{PodiumRow(0) + 1}:{ColName(centerLastCol)}{PodiumRow(0) + podiumRowCount}");
        else
            merges.Add($"{ColName(centerFirstCol)}{PodiumRow(0) + 1}:{ColName(centerLastCol)}{PodiumRow(0) + 1}");

        // 左右护法位
        for (var s = 0; s < maxGuardianRows; s++)
        {
            var row = PodiumRow(s);
            if (s < leftCount)
            {
                var g = SeatChartLogic.FindGuardian(cfg, "left", s);
                cells[(row, s)] = SeatName(g);
                if (!string.IsNullOrWhiteSpace(SeatName(g))) cellStyles[(row, s)] = cfg.PodiumAtBottom ? 3 : 2;
            }
            if (s < rightCount)
            {
                var g = SeatChartLogic.FindGuardian(cfg, "right", s);
                cells[(row, rightOffset + s)] = SeatName(g);
                if (!string.IsNullOrWhiteSpace(SeatName(g))) cellStyles[(row, rightOffset + s)] = cfg.PodiumAtBottom ? 3 : 2;
            }
        }

        // 主座位
        for (var row = 0; row < cfg.RowCount; row++)
        {
            for (var col = 0; col < cols.Count; col++)
            {
                var s = SeatChartLogic.FindSeat(cfg, col, row);
                var text = SeatName(s);
                if (string.IsNullOrWhiteSpace(text)) continue;
                var r = SeatRow(row);
                var c = seatMatrixCols[col];
                cells[(r, c)] = text;
                cellStyles[(r, c)] = cfg.PodiumAtBottom ? 3 : 2;
            }
        }

        var colWidths = new Dictionary<int, double>();
        for (var c = 0; c < totalCols; c++)
        {
            var isGuardian = (hasGuardian && c < leftOffset) || (hasGuardian && c >= rightOffset);
            colWidths[c] = isGuardian ? 11 : 15;
        }
        // 过道列窄一点
        for (var c = 0; c < totalCols; c++)
        {
            if (!seatMatrixCols.Contains(c) && !(hasGuardian && (c < leftOffset || c >= rightOffset)))
                colWidths[c] = 3;
        }

        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append($"<worksheet xmlns=\"{NsMain}\">");
        sb.Append("<sheetPr><pageSetUpPr fitToPage=\"1\"/></sheetPr>");
        sb.Append("<cols>");
        for (var c = 0; c < totalCols; c++)
            sb.Append($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{colWidths[c].ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>");
        sb.Append("</cols>");
        sb.Append("<sheetData>");
        var rowHeights = new Dictionary<int, double>();
        for (var r = 0; r < totalRows; r++)
        {
            // 按讲台的实际物理行位置判断行高：PodiumAtBottom 时讲台行在末尾，不能按“前 N 行/后 N 行”猜。
            var podiumFirstRow = PodiumRow(0);
            var isPodium = r >= podiumFirstRow && r < podiumFirstRow + podiumRowCount;
            rowHeights[r] = isPodium ? 42 : 50;
        }
        for (var r = 0; r < totalRows; r++)
        {
            sb.Append($"<row r=\"{r + 1}\" ht=\"{rowHeights[r].ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}\" customHeight=\"1\">");
            for (var c = 0; c < totalCols; c++)
            {
                if (!cells.TryGetValue((r, c), out var text) || string.IsNullOrEmpty(text)) continue;
                var style = cellStyles.TryGetValue((r, c), out var st) ? st : 2;
                sb.Append($"<c r=\"{ColName(c + 1)}{r + 1}\" s=\"{style}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Esc(text)}</t></is></c>");
            }
            sb.Append("</row>");
        }
        sb.Append("</sheetData>");
        if (merges.Count > 0)
        {
            sb.Append($"<mergeCells count=\"{merges.Count}\">");
            foreach (var m in merges) sb.Append($"<mergeCell ref=\"{m}\"/>");
            sb.Append("</mergeCells>");
        }
        sb.Append("<pageMargins left=\"0.3\" right=\"0.3\" top=\"0.35\" bottom=\"0.35\" header=\"0.2\" footer=\"0.2\"/>");
        sb.Append("<pageSetup paperSize=\"9\" orientation=\"landscape\" fitToWidth=\"1\" fitToHeight=\"1\"/>");
        sb.Append("</worksheet>");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        Add(zip, "[Content_Types].xml", BuildContentTypes());
        Add(zip, "_rels/.rels", BuildRootRels());
        Add(zip, "xl/workbook.xml", BuildWorkbook());
        Add(zip, "xl/_rels/workbook.xml.rels", BuildWorkbookRels());
        Add(zip, "xl/styles.xml", BuildStyles());
        Add(zip, "xl/worksheets/sheet1.xml", sb.ToString());
    }

    private static string SeatName(SeatAssignment? s) => string.IsNullOrWhiteSpace(s?.StudentName) ? "" : s!.StudentName.Trim();
    private static string SeatName(GuardianSeatAssignment? s) => string.IsNullOrWhiteSpace(s?.StudentName) ? "" : s!.StudentName.Trim();

    private static void Add(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    private static string Esc(string s)
    {
        var doc = new XmlDocument();
        var e = doc.CreateElement("t");
        e.InnerText = s;
        return e.InnerXml;
    }

    private static string ColName(int index)
    {
        var sb = new StringBuilder();
        while (index > 0)
        {
            index--;
            sb.Insert(0, (char)('A' + index % 26));
            index /= 26;
        }
        return sb.ToString();
    }

    private static string BuildContentTypes() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
        "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
        "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
        "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
        "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
        "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
        "</Types>";

    private static string BuildRootRels() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
        "</Relationships>";

    private static string BuildWorkbook() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        $"<workbook xmlns=\"{NsMain}\" xmlns:r=\"{NsRel}\">" +
        "<sheets><sheet name=\"座位表\" sheetId=\"1\" r:id=\"rId1\"/></sheets>" +
        "</workbook>";

    private static string BuildWorkbookRels() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
        "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
        "</Relationships>";

    private static string BuildStyles() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        $"<styleSheet xmlns=\"{NsMain}\">" +
        "<fonts count=\"3\">" +
        "<font><sz val=\"12\"/><name val=\"Microsoft YaHei\"/></font>" +
        "<font><b/><sz val=\"14\"/><name val=\"Microsoft YaHei\"/></font>" +
        "<font><sz val=\"12\"/><name val=\"Microsoft YaHei\"/></font>" +
        "</fonts>" +
        "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>" +
        "<borders count=\"2\"><border><left/><right/><top/><bottom/><diagonal/></border>" +
        "<border><left style=\"thin\"><color rgb=\"FF9AA7B8\"/></left><right style=\"thin\"><color rgb=\"FF9AA7B8\"/></right><top style=\"thin\"><color rgb=\"FF9AA7B8\"/></top><bottom style=\"thin\"><color rgb=\"FF9AA7B8\"/></bottom></border></borders>" +
        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
        "<cellXfs count=\"5\">" +
        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
        "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"1\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"center\"/></xf>" +
        "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"center\" wrapText=\"1\"/></xf>" +
        "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"center\" textRotation=\"180\" wrapText=\"1\"/></xf>" +
        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
        "</cellXfs>" +
        "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
        "</styleSheet>";
}
