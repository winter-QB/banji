using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ClassPilot.Core.Remote; // v1.15：RemotePairReply（链接编译的共享源码，见 ClassPilot.Remote.csproj）
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace ClassPilot.Remote;

public partial class MainWindow : Window
{
    private sealed class Msg
    {
        public long Id { get; set; }
        public string Direction { get; set; } = "";
        public string Sender { get; set; } = "";
        public string SenderId { get; set; } = "";
        public string Text { get; set; } = "";
        public string Time { get; set; } = "";
        public string AttachmentId { get; set; } = "";
        public string AttachmentName { get; set; } = "";
        public long AttachmentSize { get; set; }
        public bool ToAll { get; set; }
        public override string ToString()
        {
            var arrow = Direction == "out"
                ? (ToAll ? "主端 → 所有人" : "主端 → 我")
                : "来自 " + (string.IsNullOrWhiteSpace(Sender) ? "学生" : Sender);
            var attachment = string.IsNullOrEmpty(AttachmentId)
                ? ""
                : $"\n📎 {AttachmentName} ({FormatSize(AttachmentSize)})（选中后点「确认接收附件…」）";
            return $"[{Time}] {arrow}\n{Text}{attachment}";
        }
    }

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(180) };
    private readonly List<Msg> _messages = new();
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(1.0) };
    private readonly Queue<Msg> _alertQueue = new();
    private readonly string _configPath;
    private string _token = "";
    private string _baseUrl = "";
    private string _permanentKey = "";
    private string _clientId = "";
    private string _clientName = "";
    private long _lastId;
    private int _historyLimit = 500;
    private bool _polling;
    private bool _voiceAlert = true;
    private bool _autoStart = true;
    private bool _initialPollDone;
    private bool _alertShowing;
    private bool _downloadBusy;
    private bool _reallyExit;
    private bool _trayHintShown;
    private WinForms.NotifyIcon? _notifyIcon;

    private static string ConfigDirectory
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("CLASSPILOT_REMOTE_CONFIG_DIR");
            return !string.IsNullOrWhiteSpace(custom)
                ? custom!
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClassPilotRemote");
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        MigrateLegacyConfigIfNeeded();
        _configPath = Path.Combine(ConfigDirectory, "config.json");
        LoadConfig();
        VoiceAlertCheck.IsChecked = _voiceAlert;
        AutoStartCheck.IsChecked = _autoStart;
        InitializeTray();
        _pollTimer.Tick += async (_, _) => await PollAsync();
        Closing += OnWindowClosing;
    }

    private static void MigrateLegacyConfigIfNeeded()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLASSPILOT_REMOTE_CONFIG_DIR"))) return;
            var newDir = ConfigDirectory;
            var newPath = Path.Combine(newDir, "config.json");
            if (File.Exists(newPath)) return;
            var legacyPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BanjiRemote", "config.json");
            if (!File.Exists(legacyPath)) return;
            Directory.CreateDirectory(newDir);
            File.Copy(legacyPath, newPath);
        }
        catch { /* 迁移失败不阻塞启动 */ }
    }

    /// <summary>初始化完成后再显示/隐藏，配合 --minimized 实现开机静默启动到托盘。</summary>
    public void Begin(bool startMinimized)
    {
        _pollTimer.Start();
        var configured = !string.IsNullOrWhiteSpace(_baseUrl) &&
                         (!string.IsNullOrWhiteSpace(_permanentKey) || !string.IsNullOrWhiteSpace(_token));
        if (configured) _ = PollAsync();
        // v1.15（R9）：只要已有地址且保存了永久密钥**或**一次性令牌，就允许 --minimized 静默到托盘；
        // 仅有 token 时仍轮询，遇到 401 无法自动重配，会在 PollAsync 里回退到主窗口提示重新输入密钥。
        var hide = startMinimized && !string.IsNullOrWhiteSpace(_baseUrl) &&
                   (!string.IsNullOrWhiteSpace(_permanentKey) || !string.IsNullOrWhiteSpace(_token));
        if (hide)
        {
            SetTrayState("托盘待命");
        }
        else
        {
            ShowMainWindow();
        }
    }

    public void PrepareForSessionEnd()
    {
        _reallyExit = true;
        DisposeTray();
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB"
        : bytes >= 1024 ? $"{bytes / 1024.0:0.0} KB" : $"{bytes} B";

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_configPath));
                var r = doc.RootElement;
                if (r.TryGetProperty("url", out var u)) { _baseUrl = u.GetString() ?? ""; UrlBox.Text = _baseUrl; }
                if (r.TryGetProperty("token", out var t)) _token = t.GetString() ?? "";
                if (r.TryGetProperty("permanentKey", out var pk)) _permanentKey = pk.GetString() ?? "";
                if (r.TryGetProperty("voiceAlert", out var va) && (va.ValueKind == JsonValueKind.True || va.ValueKind == JsonValueKind.False)) _voiceAlert = va.GetBoolean();
                if (r.TryGetProperty("autoStart", out var au) && (au.ValueKind == JsonValueKind.True || au.ValueKind == JsonValueKind.False)) _autoStart = au.GetBoolean();
                if (r.TryGetProperty("clientId", out var cid)) _clientId = cid.GetString() ?? "";
                if (r.TryGetProperty("clientName", out var cn)) _clientName = cn.GetString() ?? "";
                if (r.TryGetProperty("lastId", out var li) && li.TryGetInt64(out var lastId)) _lastId = Math.Max(0, lastId);
            }
        }
        catch { }
        // 已有历史游标时，重启/开机自启后补收到的新传旨也应触发提醒；首次连接才把历史视为静默。
        if (_lastId > 0) _initialPollDone = true;
        EnsureClientIdentity();
        ApplyAutoStart(_autoStart);
    }

    private void EnsureClientIdentity()
    {
        if (string.IsNullOrWhiteSpace(_clientId))
            _clientId = "win-" + Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(_clientName))
            _clientName = "Windows 远端（" + (Environment.MachineName.Length > 24 ? Environment.MachineName[..24] : Environment.MachineName) + "）";
        SaveConfig();
    }

    private void SaveConfig()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
            File.WriteAllText(_configPath, JsonSerializer.Serialize(new
            {
                url = _baseUrl, token = _token, permanentKey = _permanentKey,
                voiceAlert = _voiceAlert, autoStart = _autoStart,
                clientId = _clientId, clientName = _clientName, lastId = _lastId
            }));
        }
        catch { /* ignore */ }
    }

    private static void ApplyAutoStart(bool enabled)
    {
        try
        {
            if (Environment.GetEnvironmentVariable("CLASSPILOT_REMOTE_NO_AUTOSTART") == "1") return;
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return;
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (key is null) return;
            if (enabled) key.SetValue("ClassPilotRemote", $"\"{exe}\" --minimized");
            else key.DeleteValue("ClassPilotRemote", false);
        }
        catch { /* 开机自启写入失败不影响运行 */ }
    }

    private void InitializeTray()
    {
        try
        {
            System.Drawing.Icon? icon = null;
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe)) icon = System.Drawing.Icon.ExtractAssociatedIcon(exe!);
            if (icon is null) icon = System.Drawing.SystemIcons.Application;
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("打开主窗口", null, (_, _) => Dispatcher.BeginInvoke(new Action(ShowMainWindow)));
            menu.Items.Add("立即重连", null, (_, _) => Dispatcher.BeginInvoke(new Action(async () => await ForceReconnectAsync())));
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("退出 ClassPilot 远端（停止接收）", null, (_, _) => Dispatcher.BeginInvoke(new Action(ExitApplication)));
            _notifyIcon = new WinForms.NotifyIcon
            {
                Icon = icon,
                Text = "ClassPilot 远端 · 传旨待命",
                ContextMenuStrip = menu,
                Visible = true
            };
            _notifyIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(ShowMainWindow));
        }
        catch { _notifyIcon = null; }
    }

    private void DisposeTray()
    {
        try { if (_notifyIcon is not null) { _notifyIcon.Visible = false; _notifyIcon.Dispose(); } } catch { }
        _notifyIcon = null;
    }

    private void SetTrayState(string state)
    {
        if (_notifyIcon is null) return;
        var text = "ClassPilot 远端 · " + state;
        if (text.Length > 63) text = text[..63];
        try { _notifyIcon.Text = text; } catch { }
    }

    private void ShowBalloon(string title, string text)
    {
        try
        {
            if (_notifyIcon is null) return;
            _notifyIcon.ShowBalloonTip(4000, title, text, WinForms.ToolTipIcon.Info);
        }
        catch { /* ignore */ }
    }

    private void ShowMainWindow()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_reallyExit)
        {
            DisposeTray();
            return;
        }
        e.Cancel = true;
        Hide();
        SetTrayState("托盘待命");
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            ShowBalloon("ClassPilot 远端仍在运行", "已最小化到系统托盘，随时接收学生传旨。双击托盘图标可重新打开，右键可退出。");
        }
    }

    private void ExitApplication()
    {
        _reallyExit = true;
        _pollTimer.Stop();
        SaveConfig();
        DisposeTray();
        System.Windows.Application.Current.Shutdown();
    }

    private static string NormalizeUrl(string raw)
    {
        var s = (raw ?? "").Trim().TrimEnd('/');
        if (s.Length == 0) return "";
        if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = "http://" + s;
        return s;
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private async void OnConnectClick(object sender, RoutedEventArgs e)
    {
        var url = NormalizeUrl(UrlBox.Text);
        var typed = CodeBox.Text.Trim();
        var code = typed.Length > 0 ? typed : _permanentKey;
        if (url.Length == 0) { SetStatus("请输入主端地址"); return; }
        if (code.Length == 0) { SetStatus("请输入永久密钥（6 位数字）"); return; }
        try
        {
            SetStatus("正在连接…");
            _baseUrl = url;
            UrlBox.Text = url;
            var ok = await PairWithKeyAsync(code, isAuto: false);
            if (!ok) return;
            _lastId = 0;
            _messages.Clear();
            MessagesList.Items.Clear();
            _initialPollDone = false;
            CodeBox.Text = "";
            SaveConfig();
            SetTrayState("已连接待命");
            await PollAsync();
        }
        catch (Exception ex) { SetStatus("连接失败：" + ex.Message); }
    }

    private async Task<bool> PairWithKeyAsync(string code, bool isAuto)
    {
        if (string.IsNullOrWhiteSpace(_baseUrl) || string.IsNullOrWhiteSpace(code)) return false;
        EnsureClientIdentity();
        using var resp = await _http.PostAsync(_baseUrl + "/api/pair", new StringContent(JsonSerializer.Serialize(new
        {
            code,
            clientId = _clientId,
            clientName = _clientName,
            clientType = "windows-remote"
        }), Encoding.UTF8, "application/json"));
        var body = await resp.Content.ReadAsStringAsync();
        // v1.15（R9/R5）：容忍非 JSON 响应（中继 503/504 的旧版纯文本、代理错误页、网关错误等），
        // 只有主端明确拒绝该码（401 + ok=false + pair_invalid/旧版固定文案）时才清空保存的永久密钥。
        JsonDocument? parsed = null;
        try { parsed = JsonDocument.Parse(body); } catch (JsonException) { parsed = null; }
        using var doc = parsed;
        var status = (int)resp.StatusCode;
        var isJsonObject = doc is not null && doc.RootElement.ValueKind == JsonValueKind.Object;
        var root = isJsonObject ? doc!.RootElement : default;
        var okFalse = isJsonObject && root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.False;
        var okTrue = isJsonObject && root.TryGetProperty("ok", out var okEl2) && okEl2.ValueKind == JsonValueKind.True;
        var error = isJsonObject && root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String
            ? errEl.GetString() ?? ""
            : "";
        var reason = isJsonObject && root.TryGetProperty("reason", out var rsEl) && rsEl.ValueKind == JsonValueKind.String
            ? rsEl.GetString()
            : null;
        if (!resp.IsSuccessStatusCode || !okTrue)
        {
            if (string.IsNullOrEmpty(error))
                error = $"HTTP {status}：{RemotePairReply.SummarizeBody(body)}";
            var kind = RemotePairReply.ClassifyFailure(status, isJsonObject, okFalse, reason, error);
            if (isAuto && kind == RemotePairFailureKind.ExplicitRejection)
            {
                // 主端明确拒绝：这才是“永久密钥已失效”，清空保存的密钥并回到主窗口让用户重新输入。
                _permanentKey = "";
                _token = "";
                SaveConfig();
                SetStatus("永久密钥已失效，请重新输入密钥");
                SetTrayState("密钥已失效");
                ShowBalloon("永久密钥已失效", "自动重连被拒绝，请在主窗口重新输入永久密钥。");
                ShowMainWindow();
            }
            else
            {
                // 主端暂时不可用（中继 503/504、主端重启/令牌切换、网络抖动）：保留永久密钥，等下一轮重试。
                SetStatus((isAuto ? "自动重连失败（主端可能暂时不可用，稍后重试）：" : "连接失败：") + error);
                if (isAuto) SetTrayState("等待主端恢复");
            }
            return false;
        }
        _token = root.TryGetProperty("token", out var tok) ? tok.GetString() ?? "" : "";
        var permanent = root.TryGetProperty("permanent", out var perm) && perm.ValueKind == JsonValueKind.True;
        var teacherRelay = root.TryGetProperty("teacherRelay", out var tr) && tr.ValueKind == JsonValueKind.True;
        if (permanent) _permanentKey = code.Trim();
        else if (!isAuto) _permanentKey = "";
        SaveConfig();
        if (isAuto)
        {
            SetStatus("已用永久密钥自动重连 · 正在接收传旨");
            SetTrayState("已重连待命");
        }
        else
        {
            SetStatus(teacherRelay
                ? "已连接 · 永久密钥 · 正在接收学生传旨与文件"
                : permanent
                    ? "已连接 · 永久密钥（学生来信需在主端「远端消息」或班级主端查看）"
                    : "已连接 · 一次性配对码（令牌会过期，建议改用永久密钥）");
        }
        return true;
    }

    /// <summary>v1.15（R9）：自动重配时对暂时性失败短重试几次；被主端明确拒绝（已清空密钥）则立即停止。</summary>
    private async Task<bool> PairWithRetryAsync(string code, int attempts = 3)
    {
        for (var i = 0; i < attempts; i++)
        {
            if (string.IsNullOrWhiteSpace(_permanentKey)) return false;
            try
            {
                if (await PairWithKeyAsync(_permanentKey, isAuto: true)) return true;
            }
            catch (Exception ex)
            {
                // 超时/网络异常：主端只是暂时不可用，保留永久密钥，交给下一轮轮询继续重试。
                SetStatus("自动重连失败（主端暂时不可用，稍后重试）：" + ex.Message);
                SetTrayState("等待主端恢复");
            }
            if (string.IsNullOrWhiteSpace(_permanentKey)) return false; // 已被明确拒绝并清除
            if (i < attempts - 1)
            {
                try { await Task.Delay(400 * (i + 1)); } catch { return false; }
            }
        }
        return false;
    }

    /// <summary>v1.15（R5）：把错误响应压成一行可读文案：优先 JSON 的 error 字段，否则显示 HTTP 状态 + 正文摘要。</summary>
    private static string JsonErrorSummary(int status, string? text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text ?? "");
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(er.GetString()))
                return er.GetString()!;
        }
        catch (JsonException) { /* 非 JSON：走摘要 */ }
        return $"HTTP {status}：{RemotePairReply.SummarizeBody(text)}";
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage resp)
    {
        var text = "";
        try { text = await resp.Content.ReadAsStringAsync(); } catch { /* 连接中断：仍给出状态码 */ }
        return JsonErrorSummary((int)resp.StatusCode, text);
    }

    private async Task<HttpResponseMessage> ApiAsync(HttpMethod method, string path, object? payload = null, int timeoutSeconds = 0)
    {
        using var req = new HttpRequestMessage(method, _baseUrl + path);
        req.Headers.TryAddWithoutValidation("X-ClassPilot-Token", _token);
        if (payload is not null) req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        if (timeoutSeconds > 0)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            return await _http.SendAsync(req, cts.Token);
        }
        return await _http.SendAsync(req);
    }

    private async Task ForceReconnectAsync()
    {
        if (string.IsNullOrWhiteSpace(_baseUrl) || (string.IsNullOrWhiteSpace(_permanentKey) && string.IsNullOrWhiteSpace(_token)))
        {
            ShowMainWindow();
            SetStatus("请先在主窗口输入主端地址和永久密钥");
            return;
        }
        try
        {
            if (!string.IsNullOrWhiteSpace(_permanentKey))
            {
                if (await PairWithRetryAsync(_permanentKey)) await PollAsync();
            }
            else
            {
                // 仅有一次性令牌时无法主动重配：交给 PollAsync，401 时回退主窗口提示。
                await PollAsync();
            }
        }
        catch (Exception ex) { SetStatus("重连失败：" + ex.Message); }
    }

    private async Task PollAsync()
    {
        if (_polling || string.IsNullOrWhiteSpace(_baseUrl)) return;
        if (string.IsNullOrWhiteSpace(_token) && string.IsNullOrWhiteSpace(_permanentKey)) return;
        _polling = true;
        try
        {
            if (string.IsNullOrWhiteSpace(_token))
            {
                if (!await PairWithRetryAsync(_permanentKey)) return;
            }
            using var resp = await ApiAsync(HttpMethod.Get, "/api/messages?after=" + _lastId, timeoutSeconds: 8);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                if (string.IsNullOrWhiteSpace(_permanentKey))
                {
                    // v1.15（R9）：仅有一次性令牌（主端重启/令牌过期）→ 无法自动重配，清 token 并回退主窗口提示。
                    _token = "";
                    SaveConfig();
                    SetStatus("登录已过期，请重新输入密钥");
                    SetTrayState("登录已过期");
                    ShowBalloon("登录已过期", "一次性令牌已失效，请在主窗口重新输入密钥。");
                    ShowMainWindow();
                    return;
                }
                // 有永久密钥：先短重试重新配对（暂时性失败保留密钥），被明确拒绝时 PairWithRetryAsync 内部已提示并清密钥。
                if (!await PairWithRetryAsync(_permanentKey)) return;
                using var retry = await ApiAsync(HttpMethod.Get, "/api/messages?after=" + _lastId, timeoutSeconds: 8);
                if (retry.StatusCode == HttpStatusCode.Unauthorized)
                {
                    // 刚配对成功但接口仍 401：主端可能正处于重启/令牌切换中，保留密钥，下一轮轮询再试。
                    _token = "";
                    return;
                }
                if (retry.IsSuccessStatusCode) await ConsumeMessagesAsync(retry);
                return;
            }
            if (!resp.IsSuccessStatusCode)
            {
                // v1.15（R5）：中继 503/504 等返回 JSON 错误；非 JSON 也给摘要，不再静默忽略。
                if (resp.StatusCode != HttpStatusCode.ServiceUnavailable && resp.StatusCode != HttpStatusCode.GatewayTimeout)
                    SetStatus("拉取消息失败：" + await ReadErrorAsync(resp));
                return;
            }
            await ConsumeMessagesAsync(resp);
            if (!StatusText.Text.StartsWith("已连接", StringComparison.Ordinal) && !StatusText.Text.StartsWith("已用永久密钥", StringComparison.Ordinal))
            {
                SetStatus("已连接 · 传旨待命中");
                SetTrayState("已连接待命");
            }
        }
        catch { /* 网络暂不可用：下一轮自动重试 */ }
        finally { _polling = false; }
    }

    private async Task ConsumeMessagesAsync(HttpResponseMessage resp)
    {
        var bodyText = await resp.Content.ReadAsStringAsync();
        JsonDocument? parsed = null;
        try { parsed = JsonDocument.Parse(bodyText); } catch (JsonException) { parsed = null; }
        using var doc = parsed;
        // v1.15（R5）：200 但正文不是 JSON（代理错误页/截断响应）时显示 HTTP 状态与文本摘要，不抛未处理异常。
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            SetStatus($"主端响应异常：HTTP {(int)resp.StatusCode}：{RemotePairReply.SummarizeBody(bodyText)}");
            return;
        }
        var root = doc.RootElement;
        // v1.15（R16）：historyLimit 变化时立即按新上限裁剪本地列表（原来只在追加消息后裁剪）。
        if (root.TryGetProperty("historyLimit", out var hl) && hl.TryGetInt32(out var limit) && limit >= 20)
        {
            if (limit != _historyLimit)
            {
                _historyLimit = limit;
                TrimLocalHistory();
            }
        }
        if (!root.TryGetProperty("messages", out var arr)) return;
        var changed = false;
        foreach (var m in arr.EnumerateArray())
        {
            var msg = new Msg
            {
                Id = m.GetProperty("id").GetInt64(),
                Direction = m.GetProperty("direction").GetString() ?? "",
                Sender = m.GetProperty("sender").GetString() ?? "",
                SenderId = m.TryGetProperty("senderId", out var sid) ? sid.GetString() ?? "" : "",
                Text = m.GetProperty("text").GetString() ?? "",
                Time = m.GetProperty("time").GetString() ?? "",
                AttachmentId = m.GetProperty("attachmentId").GetString() ?? "",
                AttachmentName = m.GetProperty("attachmentName").GetString() ?? "",
                AttachmentSize = m.GetProperty("attachmentSize").GetInt64(),
                ToAll = m.TryGetProperty("toAll", out var ta) && ta.ValueKind == JsonValueKind.True
            };
            _messages.Add(msg);
            _lastId = Math.Max(_lastId, msg.Id);
            MessagesList.Items.Add(msg);
            changed = true;
            var fromTeacherSide = msg.Direction == "out";
            var fromStudent = msg.Direction == "in" && !string.IsNullOrWhiteSpace(msg.SenderId) && !string.Equals(msg.SenderId, _clientId, StringComparison.Ordinal);
            if (_initialPollDone && _voiceAlert && (fromTeacherSide || fromStudent))
                EnqueueAlert(msg);
        }
        TrimLocalHistory();
        _initialPollDone = true;
        if (changed) SaveConfig();
        if (changed) MessagesList.ScrollIntoView(MessagesList.Items[^1]);
    }

    private void TrimLocalHistory()
    {
        while (_messages.Count > _historyLimit)
        {
            _messages.RemoveAt(0);
            if (MessagesList.Items.Count > 0) MessagesList.Items.RemoveAt(0);
        }
        while (MessagesList.Items.Count > _historyLimit) MessagesList.Items.RemoveAt(0);
    }

    private void EnqueueAlert(Msg msg)
    {
        _alertQueue.Enqueue(msg);
        ShowNextAlert();
    }

    private void ShowNextAlert()
    {
        if (_alertShowing || _alertQueue.Count == 0) return;
        _alertShowing = true;
        var msg = _alertQueue.Dequeue();
        var window = new AlertWindow(msg.Sender, msg.Text, _voiceAlert, msg.AttachmentId, msg.AttachmentName, msg.AttachmentSize,
            string.IsNullOrEmpty(msg.AttachmentId) ? null : () => SaveAttachmentAsync(msg));
        window.Closed += (_, _) =>
        {
            _alertShowing = false;
            ShowNextAlert();
        };
        window.Show();
    }

    private void OnInputKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            SendCurrentText();
        }
    }

    private void OnSendClick(object sender, RoutedEventArgs e) => SendCurrentText();

    private void OnVoiceAlertClick(object sender, RoutedEventArgs e)
    {
        _voiceAlert = VoiceAlertCheck.IsChecked == true;
        SaveConfig();
    }

    private void OnAutoStartClick(object sender, RoutedEventArgs e)
    {
        _autoStart = AutoStartCheck.IsChecked == true;
        SaveConfig();
        ApplyAutoStart(_autoStart);
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_token) || string.IsNullOrWhiteSpace(_baseUrl)) { SetStatus("请先连接主端"); return; }
        new ControlPanel(_baseUrl, _token).Show();
    }

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_token) || sender is not System.Windows.Controls.Button btn) return;
        var action = btn.Tag as string ?? "";
        try
        {
            object payload;
            if (action == "togglePet" || action == "toggleTable")
            {
                using var stateResp = await ApiAsync(HttpMethod.Get, "/api/state");
                var stateText = await stateResp.Content.ReadAsStringAsync();
                JsonDocument? parsedState = null;
                try { parsedState = JsonDocument.Parse(stateText); } catch (JsonException) { parsedState = null; }
                using var sdoc = parsedState;
                if (!stateResp.IsSuccessStatusCode || sdoc is null || sdoc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    SetStatus("操作失败：" + JsonErrorSummary((int)stateResp.StatusCode, stateText));
                    return;
                }
                var root = sdoc.RootElement;
                var hidePet = root.TryGetProperty("hidePet", out var hp) && hp.GetBoolean();
                var showTable = root.TryGetProperty("showTable", out var st) && st.GetBoolean();
                action = action == "togglePet" ? (hidePet ? "pet.show" : "pet.hide") : (showTable ? "table.hide" : "table.show");
                payload = new { action };
            }
            else if (action == "timer.start") payload = new { action, minutes = 5 };
            else payload = new { action };
            using var resp = await ApiAsync(HttpMethod.Post, "/api/action", payload);
            SetStatus(resp.IsSuccessStatusCode ? "操作已发送：" + action : "操作失败：" + await ReadErrorAsync(resp));
        }
        catch (Exception ex) { SetStatus("操作失败：" + ex.Message); }
    }

    private async void SendCurrentText()
    {
        var text = InputBox.Text.Trim();
        if (text.Length == 0 || string.IsNullOrWhiteSpace(_token)) return;
        try
        {
            SendButton.IsEnabled = false;
            using var resp = await ApiAsync(HttpMethod.Post, "/api/messages", new { text });
            if (resp.IsSuccessStatusCode) { InputBox.Text = ""; await PollAsync(); }
            else SetStatus("发送失败：" + await ReadErrorAsync(resp));
        }
        catch (Exception ex) { SetStatus("发送失败：" + ex.Message); }
        finally { SendButton.IsEnabled = true; }
    }

    private async void OnAttachClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_token)) { SetStatus("请先连接主端"); return; }
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "选择要发送的文件（文件夹可先压缩成 zip）", Filter = "所有文件|*.*" };
        if (dlg.ShowDialog() != true) return;
        await UploadFileAsync(dlg.FileName);
    }

    private async void OnFolderClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_token)) { SetStatus("请先连接主端"); return; }
        using var dlg = new WinForms.FolderBrowserDialog { Description = "选择要发送的文件夹（会自动压缩成 zip）" };
        if (dlg.ShowDialog() != WinForms.DialogResult.OK) return;
        string? zip = null;
        try
        {
            zip = Path.Combine(Path.GetTempPath(), "ClassPilot-folder-" + Guid.NewGuid().ToString("N") + ".zip");
            ZipFile.CreateFromDirectory(dlg.SelectedPath, zip);
            await UploadFileAsync(zip, Path.GetFileName(dlg.SelectedPath.TrimEnd('\\', '/')) + ".zip");
        }
        catch (Exception ex) { TransferText.Text = "文件夹打包失败：" + ex.Message; }
        finally { try { if (zip is not null && File.Exists(zip)) File.Delete(zip); } catch { } }
    }

    private async Task UploadFileAsync(string file, string? uploadName = null)
    {
        try
        {
            AttachButton.IsEnabled = false; FolderButton.IsEnabled = false;
            uploadName ??= Path.GetFileName(file);
            var bytes = await File.ReadAllBytesAsync(file);
            TransferText.Text = $"正在上传 {uploadName}…";
            using (var begin = await ApiAsync(HttpMethod.Post, "/api/files/begin", new { name = uploadName, size = bytes.Length }))
            {
                var beginText = await begin.Content.ReadAsStringAsync();
                JsonDocument? parsedBegin = null;
                try { parsedBegin = JsonDocument.Parse(beginText); } catch (JsonException) { parsedBegin = null; }
                using var bdoc = parsedBegin;
                if (!begin.IsSuccessStatusCode || bdoc is null || bdoc.RootElement.ValueKind != JsonValueKind.Object ||
                    !bdoc.RootElement.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
                {
                    TransferText.Text = "上传开始失败：" + JsonErrorSummary((int)begin.StatusCode, beginText);
                    return;
                }
                var uploadId = bdoc.RootElement.GetProperty("uploadId").GetString();
                const int chunk = 400 * 1024;
                var offset = 0;
                while (offset < bytes.Length)
                {
                    var len = Math.Min(chunk, bytes.Length - offset);
                    var b64 = Convert.ToBase64String(bytes, offset, len);
                    using var chunkResp = await ApiAsync(HttpMethod.Post, "/api/files/chunk", new { uploadId, data = b64 });
                    if (!chunkResp.IsSuccessStatusCode) { TransferText.Text = "分块上传失败：" + await ReadErrorAsync(chunkResp); return; }
                    offset += len;
                    TransferText.Text = $"正在上传 {uploadName}… {offset * 100 / Math.Max(1, bytes.Length)}%";
                }
                using var fin = await ApiAsync(HttpMethod.Post, "/api/files/finish", new { uploadId, text = InputBox.Text.Trim() });
                if (fin.IsSuccessStatusCode) { InputBox.Text = ""; TransferText.Text = "上传完成：" + uploadName; await PollAsync(); }
                else TransferText.Text = "上传完成但登记失败：" + await ReadErrorAsync(fin);
            }
        }
        catch (Exception ex) { TransferText.Text = "上传失败：" + ex.Message; }
        finally { AttachButton.IsEnabled = true; FolderButton.IsEnabled = true; }
    }

    private async void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        if (MessagesList.SelectedItem is not Msg msg || string.IsNullOrEmpty(msg.AttachmentId))
        {
            TransferText.Text = "请先选中一条带附件的消息";
            return;
        }
        if (msg.Direction == "in" && string.Equals(msg.SenderId, _clientId, StringComparison.Ordinal))
        {
            TransferText.Text = "这是你发给主端的附件，无需再接收";
            return;
        }
        try { await SaveAttachmentAsync(msg); }
        catch (Exception ex) { TransferText.Text = "接收失败：" + ex.Message; }
    }

    /// <summary>必须由接收端点击「确认接收」后调用：先弹出保存位置选择框，再分块下载并写入目标文件。</summary>
    private async Task<string?> SaveAttachmentAsync(Msg msg)
    {
        if (string.IsNullOrWhiteSpace(msg.AttachmentId)) return null;
        if (_downloadBusy) { TransferText.Text = "已有附件正在接收，请稍候"; return null; }
        var suggested = string.IsNullOrWhiteSpace(msg.AttachmentName) ? "attachment.bin" : Path.GetFileName(msg.AttachmentName);
        foreach (var c in Path.GetInvalidFileNameChars()) suggested = suggested.Replace(c, '_');
        if (suggested.Length == 0) suggested = "attachment.bin";
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "确认接收文件 - ClassPilot 远端",
            FileName = suggested,
            Filter = "所有文件|*.*",
            OverwritePrompt = true
        };
        var active = System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? (IsVisible ? this : null);
        var picked = active is not null ? dlg.ShowDialog(active) == true : dlg.ShowDialog() == true;
        if (!picked) return null;
        var targetPath = dlg.FileName;
        // 先下载到同目录临时文件，成功后再替换目标；失败/取消只删临时文件，绝不截断或删除用户原有的同名文件。
        var partPath = targetPath + ".classpilot-part";
        _downloadBusy = true;
        DownloadButton.IsEnabled = false;
        try
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
            await using var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            long offset = 0, total = 0;
            while (true)
            {
                using var resp = await ApiAsync(HttpMethod.Get, $"/api/files/get?id={Uri.EscapeDataString(msg.AttachmentId)}&offset={offset}&count=524288");
                if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new InvalidOperationException("登录已过期，请重新输入密钥");
                if (!resp.IsSuccessStatusCode) throw new InvalidOperationException("下载失败：" + await ReadErrorAsync(resp));
                var partText = await resp.Content.ReadAsStringAsync();
                JsonDocument? parsedPart = null;
                try { parsedPart = JsonDocument.Parse(partText); } catch (JsonException) { parsedPart = null; }
                using var doc = parsedPart;
                if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("下载失败：HTTP " + (int)resp.StatusCode + "：" + RemotePairReply.SummarizeBody(partText));
                var root = doc.RootElement;
                if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                    throw new InvalidOperationException(root.TryGetProperty("error", out var er) ? er.GetString() ?? "附件不可用" : "附件不可用");
                var data = Convert.FromBase64String(root.GetProperty("data").GetString() ?? "");
                total = root.GetProperty("total").GetInt64();
                await fs.WriteAsync(data);
                offset += data.Length;
                TransferText.Text = $"正在接收 {msg.AttachmentName}… {Math.Min(100, offset * 100 / Math.Max(1, total))}%";
                if (root.GetProperty("eof").GetBoolean() || data.Length == 0) break;
            }
            await fs.FlushAsync();
            await fs.DisposeAsync();
            File.Move(partPath, targetPath, overwrite: true);
            TransferText.Text = "已接收并保存：" + targetPath;
            return targetPath;
        }
        catch
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
            throw;
        }
        finally
        {
            _downloadBusy = false;
            DownloadButton.IsEnabled = true;
        }
    }
}
