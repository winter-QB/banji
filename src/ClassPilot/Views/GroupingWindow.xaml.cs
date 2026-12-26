using System.Text;
using System.Windows;
using System.Windows.Controls;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;
using Microsoft.Win32;

namespace ClassPilot.Views;

/// <summary>
/// 随机分组窗口（第二轮新增）：选花名册 / 组数 / 是否按成绩均衡 → 生成结果卡片。
/// 支持重新分组、复制文本、导出 CSV。窗口由 <c>AppServices.ShowGroupingWindow()</c> 创建（无参构造）。
/// </summary>
public partial class GroupingWindow : Window
{
    /// <summary>UI 上允许选择的最大组数（服务还会按人数收敛）。</summary>
    private const int MaxUiGroupCount = 12;

    private readonly ObservableCollection<RosterChoiceItem> _rosterChoices = new();
    private readonly ObservableCollection<GroupCardItem> _cards = new();
    private GroupingResult? _result;
    // 上一次结果对应的花名册 Id 与名单快照；花名册被外部切换/名单变化后用于判断旧结果是否失效
    private string? _resultRosterId;
    private string? _resultSnapshot;
    // 用户未手动改选花名册时跟随 Active（设置里的 ActiveRosterId 变化）
    private bool _followActive = true;
    private string? _lastActiveId;
    private bool _initialized;
    private bool _suppressEvents;
    private bool _subscribed;

