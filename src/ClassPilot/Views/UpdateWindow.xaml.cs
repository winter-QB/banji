using System.IO;
using System.Windows;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Updates;

namespace ClassPilot.Views;

/// <summary>v1.8.0 自动更新提示：立即更新 / 明天提醒 / 跳过此版本。</summary>
public partial class UpdateWindow : Window
{
    private readonly UpdateInfo _info;
    private readonly AutoUpdateService _service = new();
    private bool _updating;

    public UpdateWindow(UpdateInfo info)
    {
        InitializeComponent();
        _info = info;
        TitleText.Text = $"发现新版本 v{info.Version}";
        SubtitleText.Text = $"当前版本 v{AutoUpdateService.CurrentVersionRaw} · 新版本 v{info.Version}";
        NotesBox.Text = string.IsNullOrWhiteSpace(info.Notes) ? "（发布说明为空）" : info.Notes;
    }

    private async void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        _updating = true;
        UpdateButton.IsEnabled = false;
        SnoozeButton.IsEnabled = false;
        SkipButton.IsEnabled = false;
        StatusText.Text = "正在下载更新包…";
        ProgressBar.Visibility = Visibility.Visible;
        try
        {
            var progress = new Progress<double>(p =>
            {
                ProgressBar.Value = p;
                StatusText.Text = $"正在下载更新包… {p:P0}";
            });
            var setup = await _service.DownloadAsync(_info, progress);
            StatusText.Text = "下载完成，准备重启安装…";
            var installDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            AutoUpdateService.LaunchUpdater(setup, installDir);
            Log.Info($"自动更新准备安装：{setup} → {installDir}");
            AppServices.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _updating = false;
            UpdateButton.IsEnabled = true;
            SnoozeButton.IsEnabled = true;
            SkipButton.IsEnabled = true;
            ProgressBar.Visibility = Visibility.Collapsed;
            StatusText.Text = "更新失败：" + ex.Message;
            MessageBox.Show($"更新失败：{ex.Message}\n\n可以稍后重试，或到 GitHub Releases 手动下载。",
                "ClassPilot 更新", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnSnoozeClick(object sender, RoutedEventArgs e)
    {
        var until = DateOnly.FromDateTime(DateTime.Now).AddDays(1);
        AppServices.Current.Settings.Update(s => s.UpdateSnoozeUntil = until);
        Log.Info($"用户选择明天再提醒更新（至 {until}）");
        Close();
    }

    private void OnSkipClick(object sender, RoutedEventArgs e)
    {
        AppServices.Current.Settings.Update(s => s.UpdateSkippedVersion = _info.Version.Raw);
        Log.Info($"用户跳过此版本：{_info.Version}");
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _service.Dispose();
    }
}
