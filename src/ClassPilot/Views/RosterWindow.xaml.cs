using System.Windows;
using System.Windows.Controls;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;

namespace ClassPilot.Views;

/// <summary>
/// 花名册管理窗口：左侧花名册列表（数量无上限），右侧学生表格。
/// 支持手动新建、导入、编辑信息、删除、设为当前、排序方式、抽签显示模式、成绩列开关。
/// </summary>
public partial class RosterWindow : Window
{
    private readonly ObservableCollection<RosterListItem> _items = new();
    private readonly ObservableCollection<Student> _students = new();
    // 编辑副本 → 载入时该行对应花名册学生的原始 Key；保存时按原始顺序写回，避免排序模式打乱原始顺序
    private readonly Dictionary<Student, string> _originalKeys = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> _originalOrder = new();
    private bool _suppressEvents;
    private bool _initialized;
    private bool _subscribed;
    private string? _selectedRosterId;
    private string? _selectedStudentKey;

    public RosterWindow()
    {
        InitializeComponent();
        RosterList.ItemsSource = _items;
        StudentGrid.ItemsSource = _students;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private static IRosterService Rosters => AppServices.Current.Rosters;

    // =========================================================================
    // 生命周期
    // =========================================================================

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            Rosters.Changed += OnRostersChanged;
            _subscribed = true;
        }
        catch (Exception ex)
        {
            Log.Error("花名册窗口订阅 Changed 失败", ex);
        }
        RefreshAll(keepSelection: false);
    }

    private void OnClosed(object sender, EventArgs e)
    {
        if (!_subscribed) return;
        _subscribed = false;
        try
        {
            AppServices.Current.Rosters.Changed -= OnRostersChanged;
        }
        catch
        {
            // 退出阶段忽略
        }
    }

    private void OnRostersChanged(object? sender, EventArgs e)
    {
        AppServices.RunOnUi(() => RefreshAll(keepSelection: true));
    }

    // =========================================================================
    // 刷新
    // =========================================================================

    private void RefreshAll(bool keepSelection)
    {
        var rosters = Rosters.Rosters;
        var activeId = Rosters.Active?.Id;
        var targetId = keepSelection ? _selectedRosterId ?? activeId : activeId;

        _suppressEvents = true;
        try
        {
            _items.Clear();
            foreach (var roster in rosters)
                _items.Add(new RosterListItem(roster, string.Equals(roster.Id, activeId, StringComparison.Ordinal)));

            RosterCountText.Text = $"{rosters.Count} 份";

            if (rosters.Count == 0)
            {
                _selectedRosterId = null;
                RosterList.SelectedItem = null;
                SetEmptyState(true);
                return;
            }

            SetEmptyState(false);
            var chosen = _items.FirstOrDefault(i => string.Equals(i.Roster.Id, targetId, StringComparison.Ordinal)) ?? _items[0];
            RosterList.SelectedItem = chosen;
            _selectedRosterId = chosen.Roster.Id;
        }
        finally
        {
            _suppressEvents = false;
        }

        if (_selectedRosterId is not null) LoadDetail(_selectedRosterId);
    }

    private void SetEmptyState(bool empty)
    {
        EmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        DetailArea.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        DeleteRosterButton.IsEnabled = !empty;
        SetActiveButton.IsEnabled = !empty;
        ResetPointsButton.IsEnabled = !empty;
        if (empty)
        {
            AddPointButton.IsEnabled = false;
            SubtractPointButton.IsEnabled = false;
        }
    }

    private void LoadDetail(string rosterId)
    {
        var roster = Rosters.Get(rosterId);
        if (roster is null)
        {
            RefreshAll(keepSelection: true);
            return;
        }

        if (!string.Equals(_selectedRosterId, roster.Id, StringComparison.Ordinal))
            _selectedStudentKey = null; // 切换花名册时清空学生选中
        _selectedRosterId = roster.Id;
        var activeId = Rosters.Active?.Id;
        var isActive = string.Equals(roster.Id, activeId, StringComparison.Ordinal);

        DetailNameText.Text = roster.Name;
        DetailMetaText.Text = BuildMeta(roster);
        SetActiveButton.IsEnabled = !isActive;
        SetActiveButton.Content = isActive ? "当前花名册" : "设为当前";

        _suppressEvents = true;
        try
        {
            DetailNameBox.Text = roster.Name;
            DetailSubjectBox.Text = roster.Subject ?? "";
            SortCombo.SelectedIndex = (int)roster.SortMode;
            DisplayCombo.SelectedIndex = roster.DisplayModeOverride switch
            {
                PickDisplayMode.StudentId => 1,
                PickDisplayMode.Name => 2,
                PickDisplayMode.Both => 3,
                _ => 0
            };

            // 只把花名册学生的“副本”放进表格：未点“保存修改”的编辑只在副本里，不会渗漏到已落盘/共享对象
            _students.Clear();
            _originalKeys.Clear();
            _originalOrder.Clear();
            _originalOrder.AddRange(roster.Students
                .Where(s => s is not null && s.IsValid)
                .Select(s => s.Key)
                .Distinct(StringComparer.Ordinal));
            var sorted = roster.SortedStudents();
            foreach (var student in sorted)
            {
                var copy = student.Clone();
                _originalKeys[copy] = student.Key;
                _students.Add(copy);
            }

            // 刷新后恢复之前选中的学生（加减积分会触发 Changed → 刷新，选中不能丢）
            Student? restore = null;
            if (_selectedStudentKey is not null)
            {
                restore = _students.FirstOrDefault(s =>
                    string.Equals(s.Key, _selectedStudentKey, StringComparison.Ordinal));
            }
            if (restore is null && _students.Count > 0) restore = _students[0];
            StudentGrid.SelectedItem = restore;
            _selectedStudentKey = restore?.Key;
        }
        finally
        {
            _suppressEvents = false;
        }

        UpdateScoreColumnVisibility();
        UpdatePointsButtons();
    }

    private static string BuildMeta(Roster roster)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(roster.Subject)) parts.Add(roster.Subject!.Trim());
        parts.Add($"{roster.Students.Count(s => s.IsValid)} 人");
        parts.Add(roster.SortMode switch
        {
            RosterSortMode.Score => "按成绩排序",
            RosterSortMode.Name => "按姓名排序",
            RosterSortMode.StudentId => "按学号排序",
            _ => "原始顺序"
        });
        parts.Add(roster.DisplayModeOverride switch
        {
            PickDisplayMode.StudentId => "抽签只显示学号",
            PickDisplayMode.Name => "抽签只显示姓名",
            PickDisplayMode.Both => "抽签显示学号+姓名",
            _ => "抽签显示跟随全局"
        });
        if (!string.IsNullOrWhiteSpace(roster.SourceFile))
            parts.Add("来源：" + Path.GetFileName(roster.SourceFile));
        return string.Join("  ·  ", parts);
    }

    private void UpdateScoreColumnVisibility()
    {
        if (StudentGrid.Columns.Count < 3) return;
        // 成绩列始终显示（原“显示成绩列”开关没有持久化字段，已移除以免误导）
        StudentGrid.Columns[2].Visibility = Visibility.Visible;
    }

    // =========================================================================
    // 交互
    // =========================================================================

    private void OnRosterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (RosterList.SelectedItem is RosterListItem item) LoadDetail(item.Roster.Id);
    }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _selectedRosterId is null) return;
        var roster = Rosters.Get(_selectedRosterId);
        if (roster is null) return;

        var mode = SortCombo.SelectedIndex switch
        {
            1 => RosterSortMode.Score,
            2 => RosterSortMode.Name,
            3 => RosterSortMode.StudentId,
            _ => RosterSortMode.Original
        };
        if (roster.SortMode == mode) return;

        roster.SortMode = mode;
        Rosters.Update(roster);
        StatusText.Text = "排序方式已改为：" + mode switch
        {
            RosterSortMode.Score => "按成绩",
            RosterSortMode.Name => "按姓名",
            RosterSortMode.StudentId => "按学号",
            _ => "原始顺序"
        };
    }

    private void OnDisplayModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _selectedRosterId is null) return;
        var roster = Rosters.Get(_selectedRosterId);
        if (roster is null) return;

        PickDisplayMode? mode = DisplayCombo.SelectedIndex switch
        {
            1 => PickDisplayMode.StudentId,
            2 => PickDisplayMode.Name,
            3 => PickDisplayMode.Both,
            _ => null
        };
        if (roster.DisplayModeOverride == mode) return;

        roster.DisplayModeOverride = mode;
        Rosters.Update(roster);
        StatusText.Text = mode is null
            ? "抽签显示已改为跟随全局设置（可在“设置”里调整）"
            : "抽签显示已改为：" + mode switch
            {
                PickDisplayMode.StudentId => "只显示学号",
                PickDisplayMode.Name => "只显示姓名",
                _ => "学号 + 姓名"
            };
    }

    // =========================================================================
    // 课堂积分
    // =========================================================================

    private void OnStudentSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = StudentGrid.SelectedItem as Student;
        _selectedStudentKey = selected is not null && _originalKeys.TryGetValue(selected, out var originalKey)
            ? originalKey
            : selected?.Key;
        UpdatePointsButtons();
    }

    private void UpdatePointsButtons()
    {
        var hasSelection = StudentGrid.SelectedItem is Student { IsValid: true };
        AddPointButton.IsEnabled = hasSelection;
        SubtractPointButton.IsEnabled = hasSelection;
        ResetPointsButton.IsEnabled = _selectedRosterId is not null;
    }

    private void OnAddPointClick(object sender, RoutedEventArgs e) => ChangeSelectedStudentPoints(1);

    private void OnSubtractPointClick(object sender, RoutedEventArgs e) => ChangeSelectedStudentPoints(-1);

    private void ChangeSelectedStudentPoints(int delta)
    {
        if (_selectedRosterId is null) return;
        StudentGrid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);

        if (StudentGrid.SelectedItem is not Student student || !student.IsValid)
        {
            StatusText.Text = "请先在表格里选中一名学生，再点加分 / 减分。";
            return;
        }

        var rosterId = _selectedRosterId;
        // 用载入时的原始 Key 定位学生：表格里的 Id/姓名可能被改过但未保存，不能拿未保存的 Key 去匹配
        var key = _originalKeys.TryGetValue(student, out var originalKey) ? originalKey : student.Key;
        try
        {
            Rosters.AddPoints(rosterId, key, delta); // 内部立即 Save + Changed，界面由 Changed 刷新
            var updated = Rosters.Get(rosterId)?.Students
                .FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.Ordinal));
            _selectedStudentKey = key;
            StatusText.Text = updated is null
                ? $"已{(delta > 0 ? "加" : "减")} 1 分"
                : $"“{updated.DisplayName}” {delta:+#;-#;0} 分，当前 {updated.Points} 分";
        }
        catch (Exception ex)
        {
            Log.Error("加减积分失败", ex);
            StatusText.Text = ex.Message;
        }
    }

    private void OnResetPointsClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRosterId is null) return;
        var roster = Rosters.Get(_selectedRosterId);
        if (roster is null) return;

        if (!roster.Students.Any(s => s.Points != 0))
        {
            StatusText.Text = "本花名册的积分已经都是 0 分了。";
            return;
        }

        var confirm = MessageBox.Show(this,
            $"确定要把“{roster.Name}”全部 {roster.Students.Count(s => s.IsValid)} 名学生的积分清零吗？\n清零后无法恢复。",
            "清零积分", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.OK) return;

        try
        {
            Rosters.ResetPoints(_selectedRosterId);
            StatusText.Text = "本花名册积分已全部清零";
        }
        catch (Exception ex)
        {
            Log.Error("清零积分失败", ex);
            StatusText.Text = ex.Message;
        }
    }

    private void OnSetActiveClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRosterId is null) return;
        Rosters.SetActive(_selectedRosterId);
        RefreshAll(keepSelection: true);
        StatusText.Text = "已设为当前抽签花名册";
    }

    private void OnToggleEditClick(object sender, RoutedEventArgs e)
    {
        EditPanel.Visibility = EditPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (EditPanel.Visibility == Visibility.Visible) DetailNameBox.Focus();
    }

    private void OnSaveEditClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRosterId is null) return;
        var roster = Rosters.Get(_selectedRosterId);
        if (roster is null) return;

        roster.Name = string.IsNullOrWhiteSpace(DetailNameBox.Text) ? "未命名花名册" : DetailNameBox.Text.Trim();
        roster.Subject = string.IsNullOrWhiteSpace(DetailSubjectBox.Text) ? null : DetailSubjectBox.Text.Trim();
        Rosters.Update(roster);
        EditPanel.Visibility = Visibility.Collapsed;
        StatusText.Text = "花名册信息已保存";
    }

    private void OnCancelEditClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRosterId is not null) LoadDetail(_selectedRosterId);
        EditPanel.Visibility = Visibility.Collapsed;
    }

    private void OnSaveStudentsClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRosterId is null) return;
        var roster = Rosters.Get(_selectedRosterId);
        if (roster is null) return;

        StudentGrid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);

        // 以表格里的编辑副本为准校验，未保存的修改只存在于副本中
        var byOriginalKey = new Dictionary<string, Student>(StringComparer.Ordinal);
        var seenNewKeys = new HashSet<string>(StringComparer.Ordinal);
        var dropped = 0;
        foreach (var student in _students)
        {
            if (student is null) continue;
            student.Id = (student.Id ?? "").Trim();
            student.Name = (student.Name ?? "").Trim();
            if (!student.IsValid || !seenNewKeys.Add(student.Key))
            {
                dropped++;
                continue;
            }
            if (!_originalKeys.TryGetValue(student, out var originalKey))
            {
                dropped++;
                continue;
            }
            byOriginalKey[originalKey] = student;
        }

        if (byOriginalKey.Count == 0)
        {
            MessageBox.Show(this, "请至少填写一位学生的姓名或学号。", "无法保存",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 按花名册原始顺序组装新列表；积分取当前服务里的值，避免覆盖期间发生的加减分
        var livePoints = roster.Students
            .Where(s => s is not null)
            .GroupBy(s => s.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Points, StringComparer.Ordinal);
        var valid = new List<Student>();
        foreach (var originalKey in _originalOrder)
        {
            if (!byOriginalKey.TryGetValue(originalKey, out var edited)) continue;
            var saved = edited.Clone();
            saved.Points = livePoints.TryGetValue(originalKey, out var points) ? points : edited.Points;
            valid.Add(saved);
        }
        if (valid.Count == 0)
        {
            MessageBox.Show(this, "请至少填写一位学生的姓名或学号。", "无法保存",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 保存后若选中的学生仍有效，按新 Key 恢复选中
        var selected = StudentGrid.SelectedItem as Student;
        if (selected is not null && byOriginalKey.Values.Contains(selected))
            _selectedStudentKey = selected.Key;

        roster.Students = valid;
        Rosters.Update(roster);
        StatusText.Text = dropped > 0
            ? $"已保存 {valid.Count} 人，忽略了 {dropped} 行空行或重复项"
            : $"已保存 {valid.Count} 人";
    }

    private void OnNewManualClick(object sender, RoutedEventArgs e)
    {
        AppServices.Current.ShowManualRosterDialog();
    }

    private void OnImportRosterClick(object sender, RoutedEventArgs e)
    {
        AppServices.Current.ShowRosterImport();
    }

    private void OnDeleteRosterClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRosterId is null) return;
        var roster = Rosters.Get(_selectedRosterId);
        if (roster is null) return;

        var confirm = MessageBox.Show(this,
            $"确定要删除花名册“{roster.Name}”（{roster.Students.Count(s => s.IsValid)} 人）吗？\n删除后无法恢复。",
            "删除花名册", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.OK) return;

        var removedName = roster.Name;
        Rosters.Remove(roster.Id);
        StatusText.Text = $"已删除花名册“{removedName}”";
    }
}

/// <summary>左侧列表项（花名册摘要）。</summary>
internal sealed class RosterListItem
{
    public RosterListItem(Roster roster, bool isActive)
    {
        Roster = roster;
        IsActive = isActive;
    }

    public Roster Roster { get; }
    public bool IsActive { get; }
    public string Name => Roster.Name;
    public string CountText => $"{Roster.Students.Count(s => s.IsValid)} 人";
    public Visibility ActiveVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;

    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Roster.Subject)) parts.Add(Roster.Subject!.Trim());
            parts.Add(Roster.SortMode switch
            {
                RosterSortMode.Score => "按成绩",
                RosterSortMode.Name => "按姓名",
                RosterSortMode.StudentId => "按学号",
                _ => "原始顺序"
            });
            return string.Join(" · ", parts);
        }
    }
}
