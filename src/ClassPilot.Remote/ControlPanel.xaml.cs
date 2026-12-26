using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ClassPilot.Remote;

public partial class ControlPanel : Window
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly string _baseUrl;
    private readonly string _token;
    // v1.15（R4）：文案写“状态每 5 秒刷新”，这里真正用 5 秒定时器驱动；_refreshing 防止慢请求叠加。
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _refreshing;
    private bool _closed;

    private sealed class CourseLine
    {
        public int Index { get; set; }
        public string Text { get; set; } = "";
        public override string ToString() => Text;
    }

    public ControlPanel(string baseUrl, string token)
    {
        InitializeComponent();
        _baseUrl = baseUrl.TrimEnd('/'); _token = token;
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
        Loaded += async (_, _) => { _refreshTimer.Start(); await RefreshAsync(); };
        Closed += (_, _) => { _closed = true; _refreshTimer.Stop(); };
    }

    private async Task<JsonDocument?> ApiAsync(string path, object? payload = null)
    {
        try
        {
            using var req = new HttpRequestMessage(payload is null ? HttpMethod.Get : HttpMethod.Post, _baseUrl + path);
            req.Headers.TryAddWithoutValidation("X-ClassPilot-Token", _token);
            if (payload is not null) req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req);
            var text = await resp.Content.ReadAsStringAsync();
            JsonDocument? doc = null;
            try { doc = JsonDocument.Parse(text); } catch (JsonException) { doc = null; }
            if (doc is null)
            {
                // v1.15（R5）：中继/反代返回非 JSON（纯文本错误页等）时显示 HTTP 状态 + 文本摘要，不再静默“网络响应异常”。
                StatusText.Text = $"HTTP {(int)resp.StatusCode}：{Summarize(text)}";
                return null;
            }
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                StatusText.Text = $"HTTP {(int)resp.StatusCode}：响应格式异常（不是 JSON 对象）";
                return null;
            }
            return doc;
        }
        catch (Exception ex) { StatusText.Text = "请求失败：" + ex.Message; return null; }
    }

    private static string Summarize(string? text)
    {
        var s = System.Text.RegularExpressions.Regex.Replace((text ?? "").Trim(), @"\s+", " ");
        if (s.Length == 0) return "网络响应异常（空响应）";
        return s.Length <= 80 ? s : s[..80] + "…";
    }

    private async Task RefreshAsync()
    {
        // 防重入：上一次请求（最长 60 秒超时）还没回来时，定时器/操作触发的刷新直接跳过，避免请求堆积。
        if (_refreshing || _closed) return;
        _refreshing = true;
        try
        {
        using var doc = await ApiAsync("/api/state");
        if (doc is null) return;
        var r = doc.RootElement;
        if (!r.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True) { StatusText.Text = r.TryGetProperty("error", out var e) ? e.GetString() ?? "未登录" : "未登录"; return; }
        var role = r.TryGetProperty("roleName", out var rn) ? rn.GetString() : "";
        var phase = r.TryGetProperty("phase", out var ph) ? ph.GetString() : "";
        StatusText.Text = "角色：" + role + " · 当前：" + phase + " · 状态每 5 秒刷新";
        string cur = r.TryGetProperty("current", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("course", out var cc) ? cc.GetString() ?? "" : "";
        string next = r.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.Object && n.TryGetProperty("course", out var nc) ? nc.GetString() ?? "" : "";
        CurrentText.Text = "当前：" + (cur.Length > 0 ? cur : "—") + "　下节：" + (next.Length > 0 ? next : "—");
        TimetableList.Items.Clear();
        if (r.TryGetProperty("today", out var today) && today.ValueKind == JsonValueKind.Array)
        {
            foreach (var courseEl in today.EnumerateArray())
            {
                var idx = courseEl.TryGetProperty("index", out var ie) && ie.TryGetInt32(out var i) ? i : 0;
                var course = courseEl.TryGetProperty("course", out var ce) ? ce.GetString() ?? "" : "";
                var start = courseEl.TryGetProperty("start", out var se) ? se.GetString() ?? "" : "";
                var end = courseEl.TryGetProperty("end", out var ee) ? ee.GetString() ?? "" : "";
                TimetableList.Items.Add(new CourseLine { Index = idx, Text = $"第 {idx} 节　{course}　{start}-{end}" });
            }
        }
        DeleteKeyButton.Visibility = r.TryGetProperty("hasPermanentKey", out var hp) && hp.ValueKind == JsonValueKind.True ? Visibility.Visible : Visibility.Collapsed;
        if (r.TryGetProperty("permanentKeys", out var pk) && pk.ValueKind == JsonValueKind.Array)
        {
            var names = pk.EnumerateArray().Select(k => (k.TryGetProperty("ownerName", out var on) ? on.GetString() : "") + (k.TryGetProperty("subject", out var sj) ? "（" + sj.GetString() + "）" : "")).Where(s => s.Length > 0);
            PermText.Text = "已有授权：" + string.Join("、", names);
        }
        else PermText.Text = "当前角色无查看永久授权列表的权限；如你是永久授权用户可删除自己的授权码。";
        }
        finally { _refreshing = false; }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void OnEditCourseClick(object sender, RoutedEventArgs e)
    {
        if (TimetableList.SelectedItem is not CourseLine line) { StatusText.Text = "请先选中一节"; return; }
        var course = CourseBox.Text.Trim();
        if (course.Length == 0) { StatusText.Text = "课程名为空；要取消请点“取消这节”"; return; }
        var doc = await ApiAsync("/api/action", new { action = "timetable.set", periodIndex = line.Index, course });
        ReportAction(doc);
    }

    private async void OnCancelCourseClick(object sender, RoutedEventArgs e)
    {
        if (TimetableList.SelectedItem is not CourseLine line) { StatusText.Text = "请先选中一节"; return; }
        var doc = await ApiAsync("/api/action", new { action = "timetable.set", periodIndex = line.Index, cancel = true });
        ReportAction(doc);
    }

    private async void OnClearOverrideClick(object sender, RoutedEventArgs e)
    {
        var doc = await ApiAsync("/api/action", new { action = "timetable.clear" });
        ReportAction(doc);
    }

    private async void OnSendDecreeClick(object sender, RoutedEventArgs e)
    {
        var text = DecreeText.Text.Trim();
        var sig = SignatureBox.Text.Trim();
        if (text.Length == 0 || sig.Length == 0) { StatusText.Text = "传旨内容和署名不能为空"; return; }
        if (!int.TryParse(SecondsBox.Text, out var sec)) sec = 10;
        var mode = ModeBox.SelectedIndex == 1 ? "banner" : "bubble";
        var doc = await ApiAsync("/api/action", new { action = "notice.send", text, signature = sig, recipient = "全班", mode, seconds = Math.Clamp(sec, 1, 300) });
        ReportAction(doc);
    }

    private async void OnDeleteOwnKeyClick(object sender, RoutedEventArgs e)
    {
        if (System.Windows.MessageBox.Show(this, "确定删除自己的永久授权码？当前登录会失效。", "永久授权", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var doc = await ApiAsync("/api/action", new { action = "auth.delete-self" });
        ReportAction(doc);
    }

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button b) return;
        var doc = await ApiAsync("/api/action", new { action = b.Tag as string ?? "" });
        ReportAction(doc);
    }

    private async void OnTimerStartClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(MinutesBox.Text, out var min)) min = 5;
        var doc = await ApiAsync("/api/action", new { action = "timer.start", minutes = Math.Clamp(min, 1, 120) });
        ReportAction(doc);
    }

    private async void ReportAction(JsonDocument? doc)
    {
        if (doc is null) return;
        var r = doc.RootElement;
        var msg = r.TryGetProperty("message", out var m) ? m.GetString() ?? "" : (r.TryGetProperty("error", out var er) ? er.GetString() ?? "" : "");
        doc.Dispose();
        await RefreshAsync();
        // RefreshAsync 会把状态栏改成“角色/阶段”；操作结果（成功消息或错误原因）随后覆盖，保证用户看得到。
        if (!string.IsNullOrWhiteSpace(msg)) StatusText.Text = msg;
    }
}
