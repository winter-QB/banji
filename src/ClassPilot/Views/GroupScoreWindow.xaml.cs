using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Grouping;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;

namespace ClassPilot.Views;

/// <summary>v1.10.0：小组积分榜。分组结果来自 GroupingService，分数本地持久化。</summary>
public partial class GroupScoreWindow : Window
{
    private GroupScoreSettings _cfg = new();
    private bool _ready;
    private static readonly SolidColorBrush Ink = new(Color.FromRgb(0x1F, 0x23, 0x29));
    private static readonly SolidColorBrush Muted = new(Color.FromRgb(0x8A, 0x93, 0xA3));
    private static readonly SolidColorBrush Brand = new(Color.FromRgb(0x31, 0x7F, 0xFF));

    public GroupScoreWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private static AppServices Svc => AppServices.Current;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_ready) return;
        _ready = true;
        _cfg = Svc.Settings.Current.GroupScore.Clone();
        _cfg.Normalize();
        SyncGroupCountCombo(_cfg.Groups.Count);
        if (_cfg.Groups.Count == 0) GenerateGroups();
        RefreshCards();
        if (_cfg.Groups.Count > 0)
        {
            var roster = Svc.Rosters.Get(_cfg.RosterId) ?? Svc.Rosters.Active ?? Svc.Rosters.Rosters.FirstOrDefault();
            Subtitle.Text = roster is null ? $"已保存的 {_cfg.Groups.Count} 个小组" : $"{roster.Name} · {_cfg.Groups.Count} 个小组";
        }
    }

    private void GenerateGroups()
    {
        try
        {
            var roster = Svc.Rosters.Active ?? Svc.Rosters.Rosters.FirstOrDefault();
            if (roster is null)
            {
                Subtitle.Text = "还没有花名册，请先在“花名册管理”中导入。";
                return;
            }
            var count = int.TryParse((GroupCountCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var n) ? n : 6;
            var result = Svc.Grouping.Group(new GroupingOptions { GroupCount = count, BalanceByScore = false });
            _cfg = new GroupScoreSettings { RosterId = roster.Id };
            _cfg.Groups = result.Groups.Select(g => new GroupScoreItem
            {
                Name = g.Name,
                Score = 0,
                Members = g.Students.Select(s => s.DisplayName).ToList()
            }).ToList();
            Persist();
            SyncGroupCountCombo(_cfg.Groups.Count);
            Subtitle.Text = $"{roster.Name} · {_cfg.Groups.Count} 个小组";
        }
        catch (Exception ex)
        {
            Log.Error("生成小组积分分组失败", ex);
            Subtitle.Text = "生成分组失败：" + ex.Message;
        }
    }

    /// <summary>
    /// 让“组数”下拉框显示磁盘上实际的小组数：4/6/8 用固定项，其它组数（如 5、7、10、12）动态加入一项并选中。
    /// 之前用 switch 把非 4/8 的组数一律显示成 6，会误导用户以为当前是 6 组。
    /// </summary>
    private void SyncGroupCountCombo(int count)
    {
        if (count <= 0)
        {
            GroupCountCombo.SelectedIndex = 0;
            return;
        }
        var tag = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var item = GroupCountCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, tag, StringComparison.Ordinal));
        if (item is null)
        {
            item = new ComboBoxItem { Content = tag, Tag = tag };
            GroupCountCombo.Items.Add(item);
        }
        GroupCountCombo.SelectedItem = item;
    }

    private void Persist()
    {
        var snapshot = _cfg.Clone();
        Svc.Settings.Update(s => s.GroupScore = snapshot);
        Svc.Settings.Save();
    }

    private void RefreshCards()
    {
        CardsPanel.Children.Clear();
        if (_cfg.Groups.Count == 0)
        {
            CardsPanel.Children.Add(new TextBlock { Text = "暂无小组。", Foreground = Muted, FontSize = 14, Margin = new Thickness(4) });
            return;
        }
        var ordered = _cfg.Groups.OrderByDescending(g => g.Score).ThenBy(g => g.Name).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var g = ordered[i];
            var border = new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            var rank = new TextBlock
            {
                Text = (i + 1).ToString(), FontSize = 28, FontWeight = FontWeights.Bold,
                Foreground = i == 0 ? new SolidColorBrush(Color.FromRgb(0xE6, 0x9B, 0x1E)) : Muted,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(rank, 0);
            grid.Children.Add(rank);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = g.Name, FontSize = 19, FontWeight = FontWeights.Bold, Foreground = Ink });
            info.Children.Add(new TextBlock
            {
                Text = string.Join("、", g.Members), FontSize = 11.5, Foreground = Muted,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0)
            });
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            var score = new TextBlock
            {
                Text = g.Score.ToString(), FontSize = 32, FontWeight = FontWeights.Bold,
                Foreground = Brand, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(score, 2);
            grid.Children.Add(score);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            var plus = new Button
            {
                Content = new TextBlock { Text = "+1", Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 15 },
                Width = 68, Height = 36, Background = Brand, BorderThickness = new Thickness(0)
            };
            var minus = new Button
            {
                Content = new TextBlock { Text = "−1", Foreground = Ink, FontSize = 15 },
                Width = 68, Height = 36, Margin = new Thickness(8, 0, 0, 0)
            };
            // 按组对象（而不是组名）加减分：重名小组不会串分
            plus.Click += (_, _) => ChangeScore(g, 1);
            minus.Click += (_, _) => ChangeScore(g, -1);
            buttons.Children.Add(plus);
            buttons.Children.Add(minus);
            Grid.SetColumn(buttons, 3);
            grid.Children.Add(buttons);

            border.Child = grid;
            CardsPanel.Children.Add(border);
        }
    }

    private void ChangeScore(GroupScoreItem group, int delta)
    {
        // 用对象引用定位到 _cfg.Groups 里的原始条目；同名小组互不影响
        var index = _cfg.Groups.FindIndex(x => ReferenceEquals(x, group));
        if (index < 0) return;
        _cfg.Groups[index].Score += delta;
        Persist();
        RefreshCards();
    }

    private void OnGenerateClick(object sender, RoutedEventArgs e)
    {
        if (_cfg.Groups.Count > 0)
        {
            var total = _cfg.Groups.Sum(g => Math.Max(0, g.Score));
            var message = total > 0
                ? $"重新生成分组会覆盖当前 {_cfg.Groups.Count} 个小组，并清空已累计的 {total} 分。\n\n确定继续吗？"
                : $"重新生成分组会覆盖当前 {_cfg.Groups.Count} 个小组及其成员名单。\n\n确定继续吗？";
            if (MessageBox.Show(this, message, "重新生成分组", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
        }
        GenerateGroups();
        RefreshCards();
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "确定把所有小组分数清零吗？", "小组积分榜", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        foreach (var g in _cfg.Groups) g.Score = 0;
        Persist();
        RefreshCards();
    }
}
