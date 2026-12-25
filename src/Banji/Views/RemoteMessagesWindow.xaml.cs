using System.Windows;
using System.Windows.Threading;
using Banji.Core.Boot;
using Banji.Core.Remote;
using Microsoft.Win32;

namespace Banji.Views;

public partial class RemoteMessagesWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private readonly RemoteMessageStore? _store;
    private long _lastId;

    public RemoteMessagesWindow()
    {
        InitializeComponent();
        _store = AppServices.Current.RemoteControl?.Messages;
        _timer.Tick += (_, _) => RefreshMessages();
        Loaded += (_, _) => { RefreshMessages(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    private void RefreshMessages()
    {
        if (_store is null) return;
        var list = _store.GetAfter(_lastId);
        foreach (var m in list)
        {
            _lastId = Math.Max(_lastId, m.Id);
            var arrow = m.Direction == "out" ? "主端 → 远端" : "远端 → 主端";
            var attach = string.IsNullOrEmpty(m.AttachmentId) ? "" : $"\n📎 {m.AttachmentName}（{m.AttachmentSize / 1024.0:0.0} KB）";
            MessageList.Items.Add($"[{m.Time:HH:mm:ss}] {m.Sender} · {arrow}\n{m.Text}{attach}");
        }
        if (list.Count > 0) MessageList.ScrollIntoView(MessageList.Items[^1]);
    }

    private void OnSendClick(object sender, RoutedEventArgs e)
    {
        if (_store is null) { MessageBox.Show(this, "手机遥控服务尚未启动。", "远端消息"); return; }
        var text = InputBox.Text.Trim();
        if (text.Length == 0) return;
        _store.AddOutgoing(text);
        InputBox.Text = "";
        RefreshMessages();
    }

    private void OnAttachClick(object sender, RoutedEventArgs e)
    {
        if (_store is null) { MessageBox.Show(this, "手机遥控服务尚未启动。", "远端消息"); return; }
        var dlg = new OpenFileDialog { Title = "选择要发给远端的文件", Filter = "所有文件|*.*" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            _store.AddOutgoing(InputBox.Text.Trim().Length > 0 ? InputBox.Text.Trim() : "发送了文件：" + System.IO.Path.GetFileName(dlg.FileName), dlg.FileName);
            InputBox.Text = "";
            RefreshMessages();
        }
        catch (Exception ex) { MessageBox.Show(this, "发送失败：" + ex.Message, "远端消息"); }
    }
}
