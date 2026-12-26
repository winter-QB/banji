using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Remote;
using Microsoft.Win32;

namespace ClassPilot.Views;

public partial class RemoteMessagesWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private readonly HashSet<string> _selectedIds = new(StringComparer.Ordinal);
    private List<RemoteRecipientInfo> _recipients = new();
    private string _recipientSignature = "";
    private bool _allSelected = true;
    private bool _updatingRecipientChecks;
    private bool _retentionReady;
    private long _lastId;

    public RemoteMessagesWindow()
    {
        InitializeComponent();
        var options = new List<int> { 50, 100, 200, 500, 1000, 2000, 5000 };
        var currentLimit = AppServices.Current.Settings.Current.RemoteMessageHistoryLimit;
        if (!options.Contains(currentLimit)) { options.Add(currentLimit); options.Sort(); }
        RetentionBox.ItemsSource = options;
        RetentionBox.SelectedItem = currentLimit;
        _retentionReady = true;
        _timer.Tick += (_, _) => RefreshAll();
        Loaded += (_, _) => { RefreshAll(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
        MessageList.SelectionChanged += (_, _) => UpdateReceiveButton();
    }

    private void UpdateReceiveButton()
    {
        if (ReceiveAttachmentButton is null) return;
        var msg = (MessageList.SelectedItem as TextBlock)?.Tag as RemoteMessage;
        ReceiveAttachmentButton.IsEnabled = msg is not null && !string.IsNullOrEmpty(msg.AttachmentId);
    }

    private RemoteMessageStore? Store => AppServices.Current.RemoteControl?.Messages;

    private void RefreshAll()
    {
        RefreshRecipients();
        RefreshMessages();
    }

    private void RefreshRecipients()
    {
        var list = AppServices.Current.RemoteControl?.GetRecipients().ToList() ?? new List<RemoteRecipientInfo>();
        var signature = string.Join("\u001f", list.Select(r => r.Id + "=" + r.Name));
        _selectedIds.RemoveWhere(id => !list.Any(r => string.Equals(r.Id, id, StringComparison.Ordinal)));
        if (signature != _recipientSignature)
        {
            _recipientSignature = signature;
            _recipients = list;
            RecipientPanel.Children.Clear();
            if (_recipients.Count == 0)
            {
                RecipientPanel.Children.Add(new TextBlock
                {
                    Text = "暂无已配对的远端，请先在「手机遥控」窗口启动服务并生成配对码。",
                    Foreground = System.Windows.Media.Brushes.SlateGray,
                    FontSize = 12,
                    Margin = new Thickness(2, 3, 2, 3)
                });
            }
            else
            {
                foreach (var recipient in _recipients)
                {
                    var check = new CheckBox
                    {
                        Content = recipient.Name,
                        Tag = recipient.Id,
                        Margin = new Thickness(0, 2, 18, 2),
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = $"{recipient.RoleName} · 最近活跃 {recipient.LastSeen:HH:mm:ss}"
                    };
                    check.Checked += OnRecipientCheckChanged;
                    check.Unchecked += OnRecipientCheckChanged;
                    RecipientPanel.Children.Add(check);
                }
            }
        }
        UpdateRecipientState();
    }

    private void UpdateRecipientState()
    {
        AllCheck.IsChecked = _allSelected;
        AllCheck.IsEnabled = _recipients.Count > 0;
        _updatingRecipientChecks = true;
        try
        {
            foreach (var check in RecipientPanel.Children.OfType<CheckBox>())
            {
                var id = check.Tag as string ?? "";
                check.IsEnabled = !_allSelected;
                check.IsChecked = _allSelected || _selectedIds.Contains(id);
            }
        }
        finally { _updatingRecipientChecks = false; }

        if (_recipients.Count == 0)
        {
            RecipientHint.Text = "暂无已配对远端";
            return;
        }
        if (_allSelected)
        {
            RecipientHint.Text = $"将发送给全部 {_recipients.Count} 个远端";
            return;
        }
        var chosen = _recipients.Count(r => _selectedIds.Contains(r.Id));
        RecipientHint.Text = chosen == 0 ? "请勾选至少一个远端" : $"已选择 {chosen} / {_recipients.Count} 个远端";
    }

    private void OnAllCheckChanged(object sender, RoutedEventArgs e)
    {
        // XAML 里的初始 IsChecked="True" 会在 InitializeComponent 期间触发一次，此时后面控件尚未创建。
        if (RecipientPanel is null || RecipientHint is null || AllCheck is null) return;
        _allSelected = AllCheck.IsChecked == true;
        if (!_allSelected) _selectedIds.Clear();
        UpdateRecipientState();
    }

    private void OnRecipientCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingRecipientChecks || _allSelected || sender is not CheckBox check || check.Tag is not string id) return;
        if (check.IsChecked == true) _selectedIds.Add(id);
        else _selectedIds.Remove(id);
        UpdateRecipientState();
    }

    private void OnRefreshRecipientsClick(object sender, RoutedEventArgs e) => RefreshRecipients();

    private void OnRetentionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_retentionReady || RetentionBox.SelectedItem is not int limit) return;
        AppServices.Current.Settings.Update(s => s.RemoteMessageHistoryLimit = limit);
        var service = AppServices.Current.RemoteControl;
        if (service is not null) service.Messages.SetHistoryLimit(limit);
        _lastId = 0;
        MessageList.Items.Clear();
        RefreshMessages();
    }

    private void RefreshMessages()
    {
        var store = Store;
        if (store is null) return;
        var list = store.GetAfter(_lastId);
        foreach (var m in list)
        {
            _lastId = Math.Max(_lastId, m.Id);
            var attach = string.IsNullOrEmpty(m.AttachmentId) ? "" : $"\n📎 {m.AttachmentName}（{m.AttachmentSize / 1024.0:0.0} KB）";
            var head = m.Direction == "out"
                ? $"[{m.Time:HH:mm:ss}] 主端 → {TargetLabel(m)}"
                : $"[{m.Time:HH:mm:ss}] {m.Sender} · 远端 → 主端";
            MessageList.Items.Add(new TextBlock
            {
                Text = head + "\n" + m.Text + attach,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2),
                Tag = m
            });
        }
        // v1.15（R16）：与网页端一致——主端窗口也把本地列表裁剪到 HistoryLimit（从头部移除最早的项）。
        // 服务端裁剪后主端刷新只取新消息；重开窗口时 _lastId=0，GetAfter 按每批 200 条分批补齐到最新。
        var limit = store.HistoryLimit;
        while (MessageList.Items.Count > limit) MessageList.Items.RemoveAt(0);
        if (list.Count > 0 && MessageList.Items.Count > 0) MessageList.ScrollIntoView(MessageList.Items[^1]);
        UpdateReceiveButton();
    }

    private void OnReceiveAttachmentClick(object sender, RoutedEventArgs e)
    {
        var store = Store;
        var msg = (MessageList.SelectedItem as TextBlock)?.Tag as RemoteMessage;
        if (store is null || msg is null || string.IsNullOrEmpty(msg.AttachmentId))
        {
            MessageBox.Show(this, "请先在消息列表里选中一条带附件的消息。", "确认接收附件");
            return;
        }
        var name = string.IsNullOrWhiteSpace(msg.AttachmentName) ? "attachment.bin" : System.IO.Path.GetFileName(msg.AttachmentName);
        foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        if (name.Length == 0) name = "attachment.bin";
        var dlg = new SaveFileDialog
        {
            Title = "确认接收文件 - ClassPilot",
            FileName = name,
            Filter = "所有文件|*.*",
            OverwritePrompt = true
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            if (!store.TryCopyAttachmentTo(msg.AttachmentId, dlg.FileName))
            {
                MessageBox.Show(this, "接收失败：附件可能已被清理或不存在。", "确认接收附件", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            MessageBox.Show(this, "附件已保存到：\n" + dlg.FileName, "确认接收附件", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "接收失败：" + ex.Message, "确认接收附件", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string TargetLabel(RemoteMessage m)
    {
        if (m.ToAll || m.RecipientIds.Count == 0) return "所有人";
        var names = new List<string>();
        for (var i = 0; i < m.RecipientIds.Count; i++)
            names.Add(i < m.RecipientNames.Count && !string.IsNullOrWhiteSpace(m.RecipientNames[i]) ? m.RecipientNames[i] : m.RecipientIds[i]);
        return string.Join("、", names);
    }

    private bool TryGetTargets(out bool toAll, out List<string> recipientIds)
    {
        toAll = false;
        recipientIds = new List<string>();
        if (_recipients.Count == 0)
        {
            MessageBox.Show(this, "当前没有已配对的远端。请先在「手机遥控」窗口启动服务并生成配对码。", "远端消息");
            return false;
        }
        if (_allSelected)
        {
            toAll = true;
            return true;
        }
        recipientIds = _recipients.Where(r => _selectedIds.Contains(r.Id)).Select(r => r.Id).ToList();
        if (recipientIds.Count == 0)
        {
            MessageBox.Show(this, "请先勾选至少一个远端，或勾选「所有人」。", "远端消息");
            return false;
        }
        return true;
    }

    private void SendToTargets(string text, string? attachmentPath)
    {
        var service = AppServices.Current.RemoteControl;
        if (service is null) { MessageBox.Show(this, "手机遥控服务尚未启动。", "远端消息"); return; }
        if (!TryGetTargets(out var toAll, out var recipientIds)) return;
        try
        {
            service.SendOutgoingMessage(text, attachmentPath, toAll, recipientIds);
            InputBox.Text = "";
            RefreshMessages();
        }
        catch (Exception ex) { MessageBox.Show(this, "发送失败：" + ex.Message, "远端消息"); }
    }

    private void OnSendClick(object sender, RoutedEventArgs e)
    {
        var text = InputBox.Text.Trim();
        if (text.Length == 0) return;
        SendToTargets(text, null);
    }

    private void OnAttachClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "选择要发给远端的文件", Filter = "所有文件|*.*" };
        if (dlg.ShowDialog() != true) return;
        var text = InputBox.Text.Trim().Length > 0 ? InputBox.Text.Trim() : "发送了文件：" + System.IO.Path.GetFileName(dlg.FileName);
        SendToTargets(text, dlg.FileName);
    }
}
