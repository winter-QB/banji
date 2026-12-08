using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Banji.Core.Boot;
using Banji.Core.Infrastructure;
using Banji.Core.Remote;
using QRCoder;

namespace Banji.Views;

/// <summary>v1.8.0：手机遥控管理窗口（启动/停止服务、二维码、配对码、已连接设备）。</summary>
public partial class RemoteControlWindow : Window
{
    private readonly DispatcherTimer _refreshTimer;

    public RemoteControlWindow()
    {
        InitializeComponent();
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _refreshTimer.Tick += (_, _) => RefreshStatus();
        Loaded += (_, _) =>
        {
            _refreshTimer.Start();
            RefreshStatus();
        };
        Closed += (_, _) => _refreshTimer.Stop();
    }

    private static RemoteControlService? Service =>
        AppServices.IsInitialized ? AppServices.Current.RemoteControl : null;

    private void RefreshStatus()
    {
        try
        {
            var service = Service;
            if (service is null)
            {
                StatusText.Text = "服务尚未初始化。";
                AddressText.Text = "—";
                QrImage.Source = null;
                QrHint.Text = "请重启班机后重试。";
                return;
            }
            var running = service.IsRunning;
            StartButton.IsEnabled = !running;
            StopButton.IsEnabled = running;
            StatusText.Text = running
                ? "服务运行中：手机连接同一 Wi-Fi，扫码或输入配对码即可控制班机。"
                : "服务未启动。点击「启动服务」后，手机与教室电脑需在同一 Wi-Fi。";
            AddressText.Text = running ? service.Url ?? "—" : "未启动";
            if (running && QrImage.Source is null)
            {
                ShowQr(service.Url!);
                QrHint.Text = "手机扫码打开控制页面；连接需要下方配对码。";
            }
            var sessions = service.Sessions();
            SessionsList.ItemsSource = sessions.Select(s =>
                $"{s.RoleName} · {s.Ip} · 连接 {s.CreatedAt:HH:mm} · 最近 {s.LastSeen:HH:mm}").ToList();
            if (sessions.Count == 0) SessionsList.ItemsSource = new[] { "暂无设备连接" };
        }
        catch (Exception ex)
        {
            Log.Warn($"刷新手机遥控状态失败：{ex.Message}");
        }
    }

    private void OnStartClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = AppServices.Current.Settings;
            settings.Update(s => s.RemoteControlEnabled = true);
            var ok = Service?.Start(settings.Current.RemoteControlPort) == true;
            if (!ok) MessageBox.Show("启动失败：端口被占用或系统限制，请重试。", "手机遥控",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            var port = Service?.Port ?? 0;
            if (port > 0) settings.Update(s => s.RemoteControlPort = port);
            QrImage.Source = null;
            RefreshStatus();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"启动失败：{ex.Message}", "手机遥控", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnStopClick(object sender, RoutedEventArgs e)
    {
        try
        {
            AppServices.Current.Settings.Update(s => s.RemoteControlEnabled = false);
            Service?.Stop();
            QrImage.Source = null;
            CodeText.Text = "";
            RefreshStatus();
        }
        catch (Exception ex)
        {
            Log.Warn($"停止手机遥控失败：{ex.Message}");
        }
    }

    private void OnGenerateCode(object sender, RoutedEventArgs e)
    {
        try
        {
            var service = Service;
            if (service is null || !service.IsRunning) { MessageBox.Show("请先启动服务。", "手机遥控"); return; }
            var role = (sender as FrameworkElement)?.Tag?.ToString() switch
            {
                "Student" => RemoteRole.Student,
                "Manager" => RemoteRole.Manager,
                _ => RemoteRole.ReadOnly
            };
            var (code, expires) = service.GeneratePairCode(role);
            CodeText.Text = $"{RemoteRoles.ToChinese(role)}配对码：{code}（{expires:HH:mm} 前有效，一次使用）";
            ShowQr(service.Url + "?pair=" + code);
            QrHint.Text = "手机扫码可直接连接；也可以手动输入配对码。";
            Log.Info($"手机遥控已生成配对码：{RemoteRoles.ToChinese(role)}（{code}）");
        }
        catch (Exception ex)
        {
            Log.Warn($"生成配对码失败：{ex.Message}");
        }
    }

    private void OnRevokeAll(object sender, RoutedEventArgs e)
    {
        try
        {
            Service?.RevokeAllSessions();
            RefreshStatus();
        }
        catch (Exception ex)
        {
            Log.Warn($"断开全部设备失败：{ex.Message}");
        }
    }

    private void ShowQr(string text)
    {
        try
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.Q);
            var png = new PngByteQRCode(data).GetGraphic(8);
            var image = new BitmapImage();
            using var stream = new MemoryStream(png);
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            QrImage.Source = image;
        }
        catch (Exception ex)
        {
            Log.Warn($"生成二维码失败：{ex.Message}");
            QrImage.Source = null;
        }
    }
}
