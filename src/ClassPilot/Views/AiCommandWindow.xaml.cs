using System.Windows;
using ClassPilot.Core.Ai;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Views;

/// <summary>v1.10.0：AI 指令窗口，先展示计划，再由用户确认执行。</summary>
public partial class AiCommandWindow : Window
{
    private readonly AiCommandService _commands = new();
    private AiCommandPlan? _plan;
    private bool _busy;

    public AiCommandWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => RefreshProviderText();
    }

    private void OnProviderSettingsClick(object sender, RoutedEventArgs e)
    {
        new AiProviderWindow { Owner = this }.ShowDialog();
        RefreshProviderText();
    }

    private void RefreshProviderText()
    {
        var ai = AppServices.Current.Settings.Current.Ai;
        // v1.15：ApiKey 可能是 DPAPI 密文，用解密后的可用性来判断（解密失败时不要误显示为 DeepSeek）
        ProviderText.Text = string.Equals(ai.Provider, "deepseek", StringComparison.OrdinalIgnoreCase) && AiApiSecurity.HasUsableApiKey(ai.ApiKey)
            ? $"当前提供方：DeepSeek API（{ai.ApiModel}）"
            : $"当前提供方：本地 Qwen（{(AppServices.Current.Ai.LoadedModelName ?? "未加载")}）";
    }

    private void OnExampleRotateClick(object sender, RoutedEventArgs e)
        => InputBox.Text = "把座位表整体向右移一列，然后前三排和后四排都向后轮换";

    private void OnExampleTimerClick(object sender, RoutedEventArgs e)
        => InputBox.Text = "开始一个10分钟倒计时";

    private async void OnAnalyzeClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        AnalyzeButton.IsEnabled = false;
        ExecuteButton.IsEnabled = false;
        PlanText.Text = "正在让模型理解…";
        ResultText.Text = "等待确认。";
        try
        {
            _plan = await _commands.PlanAsync(InputBox.Text);
            PlanText.Text = _plan.Reply.Length > 0 ? _plan.Reply + "\n" + _plan.Summary : _plan.Summary;
            ExecuteButton.IsEnabled = _plan.Known;
        }
        catch (Exception ex)
        {
            Log.Error("AI 指令解析失败", ex);
            PlanText.Text = "解析失败：" + ex.Message;
        }
        finally
        {
            _busy = false;
            AnalyzeButton.IsEnabled = true;
        }
    }

    private async void OnExecuteClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _plan is null || !_plan.Known) return;
        _busy = true;
        ExecuteButton.IsEnabled = false;
        try
        {
            ResultText.Text = await _commands.ExecuteAsync(_plan);
            FooterText.Text = "已执行。操作是确定性的，不提供自动撤销；如结果不符合预期，需要手动改回。";
        }
        catch (Exception ex)
        {
            Log.Error("AI 指令执行失败", ex);
            ResultText.Text = "执行失败：" + ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }
}
