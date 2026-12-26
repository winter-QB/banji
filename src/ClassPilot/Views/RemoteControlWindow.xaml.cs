using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Remote;
using QRCoder;

namespace ClassPilot.Views;

/// <summary>v1.8.0：手机遥控管理窗口（启动/停止服务、二维码、配对码、已连接设备）。</summary>
public partial class RemoteControlWindow : Window
{
    private readonly DispatcherTimer _refreshTimer;
    private readonly List<PermanentAccessKey> _permanentKeys = new();
    private string _permanentListSignature = "";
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
            // 本地删除永久密钥后，同时吊销用它登录的现有会话；否则远端最多还能继续使用 12 小时。
            Service?.RevokeSessionsForKey(key.Id);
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
            var keys = new List<PermanentAccessKey>();
            if (Service is not null) keys.AddRange(Service.PermanentKeys.Snapshot());
            keys.Add(Service?.PermanentKeys.DeveloperKey ?? new PermanentAccessKey
            {
                Id = PermanentAccessStore.DeveloperId,
                Code = PermanentAccessStore.DeveloperCode,
                OwnerName = PermanentAccessStore.DeveloperName,
                IsClassTeacher = true
            });
            var display = keys.Select(k =>
                k.Id == PermanentAccessStore.DeveloperId
                    ? $"{k.OwnerName} · 班主任 · 固定密码（不可删除）"
                    : $"{k.OwnerName}{(string.IsNullOrWhiteSpace(k.Subject) ? "" : " · " + k.Subject)}{(k.IsClassTeacher ? " · 班主任" : "")} · 创建 {k.CreatedAt:MM-dd HH:mm}")
                .ToList();
            // v1.15（R11）：每 2 秒刷新一次状态，但只在列表内容签名变化时才重建 ItemsSource，
            // 并按之前选中的永久密钥 Id 恢复选中，避免打断用户点击/选中。
            var previousSelectedId = PermanentKeysList.SelectedIndex >= 0 && PermanentKeysList.SelectedIndex < _permanentKeys.Count
                ? _permanentKeys[PermanentKeysList.SelectedIndex].Id
                : null;
            _permanentKeys.Clear();
            _permanentKeys.AddRange(keys);
            var signature = string.Join("\u001f", display);
            if (signature == _permanentListSignature) return;
            _permanentListSignature = signature;
            PermanentKeysList.ItemsSource = display;
            if (previousSelectedId is not null)
            {
                var index = keys.FindIndex(k => k.Id == previousSelectedId);
                if (index >= 0) PermanentKeysList.SelectedIndex = index;
            }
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
                QrHint.Text = "请重启ClassPilot后重试。";
                return;
            }
            var running = service.IsRunning;
            StartButton.IsEnabled = !running;
            StopButton.IsEnabled = running;
            StatusText.Text = running
                ? "服务运行中：手机连接同一 Wi-Fi，扫码或输入配对码即可控制ClassPilot。"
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
                RelayRoomBox.Text = settings.RemoteRelayRoom;
                RelayTokenBox.Text = settings.RemoteRelayToken;
                RelayAgentKeyBox.Password = settings.RemoteRelayAgentKey; // v1.15.0：中继接入密钥（agent-key，可为空）
                UpdateRelayPhoneUrl();
            }
            RelayStatusText.Text = running
                ? $"本地服务：{(service.IsRunning ? "运行中" : "未启动")}；远程中转：{service.RelayStatus}"
                : "本地服务未启动，远程中转依赖本地服务。";
            RelayStatusText.Text += string.IsNullOrWhiteSpace(RelayRoomBox.Text)
                ? "（旧版单教室模式）"
                : $"（房间 {RelayRoomBox.Text}）";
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
            var urlInput = RelayUrlBox.Text.Trim();
            var room = RelayRoomBox.Text.Trim();
            var token = RelayTokenBox.Text.Trim();
            // v1.15.0：接入密钥（agent-key，可选，防抢注）。房间模式与旧版单教室模式都随 WebSocket 地址以 &agent= 发送。
            var agentKey = (RelayAgentKeyBox.Password ?? "").Trim();
            if (string.IsNullOrWhiteSpace(urlInput))
            {
                MessageBox.Show("请填写中转地址。", "远程中转", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var baseUrl = RelayUrls.NormalizeBase(urlInput);
            var settings = AppServices.Current.Settings;
            string agentUrl;
            string credential;
            string credentialParam;
            string? newSecretForRoom = null;
            if (!string.IsNullOrWhiteSpace(room))
            {
                if (!RelayUrls.IsValidRoom(room))
                {
                    MessageBox.Show("房间码格式不对，请重新点「生成房间」。", "远程中转");
                    return;
                }
                // v1.15（R11）：只有点「保存并连接」时才写设置并切换连接（生成房间只填输入框）。
                // 同一房间重新保存时沿用已保存的 secret（中继按 secret 绑定房间，占位期内换 secret 会被 403）；
                // 换成新房间（或此前没有 secret）时生成新的 secret，与房间码一起保存。
                var secret = settings.Current.RemoteRelaySecret;
                if (!string.Equals(settings.Current.RemoteRelayRoom, room, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(secret))
                {
                    secret = RelayUrls.NewSecret();
                    newSecretForRoom = secret;
                }
                agentUrl = RelayUrls.RoomAgentUrl(baseUrl, room);
                credential = secret;
                credentialParam = "secret";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(token))
                {
                    MessageBox.Show("使用旧版单教室模式需要填写中转密钥；也可以点「生成房间」使用多人共享模式。", "远程中转");
                    return;
                }
                // v1.15（R11）：旧版单教室模式也统一规范化中转地址（去掉末尾 / 或 /agent 后再拼 /agent）。
                agentUrl = baseUrl + "/agent";
                credential = token;
                credentialParam = "token";
            }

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
                s.RemoteRelayUrl = baseUrl;
                s.RemoteRelayToken = token;
                s.RemoteRelayRoom = room;
                s.RemoteRelayAgentKey = agentKey;
                if (newSecretForRoom is not null) s.RemoteRelaySecret = newSecretForRoom;
            });
            if (enabled)
            {
                if (service.StartRelay(agentUrl, credential, credentialParam, agentKey))
                {
                    MessageBox.Show(string.IsNullOrWhiteSpace(room)
                        ? "已开始连接远程中转（旧版单教室模式）。"
                        : $"已开始连接房间 {room}。\n手机访问地址：{RelayUrls.RoomPhoneUrl(baseUrl, room)}",
                        "远程中转");
                }
                else
                {
                    MessageBox.Show("启动中转失败。", "远程中转", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            else
            {
                service.StopRelay();
            }
            UpdateRelayPhoneUrl();
            RefreshStatus();
        }
        catch (Exception ex)
        {
            Log.Warn($"保存远程中转配置失败：{ex.Message}");
            MessageBox.Show($"保存失败：{ex.Message}", "远程中转", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnGenerateRelayRoom(object sender, RoutedEventArgs e)
    {
        try
        {
            var room = RelayUrls.NewRoomId();
            // v1.15（R11）：生成房间只填输入框并更新手机地址预览，不写设置、不切换当前连接；
            // 点「保存并连接」时才生成/保存房间密钥并按新房间重连。
            RelayRoomBox.Text = room;
            UpdateRelayPhoneUrl();
            MessageBox.Show(
                $"已生成独立房间码：{room}\n\n手机访问地址已显示在下方，点「复制」发给同学/老师即可。\n房间密钥只保存在ClassPilot本地，不会显示，也不需要发给手机。\n\n点击「保存并连接」后才会写入设置并切换到新房间；在此之前当前连接保持不变。",
                "多教室房间", MessageBoxButton.OK, MessageBoxImage.Information);
            Log.Info($"已生成中转房间（待保存）：{room}");
        }
        catch (Exception ex)
        {
            Log.Warn($"生成房间失败：{ex.Message}");
        }
    }

    private void UpdateRelayPhoneUrl()
    {
        var room = RelayRoomBox.Text.Trim();
        var baseUrl = RelayUrls.NormalizeBase(RelayUrlBox.Text);
        RelayPhoneUrlBox.Text = string.IsNullOrEmpty(room) ? "" : RelayUrls.RoomPhoneUrl(baseUrl, room);
    }

    private void OnCopyRelayPhone(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(RelayPhoneUrlBox.Text))
        {
            MessageBox.Show("请先点「生成房间」。", "手机访问地址");
            return;
        }
        try { Clipboard.SetText(RelayPhoneUrlBox.Text); MessageBox.Show("手机访问地址已复制。", "已复制"); }
        catch (Exception ex) { MessageBox.Show($"复制失败：{ex.Message}", "已复制"); }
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