    public GroupingWindow()
    {
        InitializeComponent();
        RosterCombo.ItemsSource = _rosterChoices;
        ResultList.ItemsSource = _cards;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private static IGroupingService Grouping => AppServices.Current.Grouping;

    // =========================================================================
    // 生命周期
    // =========================================================================

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            AppServices.Current.Rosters.Changed += OnRostersChanged;
            AppServices.Current.Settings.Changed += OnSettingsChanged;
            _subscribed = true;
        }
        catch (Exception ex)
        {
            Log.Error("分组窗口订阅花名册变化失败", ex);
        }
        RefreshRosterChoices();
    }

    private void OnClosed(object sender, EventArgs e)
    {
        if (!_subscribed) return;
        _subscribed = false;
        try
        {
            AppServices.Current.Rosters.Changed -= OnRostersChanged;
            AppServices.Current.Settings.Changed -= OnSettingsChanged;
        }
        catch
        {
            // 退出阶段忽略
        }
    }

    private void OnRostersChanged(object? sender, EventArgs e)
    {
        AppServices.RunOnUi(RefreshRosterChoices);
    }

    /// <summary>外部切换了当前花名册（设置里的 ActiveRosterId 变化）：未手动改选时跟随 Active，并校验旧结果。</summary>
    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        AppServices.RunOnUi(() =>
        {
            try
            {
                var activeId = AppServices.Current.Rosters.Active?.Id;
                if (string.Equals(activeId, _lastActiveId, StringComparison.Ordinal)) return;
                _lastActiveId = activeId;
                if (_followActive)
                {
                    RefreshRosterChoices();
                    return;
                }
                UpdateGroupCountChoices();
                UpdateControlsState();
                ValidateResultAgainstSelection();
            }
            catch (Exception ex)
            {
                Log.Error("分组窗口响应当前花名册切换失败", ex);
            }
        });
    }

    // =========================================================================
    // 选项
    // =========================================================================

    private void RefreshRosterChoices()
    {
        try
        {
            var service = AppServices.Current.Rosters;
            var activeId = service.Active?.Id;
            var previousId = (RosterCombo.SelectedItem as RosterChoiceItem)?.Id;
            _lastActiveId = activeId;

            _suppressEvents = true;
            try
            {
                _rosterChoices.Clear();
                foreach (var roster in service.Rosters)
                    _rosterChoices.Add(new RosterChoiceItem(roster, roster.Students.Count(s => s.IsValid)));

                // 未手动改选过花名册时始终跟随 Active；手动选过则保持用户当前选择
                var targetId = _followActive && activeId is not null ? activeId : previousId ?? activeId;
                var index = targetId is null
                    ? -1
                    : _rosterChoices.ToList().FindIndex(c => string.Equals(c.Id, targetId, StringComparison.Ordinal));
                if (index < 0 && _rosterChoices.Count > 0) index = 0;
                RosterCombo.SelectedIndex = index;
            }
            finally
            {
                _suppressEvents = false;
            }

            UpdateGroupCountChoices();
            UpdateControlsState();
            ValidateResultAgainstSelection();
        }
        catch (Exception ex)
        {
            Log.Error("加载分组窗口花名册失败", ex);
            StatusText.Text = "加载花名册失败：" + ex.Message;
        }
    }

    private void UpdateGroupCountChoices()
    {
        var studentCount = SelectedRosterStudentCount();
        var maxGroups = Math.Min(MaxUiGroupCount, studentCount);
        var previous = GroupCountCombo.SelectedItem is int count ? count : 4;

        _suppressEvents = true;
        try
        {
            GroupCountCombo.Items.Clear();
            for (var n = 2; n <= maxGroups; n++) GroupCountCombo.Items.Add(n);
            if (GroupCountCombo.Items.Count > 0)
            {
                var target = Math.Clamp(previous, 2, maxGroups);
                GroupCountCombo.SelectedItem = target;
                if (GroupCountCombo.SelectedIndex < 0) GroupCountCombo.SelectedIndex = 0;
            }
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private int SelectedRosterStudentCount()
        => (RosterCombo.SelectedItem as RosterChoiceItem)?.StudentCount ?? 0;

    private void UpdateControlsState()
    {
        // XAML 加载期间（InitializeComponent）控件可能还没创建完，直接跳过
        if (!_initialized || StatusText is null || GenerateButton is null || RosterCombo is null) return;

        var studentCount = SelectedRosterStudentCount();
        var hasRoster = RosterCombo.SelectedItem is RosterChoiceItem item && item.StudentCount > 0;
        var canGenerate = hasRoster && studentCount >= 2;

        GenerateButton.IsEnabled = canGenerate;
        RegenerateButton.IsEnabled = canGenerate && _result is not null;
        CopyButton.IsEnabled = _result is not null;
        ExportButton.IsEnabled = _result is not null;

        if (_rosterChoices.Count == 0)
        {
            StatusText.Text = "还没有花名册：请先在“花名册管理”里导入或手动录入一份学生名单。";
        }
        else if (!hasRoster)
        {
            StatusText.Text = "这份花名册还没有学生，请先在“花名册管理”里补充名单。";
        }
        else if (!canGenerate)
        {
            StatusText.Text = $"至少需要 2 名学生才能分组（当前只有 {studentCount} 人）。";
        }
        else if (_result is null)
        {
            StatusText.Text = "选择组数后点“生成分组”。分组结果会显示在上方，可复制或导出 CSV。";
        }
    }

    private void OnRosterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _suppressEvents) return;
        // 用户手动改选了花名册：此后不再被外部 Active 切换带走
        _followActive = false;
        UpdateGroupCountChoices();
        UpdateControlsState();
        ValidateResultAgainstSelection();
    }

    private void OnOptionsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _suppressEvents) return;
        UpdateControlsState();
    }

    private void OnOptionsChanged(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _suppressEvents) return;
        UpdateControlsState();
    }

    // =========================================================================
    // 生成 / 复制 / 导出
    // =========================================================================

    private void OnGenerateClick(object sender, RoutedEventArgs e)
    {
        if (RosterCombo.SelectedItem is not RosterChoiceItem rosterItem)
        {
            StatusText.Text = "请先选择一份花名册。";
            return;
        }

        var options = new GroupingOptions
        {
            GroupCount = GroupCountCombo.SelectedItem is int count ? count : 4,
            BalanceByScore = BalanceCheck.IsChecked == true,
            Title = "随机分组结果"
        };

        try
        {
            var result = AppServices.Current.Grouping.Group(options, rosterItem.Id);
            _resultRosterId = rosterItem.Id;
            _resultSnapshot = BuildRosterSnapshot(AppServices.Current.Rosters.Get(rosterItem.Id));
            ShowResult(result);
            StatusText.Text = $"已把“{result.RosterName}”的 {result.TotalStudents} 名学生分成 {result.Groups.Count} 组。";

            try
            {
                if (AppServices.Current.Settings.Current.EnableGrowth)
                    AppServices.Current.Growth.RecordGroup();
            }
            catch (Exception growthEx)
            {
                Log.Error("养成统计记录分组失败", growthEx);
            }
        }
        catch (Exception ex)
        {
            Log.Error("生成随机分组失败", ex);
            StatusText.Text = "分组失败：" + ex.Message;
            MessageBox.Show(this, ex.Message, "无法分组", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ShowResult(GroupingResult result)
    {
        _result = result;
        _cards.Clear();
        foreach (var group in result.Groups)
        {
            // 平均分口径：只统计有成绩的学生；全组无成绩（或空组）时只显示人数，不显示“平均分 0”以免误读
            var scored = group.Students.Where(s => s.Score.HasValue).Select(s => s.Score!.Value).ToList();
            var meta = scored.Count == 0
                ? $"{group.Students.Count} 人"
                : $"{group.Students.Count} 人 · 平均分 {scored.Average():0.#}";

            _cards.Add(new GroupCardItem
            {
                Title = group.Name,
                Meta = meta,
                Members = group.Students.Count == 0
                    ? "（空组）"
                    : string.Join("、", group.Students.Select(s => s.DisplayName))
            });
        }

        EmptyResultPanel.Visibility = Visibility.Collapsed;
        RegenerateButton.IsEnabled = true;
        CopyButton.IsEnabled = true;
        ExportButton.IsEnabled = true;
        UpdateControlsState();
    }

    private static string BuildRosterSnapshot(ClassPilot.Core.Models.Roster? roster)
    {
        if (roster is null) return "";
        return string.Join("\u0001", roster.Students
            .Where(s => s.IsValid)
            .Select(s => s.Key + "\u0002" + s.Name.Trim() + "\u0002" + (s.Score?.ToString("R", CultureInfo.InvariantCulture) ?? "")));
    }

    /// <summary>
    /// 旧分组结果是否还对应当前选中的花名册与名单：不一致就清空结果并提示，避免把旧名单的结果复制/导出。
    /// </summary>
    private void ValidateResultAgainstSelection()
    {
        if (_result is null) return;
        var selected = RosterCombo.SelectedItem as RosterChoiceItem;
        if (selected is null || !string.Equals(selected.Id, _resultRosterId, StringComparison.Ordinal))
        {
            InvalidateResult("当前选择的花名册已变化，上一次分组结果已失效，请重新生成。");
            return;
        }
        var roster = AppServices.Current.Rosters.Get(selected.Id);
        if (!string.Equals(BuildRosterSnapshot(roster), _resultSnapshot, StringComparison.Ordinal))
            InvalidateResult("花名册名单已变化，上一次分组结果已失效，请重新生成。");
    }

    private void InvalidateResult(string message)
    {
        _result = null;
        _resultRosterId = null;
        _resultSnapshot = null;
        _cards.Clear();
        if (EmptyResultPanel is not null) EmptyResultPanel.Visibility = Visibility.Visible;
        if (RegenerateButton is not null) RegenerateButton.IsEnabled = false;
        if (CopyButton is not null) CopyButton.IsEnabled = false;
        if (ExportButton is not null) ExportButton.IsEnabled = false;
        UpdateControlsState();
        // UpdateControlsState 会写默认提示；失效提示放在它之后，避免被覆盖
        if (StatusText is not null) StatusText.Text = message;
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (_result is null) return;
        try
        {
            Clipboard.SetText(_result.ToPlainText());
            StatusText.Text = "分组结果已复制到剪贴板，可直接粘贴到微信 / Word。";
        }
        catch (Exception ex)
        {
            Log.Error("复制分组结果失败", ex);
            StatusText.Text = "复制失败，请重试一次（剪贴板可能被其他程序占用）。";
        }
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_result is null) return;

        var dialog = new SaveFileDialog
        {
            Title = "导出分组结果",
            Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
            DefaultExt = ".csv",
            FileName = $"分组结果_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("组别,序号,学号,姓名,成绩,积分");
            foreach (var group in _result.Groups)
            {
                var index = 0;
                foreach (var student in group.Students)
                {
                    index++;
                    sb.AppendLine(string.Join(",",
                        Csv(group.Name),
                        index.ToString(),
                        Csv(student.DisplayId),
                        Csv(student.DisplayName),
                        student.Score?.ToString("0.##") ?? "",
                        student.Points.ToString()));
                }
            }

            File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            StatusText.Text = "已导出：" + dialog.FileName;
        }
        catch (Exception ex)
        {
            Log.Error("导出分组 CSV 失败", ex);
            StatusText.Text = "导出失败：" + ex.Message;
        }
    }

    private static string Csv(string? value)
    {
        var text = value ?? "";
        if (text.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}

/// <summary>花名册下拉项。</summary>
internal sealed class RosterChoiceItem
{
    public RosterChoiceItem(Roster roster, int studentCount)
    {
        Id = roster.Id;
        Name = roster.Name;
        StudentCount = studentCount;
        Display = $"{roster.Name}（{studentCount} 人）";
    }

    public string Id { get; }
    public string Name { get; }
    public int StudentCount { get; }
    public string Display { get; }

    public override string ToString() => Display;
}

/// <summary>结果卡片数据。</summary>
internal sealed class GroupCardItem
{
    public string Title { get; init; } = "";
    public string Meta { get; init; } = "";
    public string Members { get; init; } = "";
}
