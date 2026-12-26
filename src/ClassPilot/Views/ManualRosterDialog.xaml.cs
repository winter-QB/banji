using System.Windows;
using System.Windows.Controls;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;

namespace ClassPilot.Views;

/// <summary>
/// 手动录入花名册：逐行敲学号/姓名/成绩，或整批粘贴姓名。
/// 姓名与学号至少填写一个（都空的行在保存时被忽略）。
/// 粘贴后先显示解析预览（前 5 行 + 列顺序），确认后才写入表格。
/// </summary>
public partial class ManualRosterDialog : Window
{
    private readonly ObservableCollection<Student> _students = new();
    // 粘贴解析后待确认的学生（确认前不写入 _students）
    private List<Student>? _pendingPaste;

    public ManualRosterDialog()
    {
        InitializeComponent();
        StudentGrid.ItemsSource = _students;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_students.Count == 0) AddRow();
        PasteOrderCombo.Items.Clear();
        PasteOrderCombo.Items.Add("自动识别（按内容判断）");
        PasteOrderCombo.Items.Add("三列：学号 / 姓名 / 成绩");
        PasteOrderCombo.Items.Add("三列：姓名 / 学号 / 成绩");
        PasteOrderCombo.Items.Add("三列：姓名 / 成绩 / 忽略第3列");
        PasteOrderCombo.Items.Add("两列：姓名 / 成绩");
        PasteOrderCombo.Items.Add("两列：学号 / 姓名");
        PasteOrderCombo.Items.Add("一列：整行作为姓名");
        PasteOrderCombo.SelectedIndex = 0;
        NameBox.Text = "新花名册";
        NameBox.SelectAll();
        NameBox.Focus();
        UpdateRowCount();
    }

    // =========================================================================
    // 行编辑
    // =========================================================================

    private void AddRow()
    {
        _students.Add(new Student());
        UpdateRowCount();
    }

    private void OnAddRowClick(object sender, RoutedEventArgs e)
    {
        AddRow();
        StudentGrid.SelectedIndex = _students.Count - 1;
        StudentGrid.ScrollIntoView(_students[^1]);
        StudentGrid.Focus();
    }

    private void OnRemoveRowClick(object sender, RoutedEventArgs e)
    {
        StudentGrid.CommitEdit(DataGridEditingUnit.Row, true);
        if (StudentGrid.SelectedItem is Student selected)
        {
            _students.Remove(selected);
            if (_students.Count == 0) AddRow();
            UpdateRowCount();
            return;
        }
        if (_students.Count > 0)
        {
            _students.RemoveAt(_students.Count - 1);
            if (_students.Count == 0) AddRow();
            UpdateRowCount();
            return;
        }
        StatusText.Text = "请先在表格里选中要删除的行。";
    }

    private void OnClearRowsClick(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(this, "确定要清空当前所有学生行吗？", "清空",
            MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.OK) return;
        _students.Clear();
        AddRow();
        StatusText.Text = "已清空所有行";
    }

    private void UpdateRowCount() => RowCountText.Text = $"{_students.Count(s => s.IsValid)} 人 / {_students.Count} 行";

    // =========================================================================
    // 批量粘贴（先预览、确认后才写入）
    // =========================================================================

    private void OnParsePasteClick(object sender, RoutedEventArgs e)
    {
        var text = PasteBox.Text ?? "";
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText.Text = "粘贴框是空的，请先粘贴一些姓名再解析。";
            return;
        }

        RefreshPastePreview();
        if (_pendingPaste is null || _pendingPaste.Count == 0)
        {
            StatusText.Text = "没有从粘贴内容里识别出学生，请检查格式（一行一个姓名即可）或调整列顺序。";
            return;
        }
        StatusText.Text = $"已解析 {_pendingPaste.Count} 行，请核对预览和列顺序后点“确认导入”。";
    }

    private void OnPasteOrderChanged(object sender, SelectionChangedEventArgs e)
    {
        // 预览可见时切换列顺序：立即按新顺序重新解析预览
        if (PastePreviewPanel is null || PastePreviewPanel.Visibility != Visibility.Visible) return;
        RefreshPastePreview();
    }

    /// <summary>按当前列顺序解析粘贴框并刷新预览（只读，不改动表格里的学生）。</summary>
    private void RefreshPastePreview()
    {
        var text = PasteBox.Text ?? "";
        _pendingPaste = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            PastePreviewPanel.Visibility = Visibility.Collapsed;
            PastePreviewGrid.ItemsSource = null;
            return;
        }

        var order = Math.Max(0, PasteOrderCombo.SelectedIndex);
        var pending = BuildPasteStudents(text, order, out var skipped);
        if (pending.Count == 0)
        {
            PastePreviewPanel.Visibility = Visibility.Collapsed;
            PastePreviewGrid.ItemsSource = null;
            return;
        }

        _pendingPaste = pending;
        PastePreviewGrid.ItemsSource = pending.Take(5).Select(s => s.Clone()).ToList();
        PastePreviewHint.Text = skipped > 0
            ? $"共 {pending.Count} 行可导入，另有 {skipped} 行重复/无效已跳过（最多预览前 5 行）"
            : $"共 {pending.Count} 行可导入，列顺序：{PasteOrderCombo.SelectedItem}（最多预览前 5 行）";
        PastePreviewPanel.Visibility = Visibility.Visible;
    }

    private void OnConfirmPasteClick(object sender, RoutedEventArgs e)
    {
        if (_pendingPaste is null || _pendingPaste.Count == 0)
        {
            PastePreviewPanel.Visibility = Visibility.Collapsed;
            return;
        }

        // 先移除全空的占位行，避免解析后表格里一堆空行
        for (var i = _students.Count - 1; i >= 0; i--)
        {
            if (!_students[i].IsValid) _students.RemoveAt(i);
        }

        var added = 0;
        var skipped = 0;
        foreach (var student in _pendingPaste)
        {
            if (_students.Any(s => s.IsValid && string.Equals(s.Key, student.Key, StringComparison.Ordinal)))
            {
                skipped++;
                continue;
            }
            _students.Add(student);
            added++;
        }

        if (_students.Count == 0) AddRow();
        _pendingPaste = null;
        PastePreviewGrid.ItemsSource = null;
        PastePreviewPanel.Visibility = Visibility.Collapsed;
        PasteBox.Clear();
        UpdateRowCount();
        StatusText.Text = added > 0
            ? $"已从粘贴内容添加 {added} 名学生" + (skipped > 0 ? $"，跳过 {skipped} 个重复或无效项" : "")
            : "粘贴内容里的学生都已在表格中，没有新增。";
    }

    private void OnCancelPasteClick(object sender, RoutedEventArgs e)
    {
        // 取消：不改表格、不清粘贴框，方便修改后重新解析
        _pendingPaste = null;
        PastePreviewGrid.ItemsSource = null;
        PastePreviewPanel.Visibility = Visibility.Collapsed;
        StatusText.Text = "已取消本次粘贴，未添加到表格（粘贴框内容保留）。";
    }

    /// <summary>
    /// 把粘贴文本解析成待确认的学生行。order：0 自动；1 学号/姓名/成绩；2 姓名/学号/成绩；
    /// 3 姓名/成绩/忽略第3列；4 姓名/成绩；5 学号/姓名；6 整行作为姓名。
    /// 显式列顺序只在该行分隔出的列数与所选模式相符（且内容形态匹配）时生效，否则退回自动识别。
    /// </summary>
    private static List<Student> BuildPasteStudents(string text, int order, out int skipped)
    {
        var result = new List<Student>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        skipped = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            var (parts, explicitSeparator) = SplitLine(line);
            if (parts.Length == 0)
            {
                skipped++;
                continue;
            }
            string id = "", name = "", scoreText = "";
            var handled = false;
            switch (order)
            {
                case 1: // 学号 / 姓名 / 成绩
                    if (parts.Length == 3) { id = parts[0]; name = parts[1]; scoreText = parts[2]; handled = true; }
                    break;
                case 2: // 姓名 / 学号 / 成绩
                    if (parts.Length == 3) { name = parts[0]; id = parts[1]; scoreText = parts[2]; handled = true; }
                    break;
                case 3: // 姓名 / 成绩 / 备注
                    if (parts.Length == 3) { name = parts[0]; scoreText = parts[1]; handled = true; }
                    break;
                case 4: // 姓名 / 成绩
                    if (parts.Length == 2 && ParseScore(parts[1]) is not null) { name = parts[0]; scoreText = parts[1]; handled = true; }
                    break;
                case 5: // 学号 / 姓名
                    if (parts.Length == 2 && LooksLikeStudentId(parts[0])) { id = parts[0]; name = parts[1]; handled = true; }
                    break;
                case 6: // 整行作为姓名（英文全名里的空格保留）
                    name = string.Join(" ", parts);
                    handled = true;
                    break;
            }
            if (!handled) ParseAuto(parts, explicitSeparator, ref id, ref name, ref scoreText);

            var student = new Student { Id = id.Trim(), Name = name.Trim(), Score = ParseScore(scoreText) };
            if (!student.IsValid || !seen.Add(student.Key))
            {
                skipped++;
                continue;
            }
            result.Add(student);
        }
        return result;
    }

    private static void ParseAuto(string[] parts, bool explicitSeparator, ref string id, ref string name, ref string scoreText)
    {
        if (parts.Length == 1)
        {
            if (LooksLikeStudentId(parts[0])) id = parts[0];
            else name = parts[0];
            return;
        }

        if (!explicitSeparator)
        {
            // 只有空格分隔：优先按“学号 姓名 [成绩] / 姓名 [成绩] / 姓名 学号”理解；
            // 否则整行当作姓名（英文全名 "John Smith"、"Mary Jane Watson" 不被拆开截断）
            if (LooksLikeStudentId(parts[0]))
            {
                id = parts[0];
                if (parts.Length >= 3 && ParseScore(parts[^1]) is not null)
                {
                    scoreText = parts[^1];
                    name = string.Join(" ", parts[1..^1]);
                }
                else
                {
                    name = string.Join(" ", parts[1..]);
                }
            }
            else if (parts.Length >= 2 && ParseScore(parts[^1]) is not null)
            {
                scoreText = parts[^1];
                name = string.Join(" ", parts[..^1]);
            }
            else if (LooksLikeStudentId(parts[^1]))
            {
                id = parts[^1];
                name = string.Join(" ", parts[..^1]);
            }
            else
            {
                name = string.Join(" ", parts);
            }
            return;
        }

        // 有制表符/逗号/分号等明确分隔符
        if (parts.Length == 2)
        {
            if (LooksLikeStudentId(parts[0]) && !LooksLikeStudentId(parts[1]))
            {
                id = parts[0];
                name = parts[1];
            }
            else if (!LooksLikeStudentId(parts[0]) && LooksLikeStudentId(parts[1]))
            {
                name = parts[0];
                id = parts[1];
            }
            else
            {
                name = parts[0];
                scoreText = parts[1];
            }
            return;
        }

        // 三列及以上：先看前两列哪个像学号；都不像时按“姓名 / 成绩 / 备注”理解（第 3 列起不当学号）
        if (LooksLikeStudentId(parts[0]))
        {
            id = parts[0];
            name = parts[1];
            scoreText = parts[2];
        }
        else if (LooksLikeStudentId(parts[1]))
        {
            name = parts[0];
            id = parts[1];
            scoreText = parts[2];
        }
        else
        {
            name = parts[0];
            scoreText = parts[1];
        }
    }

    private static (string[] Parts, bool ExplicitSeparator) SplitLine(string line)
    {
        if (line.Contains('\t') || line.Contains(',') || line.Contains('，') || line.Contains(';') || line.Contains('；'))
        {
            return (line
                .Split(new[] { '\t', ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .ToArray(), true);
        }
        return (line
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToArray(), false);
    }

    private static bool LooksLikeStudentId(string text)
        => text.Length >= 4 && text.All(char.IsDigit);

    private static double? ParseScore(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim().TrimEnd('分', '点').Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && value >= 0 && value <= 1000)
            return value;
        return null;
    }

    // =========================================================================
    // 保存 / 取消
    // =========================================================================

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        StudentGrid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);

        var valid = new List<Student>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var dropped = 0;
        foreach (var student in _students)
        {
            if (student is null) continue;
            student.Id = (student.Id ?? "").Trim();
            student.Name = (student.Name ?? "").Trim();
            if (!student.IsValid || !seen.Add(student.Key))
            {
                dropped++;
                continue;
            }
            valid.Add(student);
        }

        if (valid.Count == 0)
        {
            StatusText.Text = "请至少填写一条有效记录：姓名和学号至少填一个。";
            MessageBox.Show(this, "请至少填写一位学生的姓名或学号。", "还差一点",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var name = string.IsNullOrWhiteSpace(NameBox.Text) ? "未命名花名册" : NameBox.Text.Trim();
            var subject = string.IsNullOrWhiteSpace(SubjectBox.Text) ? null : SubjectBox.Text.Trim();
            var roster = AppServices.Current.Rosters.CreateManual(name, valid, subject);
            AppServices.Current.Rosters.SetActive(roster.Id);
            Log.Info($"手动创建花名册：{roster.Name}，{valid.Count} 人");
            StatusText.Text = $"已保存“{roster.Name}”";
            Close();
        }
        catch (Exception ex)
        {
            Log.Error("手动保存花名册失败", ex);
            StatusText.Text = "保存失败：" + ex.Message;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
