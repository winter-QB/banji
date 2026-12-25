using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Banji.Remote;

public partial class MainWindow : Window
{
    private sealed class Msg
    {
        public long Id { get; set; }
        public string Direction { get; set; } = "";
        public string Sender { get; set; } = "";
        public string Text { get; set; } = "";
        public string Time { get; set; } = "";
        public string AttachmentId { get; set; } = "";
        public string AttachmentName { get; set; } = "";
        public long AttachmentSize { get; set; }
        public bool ToAll { get; set; }
        public override string ToString()
        {
            var arrow = Direction == "out" ? (ToAll ? "主端 → 所有人" : "主端 → 我") : "远端 → 主端";
            var attachment = string.IsNullOrEmpty(AttachmentId) ? "" : $"\n📎 {AttachmentName} ({FormatSize(AttachmentSize)})";
            return $"[{Time}] {Sender} · {arrow}\n{Text}{attachment}";
        }
    }

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(180) };
    private readonly List<Msg> _messages = new();
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly string _configPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BanjiRemote", "config.json");
    private string _token = "";
    private string _baseUrl = "";
    private string _clientId = "";
    private string _clientName = "";
    private long _lastId;
    private bool _polling;
    private bool _voiceAlert = true;
    private bool _initialPollDone;

    public MainWindow()
    {
        InitializeComponent();
        _pollTimer.Tick += async (_, _) => await PollAsync();
        Loaded += async (_, _) =>
        {
            LoadConfig();
            _pollTimer.Start();
            if (!string.IsNullOrWhiteSpace(_token) && !string.IsNullOrWhiteSpace(_baseUrl)) await PollAsync();
        };
    }

    private static string FormatSize(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{bytes / 1024.0:0.0} KB";

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_configPath));
                if (doc.RootElement.TryGetProperty("url", out var u)) { _baseUrl = u.GetString() ?? ""; UrlBox.Text = _baseUrl; }
                if (doc.RootElement.TryGetProperty("token", out var t)) _token = t.GetString() ?? "";
                if (doc.RootElement.TryGetProperty("voiceAlert", out var va) && (va.ValueKind == JsonValueKind.True || va.ValueKind == JsonValueKind.False)) _voiceAlert = va.GetBoolean();
                if (doc.RootElement.TryGetProperty("clientId", out var cid)) _clientId = cid.GetString() ?? "";
                if (doc.RootElement.TryGetProperty("clientName", out var cn)) _clientName = cn.GetString() ?? "";
            }
        }
        catch { }
        EnsureClientIdentity();
        VoiceAlertCheck.IsChecked = _voiceAlert;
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
                url = _baseUrl, token = _token, voiceAlert = _voiceAlert,
                clientId = _clientId, clientName = _clientName
            }));
        }
        catch { }
    }

    private static string NormalizeUrl(string raw)
    {
        var s = (raw ?? "").Trim().TrimEnd('/');
        if (s.Length == 0) return "";
        if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = "http://" + s;
        return s;
    }

    private async void OnConnectClick(object sender, RoutedEventArgs e)
    {
        var url = NormalizeUrl(UrlBox.Text);
        var code = CodeBox.Text.Trim();
        if (url.Length == 0 || code.Length == 0) { StatusText.Text = "请输入主端地址和 6 位配对码"; return; }
        try
        {
            StatusText.Text = "正在配对…";
            EnsureClientIdentity();
            using var resp = await _http.PostAsync(url + "/api/pair", new StringContent(JsonSerializer.Serialize(new
            {
                code, clientId = _clientId, clientName = _clientName
            }), Encoding.UTF8, "application/json"));
            var body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            if (!resp.IsSuccessStatusCode || doc.RootElement.TryGetProperty("ok", out var ok) && !ok.GetBoolean())
            {
                StatusText.Text = doc.RootElement.TryGetProperty("error", out var err) ? err.GetString() ?? "配对失败" : "配对失败";
                return;
            }
            _token = doc.RootElement.TryGetProperty("token", out var tok) ? tok.GetString() ?? "" : "";
            _baseUrl = url; UrlBox.Text = url; _lastId = 0; _messages.Clear(); MessagesList.Items.Clear();
            _initialPollDone = false;
            SaveConfig();
            StatusText.Text = "已连接：" + (doc.RootElement.TryGetProperty("roleName", out var rn) ? rn.GetString() : "");
            await PollAsync();
        }
        catch (Exception ex) { StatusText.Text = "连接失败：" + ex.Message; }
    }

    private async Task<HttpResponseMessage> ApiAsync(HttpMethod method, string path, object? payload = null)
    {
        using var req = new HttpRequestMessage(method, _baseUrl + path);
        req.Headers.TryAddWithoutValidation("X-Banji-Token", _token);
        if (payload is not null) req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        return await _http.SendAsync(req);
    }

    private async Task PollAsync()
    {
        if (_polling || string.IsNullOrWhiteSpace(_baseUrl) || string.IsNullOrWhiteSpace(_token)) return;
        _polling = true;
        try
        {
            using var resp = await ApiAsync(HttpMethod.Get, "/api/messages?after=" + _lastId);
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized) { _token = ""; StatusText.Text = "登录已过期，请重新配对"; return; }
            if (!resp.IsSuccessStatusCode) return;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("messages", out var arr)) return;
            var changed = false;
            foreach (var m in arr.EnumerateArray())
            {
                var msg = new Msg
                {
                    Id = m.GetProperty("id").GetInt64(),
                    Direction = m.GetProperty("direction").GetString() ?? "",
                    Sender = m.GetProperty("sender").GetString() ?? "",
                    Text = m.GetProperty("text").GetString() ?? "",
                    Time = m.GetProperty("time").GetString() ?? "",
                    AttachmentId = m.GetProperty("attachmentId").GetString() ?? "",
                    AttachmentName = m.GetProperty("attachmentName").GetString() ?? "",
                    AttachmentSize = m.GetProperty("attachmentSize").GetInt64(),
                    ToAll = m.TryGetProperty("toAll", out var ta) && ta.ValueKind == JsonValueKind.True
                };
                _messages.Add(msg); _lastId = Math.Max(_lastId, msg.Id); MessagesList.Items.Add(msg); changed = true;
                if (_initialPollDone && _voiceAlert && msg.Direction == "out" && !string.IsNullOrWhiteSpace(msg.Text))
                {
                    var alertMsg = msg;
                    Dispatcher.BeginInvoke(new Action(() => new AlertWindow(alertMsg.Sender, alertMsg.Text, true).Show()));
                }
            }
            if (changed) MessagesList.ScrollIntoView(MessagesList.Items[^1]);
            _initialPollDone = true;
            if (StatusText.Text.StartsWith("未连接") || StatusText.Text.StartsWith("连接失败")) StatusText.Text = "已连接";
        }
        catch { /* network retry on next tick */ }
        finally { _polling = false; }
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

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_token) || string.IsNullOrWhiteSpace(_baseUrl)) { StatusText.Text = "请先连接主端"; return; }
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
                using var sdoc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
                var root = sdoc.RootElement;
                var hidePet = root.TryGetProperty("hidePet", out var hp) && hp.GetBoolean();
                var showTable = root.TryGetProperty("showTable", out var st) && st.GetBoolean();
                action = action == "togglePet" ? (hidePet ? "pet.show" : "pet.hide") : (showTable ? "table.hide" : "table.show");
                payload = new { action };
            }
            else if (action == "timer.start") payload = new { action, minutes = 5 };
            else payload = new { action };
            using var resp = await ApiAsync(HttpMethod.Post, "/api/action", payload);
            StatusText.Text = resp.IsSuccessStatusCode ? "操作已发送：" + action : "操作失败：" + (int)resp.StatusCode;
        }
        catch (Exception ex) { StatusText.Text = "操作失败：" + ex.Message; }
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
            else StatusText.Text = "发送失败：" + (int)resp.StatusCode;
        }
        catch (Exception ex) { StatusText.Text = "发送失败：" + ex.Message; }
        finally { SendButton.IsEnabled = true; }
    }

    private async void OnAttachClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_token)) { StatusText.Text = "请先连接主端"; return; }
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "选择要发送的文件（文件夹可先压缩成 zip）", Filter = "所有文件|*.*" };
        if (dlg.ShowDialog() != true) return;
        await UploadFileAsync(dlg.FileName);
    }

    private async void OnFolderClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_token)) { StatusText.Text = "请先连接主端"; return; }
        using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "选择要发送的文件夹（会自动压缩成 zip）" };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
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
                using var bdoc = JsonDocument.Parse(await begin.Content.ReadAsStringAsync());
                if (!bdoc.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean()) { TransferText.Text = "上传开始失败"; return; }
                var uploadId = bdoc.RootElement.GetProperty("uploadId").GetString();
                const int chunk = 400 * 1024;
                var offset = 0;
                while (offset < bytes.Length)
                {
                    var len = Math.Min(chunk, bytes.Length - offset);
                    var b64 = Convert.ToBase64String(bytes, offset, len);
                    using var chunkResp = await ApiAsync(HttpMethod.Post, "/api/files/chunk", new { uploadId, data = b64 });
                    if (!chunkResp.IsSuccessStatusCode) { TransferText.Text = "分块上传失败"; return; }
                    offset += len;
                    TransferText.Text = $"正在上传 {uploadName}… {offset * 100 / Math.Max(1, bytes.Length)}%";
                }
                using var fin = await ApiAsync(HttpMethod.Post, "/api/files/finish", new { uploadId, text = InputBox.Text.Trim() });
                if (fin.IsSuccessStatusCode) { InputBox.Text = ""; TransferText.Text = "上传完成：" + uploadName; await PollAsync(); }
                else TransferText.Text = "上传完成但登记失败";
            }
        }
        catch (Exception ex) { TransferText.Text = "上传失败：" + ex.Message; }
        finally { AttachButton.IsEnabled = true; FolderButton.IsEnabled = true; }
    }

    private async void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        if (MessagesList.SelectedItem is not Msg msg || string.IsNullOrEmpty(msg.AttachmentId)) { TransferText.Text = "请先选中带附件的消息"; return; }
        var dlg = new Microsoft.Win32.SaveFileDialog { Title = "保存附件", FileName = msg.AttachmentName.Length > 0 ? msg.AttachmentName : "attachment.bin" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            DownloadButton.IsEnabled = false;
            await using var fs = new System.IO.FileStream(dlg.FileName, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.Read);
            long offset = 0, total = 0;
            while (true)
            {
                using var resp = await ApiAsync(HttpMethod.Get, $"/api/files/get?id={Uri.EscapeDataString(msg.AttachmentId)}&offset={offset}&count=524288");
                if (!resp.IsSuccessStatusCode) { TransferText.Text = "下载失败：" + (int)resp.StatusCode; return; }
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var root = doc.RootElement;
                var data = Convert.FromBase64String(root.GetProperty("data").GetString() ?? "");
                total = root.GetProperty("total").GetInt64();
                await fs.WriteAsync(data);
                offset += data.Length;
                TransferText.Text = $"正在下载… {Math.Min(100, offset * 100 / Math.Max(1, total))}%";
                if (root.GetProperty("eof").GetBoolean() || data.Length == 0) break;
            }
            TransferText.Text = "下载完成：" + Path.GetFileName(dlg.FileName);
        }
        catch (Exception ex) { TransferText.Text = "下载失败：" + ex.Message; }
        finally { DownloadButton.IsEnabled = true; }
    }
}
