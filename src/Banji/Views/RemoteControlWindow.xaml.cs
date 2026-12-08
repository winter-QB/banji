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
    private readonly List<PermanentAccessKey> _permanentKeys = new();
    private bool _relayUiLoaded;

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

    private void OnGeneratePermanent(object sender, RoutedEventArgs e)
    {
        try
        {
            var owner = PermanentOwnerBox.Text.Trim();
            if (string.IsNullOrEmpty(owner))
            {
                MessageBox.Show("请填写所有者（必填）。", "永久授权密码", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var subject = PermanentSubjectBox.Text.Trim();
            var isClassTeacher = PermanentClassTeacherBox.IsChecked == true;
            var key = Service?.PermanentKeys.Create(owner, subject, isClassTeacher);
            if (key is null) return;
            PermanentCodeText.Text = $"永久密码：{key.Code}（只显示这一次，请立即保存！）";
            MessageBox.Show(
                $"永久授权密码：{key.Code}\n\n⚠ 只显示这一次，关闭后无法再查看！\n请立即保存并交给 {owner}。\n所有者：{owner}\n科目：{(string.IsNullOrEmpty(subject) ? "未填写" : subject)}\n班主任：{(isClassTeacher ? "是" : "否")}",
                "请保存永久密码", MessageBoxButton.OK, MessageBoxImage.Warning);
            PermanentOwnerBox.Text = "";
            PermanentSubjectBox.Text = "";
            PermanentClassTeacherBox.IsChecked = false;
            RefreshPermanentList();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"生成失败：{ex.Message}", "永久授权密码", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnDeletePermanent(object sender, RoutedEventArgs e)
    {
        try
        {
            var index = PermanentKeysList.SelectedIndex;
            if (index < 0 || index >= _permanentKeys.Count)
            {
                MessageBox.Show("请先在列表里选中要删除的永久密码。", "永久授权密码");
                return;
            }
            var key = _permanentKeys[index];
            if (PermanentAccessStore.IsDeveloperId(key.Id))
            {
                MessageBox.Show("开发者的固定密码不可删除。", "永久授权密码");
                return;
            }
            if (MessageBox.Show($"确定删除「{key.OwnerName}」的永久密码？对方会立即失效。", "删除永久密码",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            Service?.PermanentKeys.Delete(key.Id);
            PermanentCodeText.Text = "";
            RefreshPermanentList();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"删除失败：{ex.Message}", "永久授权密码", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RefreshPermanentList()
    {
        try
        {
            _permanentKeys.Clear();
            if (Service is not null) _permanentKeys.AddRange(Service.PermanentKeys.Snapshot());
            _permanentKeys.Add(Service?.PermanentKeys.DeveloperKey ?? new PermanentAccessKey
            {
                Id = PermanentAccessStore.DeveloperId,
                Code = PermanentAccessStore.DeveloperCode,
                OwnerName = PermanentAccessStore.DeveloperName,
                IsClassTeacher = true
            });
            PermanentKeysList.ItemsSource = _permanentKeys.Select(k =>
                k.Id == PermanentAccessStore.DeveloperId
                    ? $"{k.OwnerName} · 班主任 · 固定密码（不可删除）"
                    : $"{k.OwnerName}{(string.IsNullOrWhiteSpace(k.Subject) ? "" : " · " + k.Subject)}{(k.IsClassTeacher ? " · 班主任" : "")} · 创建 {k.CreatedAt:MM-dd HH:mm}")
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Warn($"刷新永久密码列表失败：{ex.Message}");
        }
    }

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
            RefreshPermanentList();
            if (!_relayUiLoaded)
            {
                _relayUiLoaded = true;
                var settings = AppServices.Current.Settings.Current;
                RelayEnabledBox.IsChecked = settings.RemoteRelayEnabled;
                RelayUrlBox.Text = settings.RemoteRelayUrl;
                RelayTokenBox.Text = settings.RemoteRelayToken;
            }
            RelayStatusText.Text = running
                ? $"本地服务：{(service.IsRunning ? "运行中" : "未启动")}；远程中转：{service.RelayStatus}"
                : "本地服务未启动，远程中转依赖本地服务。";
        }
        catch (Exception ex)
        {
            Log.Warn($"刷新手机遥控状态失败：{ex.Message}");
        }
    }

    private void OnGenerateRelayToken(object sender, RoutedEventArgs e)
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        RelayTokenBox.Text = Convert.ToHexString(bytes).ToLowerInvariant();
        MessageBox.Show("已生成中转密钥。请把它填到 gy7 的 relay/server.js 启动参数 --token= 里（两边必须一致），再点「保存并连接」。",
            "中转密钥", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnSaveRelay(object sender, RoutedEventArgs e)
    {
        try
        {
            var service = Service;
            if (service is null) return;
            var url = RelayUrlBox.Text.Trim();
            var token = RelayTokenBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(token))
            {
                MessageBox.Show("请填写中转地址和密钥。", "远程中转", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var settings = AppServices.Current.Settings;
            if (!service.IsRunning)
            {
                settings.Update(s => s.RemoteControlEnabled = true);
                if (!service.Start(settings.Current.RemoteControlPort))
                {
                    MessageBox.Show("本地手机遥控服务启动失败，无法连接中继。", "远程中转", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                settings.Update(s => s.RemoteControlPort = service.Port);
            }
            var enabled = RelayEnabledBox.IsChecked == true;
            settings.Update(s =>
            {
                s.RemoteRelayEnabled = enabled;
                s.RemoteRelayUrl = url;
                s.RemoteRelayToken = token;
            });
            if (enabled)
            {
                if (service.StartRelay(url, token)) MessageBox.Show("已开始连接远程中转。", "远程中转");
                else MessageBox.Show("启动中转失败。", "远程中转", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                service.StopRelay();
            }
            RefreshStatus();
        }
        catch (Exception ex)
        {
            Log.Warn($"保存远程中转配置失败：{ex.Message}");
            MessageBox.Show($"保存失败：{ex.Message}", "远程中转", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnStopRelay(object sender, RoutedEventArgs e)
    {
        try
        {
            Service?.StopRelay();
            RelayEnabledBox.IsChecked = false;
            AppServices.Current.Settings.Update(s => s.RemoteRelayEnabled = false);
            RefreshStatus();
        }
        catch (Exception ex)
        {
            Log.Warn($"断开远程中转失败：{ex.Message}");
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
