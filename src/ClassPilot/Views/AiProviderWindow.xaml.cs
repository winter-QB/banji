using System.Windows;
using System.Windows.Controls;
using ClassPilot.Core.Boot;

namespace ClassPilot.Views;

public partial class AiProviderWindow : Window
{
    public AiProviderWindow()
    {
        InitializeComponent();
        var ai = AppServices.Current.Settings.Current.Ai;
        foreach (var item in ProviderCombo.Items.OfType<ComboBoxItem>())
            if (string.Equals(item.Tag as string, ai.Provider, StringComparison.OrdinalIgnoreCase)) ProviderCombo.SelectedItem = item;
        if (ProviderCombo.SelectedIndex < 0) ProviderCombo.SelectedIndex = 0;
        BaseUrlBox.Text = ai.ApiBaseUrl;
        ModelBox.Text = ai.ApiModel;
        ApiKeyBox.Password = ai.ApiKey;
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
        HintText.Text = deep
            ? "费用由 API 提供方按你的 Key 计费；本项目不垫付、不内置任何 Key。免费额度以提供方为准。"
            : "本地 Qwen 请在“AI 模型管理”里下载/加载；推荐 1.5B，3B 可作为更高质量的可选项。";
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
        var model = string.IsNullOrWhiteSpace(ModelBox.Text) ? "deepseek-chat" : ModelBox.Text.Trim();
        AppServices.Current.Settings.Update(s =>
        {
            s.Ai.Provider = provider;
            s.Ai.ApiBaseUrl = baseUrl;
            s.Ai.ApiModel = model;
            s.Ai.ApiKey = key;
        });
        AppServices.Current.Settings.Save();
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
