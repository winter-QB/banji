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
        GroupCountCombo.SelectedIndex = _cfg.Groups.Count switch { 4 => 0, 8 => 2, _ => 1 };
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
            Subtitle.Text = $"{roster.Name} · {_cfg.Groups.Count} 个小组";
        }
        catch (Exception ex)
        {
            Log.Error("生成小组积分分组失败", ex);
            Subtitle.Text = "生成分组失败：" + ex.Message;
        }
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
            plus.Click += (_, _) => ChangeScore(g.Name, 1);
            minus.Click += (_, _) => ChangeScore(g.Name, -1);
            buttons.Children.Add(plus);
            buttons.Children.Add(minus);
            Grid.SetColumn(buttons, 3);
            grid.Children.Add(buttons);

            border.Child = grid;
            CardsPanel.Children.Add(border);
        }
    }

    private void ChangeScore(string name, int delta)
    {
        var g = _cfg.Groups.FirstOrDefault(x => x.Name == name);
        if (g is null) return;
        g.Score += delta;
        Persist();
        RefreshCards();
    }

    private void OnGenerateClick(object sender, RoutedEventArgs e)
    {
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
