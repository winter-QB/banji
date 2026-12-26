using System.Windows;
using System.Windows.Controls;
using ClassPilot.Core.Ai;
using ClassPilot.Core.Boot;

namespace ClassPilot.Views;

public partial class AiProviderWindow : Window
{
    private bool _testing;

    public AiProviderWindow()
    {
        InitializeComponent();
        var ai = AppServices.Current.Settings.Current.Ai;
        foreach (var item in ProviderCombo.Items.OfType<ComboBoxItem>())
            if (string.Equals(item.Tag as string, ai.Provider, StringComparison.OrdinalIgnoreCase)) ProviderCombo.SelectedItem = item;
        if (ProviderCombo.SelectedIndex < 0) ProviderCombo.SelectedIndex = 0;
        BaseUrlBox.Text = ai.ApiBaseUrl;
        ModelBox.Text = ai.ApiModel;
        // v1.15：settings.json 里存的是 DPAPI 密文（dpapi:<base64>），这里解密后显示在 PasswordBox；旧版明文原样兼容。
        ApiKeyBox.Password = AiApiSecurity.UnprotectApiKey(ai.ApiKey);
        OnProviderChanged(null, null!);
    }

    private string Provider => (ProviderCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "local";

    private void OnProviderChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (BaseUrlBox is null) return;
        var deep = Provider == "deepseek";
        BaseUrlBox.IsEnabled = deep;
        ModelBox.IsEnabled = deep;
        ApiKeyBox.IsEnabled = deep;
        TestButton.IsEnabled = deep && !_testing;
        HintText.Text = deep
            ? "费用由 API 提供方按你的 Key 计费；本项目不垫付、不内置任何 Key。免费额度以提供方为准。"
            : "本地 Qwen 请在“AI 模型管理”里下载/加载；推荐 1.5B，3B 可作为更高质量的可选项。";
        if (!deep) TestResultText.Text = "";
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var provider = Provider;
        var key = ApiKeyBox.Password.Trim();
        if (provider == "deepseek" && key.Length == 0)
        {
            MessageBox.Show(this, "使用 DeepSeek API 需要填写你自己的 API Key；不想付费可以切回本地 Qwen。",
                "AI 服务设置", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var baseUrl = string.IsNullOrWhiteSpace(BaseUrlBox.Text) ? "https://api.deepseek.com/v1" : BaseUrlBox.Text.Trim();
        // v1.15：保存前校验 Base URL（仅 https；http 只允许本机回环地址）
        if (provider == "deepseek" && !AiApiSecurity.ValidateBaseUrl(baseUrl, out var urlError))
        {
            TestResultText.Text = urlError;
            MessageBox.Show(this, urlError, "AI 服务设置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var model = string.IsNullOrWhiteSpace(ModelBox.Text) ? "deepseek-chat" : ModelBox.Text.Trim();
        AppServices.Current.Settings.Update(s =>
        {
            s.Ai.Provider = provider;
            s.Ai.ApiBaseUrl = baseUrl;
            s.Ai.ApiModel = model;
            // v1.15：只保存 DPAPI 密文（dpapi:<base64>），不再把明文 Key 写进 settings.json
            s.Ai.ApiKey = AiApiSecurity.ProtectApiKey(key);
        });
        AppServices.Current.Settings.Save();
        Close();
    }

    /// <summary>v1.15：测试连接（GET /models 最小请求）；失败给出中文原因，不记录/显示完整 Key。</summary>
    private async void OnTestClick(object sender, RoutedEventArgs e)
    {
        if (_testing) return;
        if (Provider != "deepseek")
        {
            TestResultText.Text = "当前选择的是本地 Qwen，不经过 API，无需测试连接。";
            return;
        }
        var baseUrl = string.IsNullOrWhiteSpace(BaseUrlBox.Text) ? "https://api.deepseek.com/v1" : BaseUrlBox.Text.Trim();
        if (!AiApiSecurity.ValidateBaseUrl(baseUrl, out var urlError))
        {
            TestResultText.Text = urlError;
            return;
        }
        var key = ApiKeyBox.Password.Trim();
        if (key.Length == 0)
        {
            TestResultText.Text = "请先填写 API Key，再测试连接。";
            return;
        }
        var model = string.IsNullOrWhiteSpace(ModelBox.Text) ? "deepseek-chat" : ModelBox.Text.Trim();
        _testing = true;
        TestButton.IsEnabled = false;
        TestResultText.Text = "正在测试连接（GET /models）…";
        try
        {
            var result = await AiApiSecurity.TestConnectionAsync(baseUrl, model, key);
            TestResultText.Text = (result.Success ? "✔ " : "✘ ") + result.Message;
        }
        catch (Exception ex)
        {
            // 异常信息先脱敏，避免任何情况下把 Key 显示出来
            TestResultText.Text = "✘ 测试失败：" + AiApiSecurity.RedactSecret(AiApiSecurity.ShortMessage(ex), key);
        }
        finally
        {
            _testing = false;
            TestButton.IsEnabled = Provider == "deepseek";
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
