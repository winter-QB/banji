using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClassPilot.Remote;

/// <summary>v1.13.0：收到学生/主端传旨时的全屏强提醒（高斯模糊背景 + 传旨提示音 + 中文朗读 + 确认接收文件）。</summary>
public partial class AlertWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _speechTimer = new() { Interval = TimeSpan.FromMilliseconds(4200) };
    // v1.15（R12）：提示音约 4 秒；用独立计时器标记“提示音结束”，与“朗读结束”都完成后才恢复系统音量。
    private readonly DispatcherTimer _cueTimer = new() { Interval = TimeSpan.FromMilliseconds(4200) };
    private readonly Func<Task<string?>>? _onConfirmReceive;
    private readonly bool _speak;
    private readonly object _speechLock = new();
    private int _remaining;
    private byte[]? _soundBytes;
    private SystemVolume.VolumeSnapshot? _volumeSnapshot;
    private object? _voice;
    private bool _closed;
    private bool _cueDone;
    private bool _speechDone;
    private bool _volumeRestored;

    public AlertWindow(string sender, string text, bool speak, string attachmentId = "", string attachmentName = "",
        long attachmentSize = 0, Func<Task<string?>>? onConfirmReceive = null)
    {
        InitializeComponent();
        // 在窗口显示前抓取桌面背景，避免把传旨窗口自身抓进模糊底图。
        CaptureBlurredBackdrop();
        _speak = speak;
        _onConfirmReceive = onConfirmReceive;
        SenderText.Text = "来自 " + (string.IsNullOrWhiteSpace(sender) ? "远端" : sender);
        BodyText.Text = text;
        if (!string.IsNullOrEmpty(attachmentId))
        {
            AttachmentText.Text = $"📎 {attachmentName}（{FormatSize(attachmentSize)}）\n点击「确认接收…」后选择保存位置";
            AttachmentPanel.Visibility = Visibility.Visible;
            if (onConfirmReceive is null) ReceiveButton.Visibility = Visibility.Collapsed;
        }
        _remaining = attachmentId.Length > 0 ? 20 : 15;
        HintText.Text = $"{_remaining} 秒后自动关闭";
        _timer.Tick += (_, _) =>
        {
            _remaining--;
            if (_remaining <= 0) { Close(); return; }
            HintText.Text = $"{_remaining} 秒后自动关闭";
        };
        _speechTimer.Tick += (_, _) => StartSpeech();
        _cueTimer.Tick += (_, _) => { _cueTimer.Stop(); _cueDone = true; MaybeRestoreVolume(); };
        Loaded += OnLoaded;
        Closed += OnClosed;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape || ((e.Key is Key.Enter or Key.Space) && Keyboard.FocusedElement is not System.Windows.Controls.Button && AttachmentPanel.Visibility != Visibility.Visible))
            {
                Close();
                e.Handled = true;
            }
        };
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB"
        : bytes >= 1024 ? $"{bytes / 1024.0:0.0} KB" : $"{bytes} B";

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Normal;
        Left = 0;
        Top = 0;
        Width = Math.Max(1, SystemParameters.PrimaryScreenWidth);
        Height = Math.Max(1, SystemParameters.PrimaryScreenHeight);
        PlayAlert();
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            Activate();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW); } catch { }
            }), DispatcherPriority.Background);
        }
        catch { /* ignore */ }
        _timer.Start();
    }

    private void PlayAlert()
    {
        _volumeSnapshot = null;
        _volumeRestored = false;
        _cueDone = false;
        _speechDone = false;
        try
        {
            var asm = typeof(AlertWindow).Assembly;
            using var stream = asm.GetManifestResourceStream("ClassPilot.Remote.Assets.decree-alert.wav");
            if (stream is not null)
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                _soundBytes = ms.ToArray();
                _volumeSnapshot = SystemVolume.RaiseToMaximum();
                PlaySoundMemory(_soundBytes, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
            }
        }
        catch { /* 提示音失败不影响全屏提醒 */ }
        finally
        {
            // v1.15（R12）：提示音播完后标记 _cueDone；朗读在 4.2 秒后开始，音量保持到两者都结束（以较晚者为准）。
            if (_soundBytes is null)
            {
                _cueDone = true;
                _speechTimer.Start();
            }
            else
            {
                _cueTimer.Start();
                _speechTimer.Start();
            }
        }
    }

    private void StartSpeech()
    {
        _speechTimer.Stop();
        // 窗口已关闭或不需要朗读：直接标记朗读结束（若提示音也已结束则恢复音量）。
        if (_closed) { MarkSpeechDone(); return; }
        if (!_speak || string.IsNullOrWhiteSpace(BodyText.Text)) { MarkSpeechDone(); return; }
        var text = BodyText.Text;
        var thread = new Thread(() =>
        {
            object? voice = null;
            try
            {
                if (_closed) return; // 朗读开始前窗口已关闭：OnClosed 已恢复音量，不再启动朗读
                var type = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (type is null) return;
                voice = Activator.CreateInstance(type);
                if (voice is null) return;
                lock (_speechLock) _voice = voice;
                try
                {
                    var voices = type.InvokeMember("GetVoices", BindingFlags.InvokeMethod, null, voice, new object[] { "Language=804" });
                    if (voices is not null)
                    {
                        var count = Convert.ToInt32(voices.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, voices, null));
                        if (count > 0)
                        {
                            var token = voices.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, voices, new object[] { 0 });
                            if (token is not null) type.InvokeMember("Voice", BindingFlags.SetProperty, null, voice, new[] { token });
                        }
                    }
                }
                catch { }
                type.InvokeMember("Speak", BindingFlags.InvokeMethod, null, voice, new object[] { text, 0 });
            }
            catch { }
            finally
            {
                lock (_speechLock) { if (ReferenceEquals(_voice, voice)) _voice = null; }
                try { if (voice is not null && Marshal.IsComObject(voice)) Marshal.FinalReleaseComObject(voice); } catch { }
                // 无论朗读成功、失败还是找不到语音，都标记“朗读结束”并尝试恢复音量（异常也保证恢复）。
                MarkSpeechDoneFromThread();
            }
        }) { IsBackground = true, Name = "RemoteDecreeSpeech" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>朗读线程 → UI 线程：标记朗读结束（SAPI 同步朗读返回即结束；异常在 finally 中也会调用）。</summary>
    private void MarkSpeechDoneFromThread()
    {
        try
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            Dispatcher.BeginInvoke(new Action(MarkSpeechDone));
        }
        catch { /* 窗口/应用已退出：OnClosed 已做过强制恢复 */ }
    }

    private void MarkSpeechDone()
    {
        _speechDone = true;
        MaybeRestoreVolume();
    }

    /// <summary>v1.15（R12）：提示音与朗读都结束时才恢复原音量（以较晚者为准）。</summary>
    private void MaybeRestoreVolume()
    {
        if (!_cueDone || !_speechDone) return;
        RestoreVolumeOnce();
    }

    /// <summary>幂等恢复：只真正恢复一次；关闭窗口时可再次调用。</summary>
    private void RestoreVolumeOnce()
    {
        if (_volumeRestored) return;
        _volumeRestored = true;
        var snapshot = _volumeSnapshot;
        _volumeSnapshot = null;
        if (snapshot is null) return;
        try { SystemVolume.Restore(snapshot); } catch { /* 恢复失败不影响关闭 */ }
    }

    private void StopSpeech()
    {
        object? voice;
        lock (_speechLock) voice = _voice;
        if (voice is null) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (type is not null) type.InvokeMember("Speak", BindingFlags.InvokeMethod, null, voice, new object[] { "", 1 });
            }
            catch { /* ignore */ }
        });
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        // v1.15（R12）：关闭窗口时停止计时/提示音/朗读，并强制完成标记后幂等恢复音量；
        // 若提示音/朗读已先结束，这里只是再次调用（不会重复恢复）。
        _closed = true;
        _timer.Stop();
        _speechTimer.Stop();
        _cueTimer.Stop();
        try { PlaySoundMemory(null, IntPtr.Zero, SND_PURGE); } catch { }
        try { StopSpeech(); } catch { /* ignore */ }
        _soundBytes = null;
        _cueDone = true;
        _speechDone = true;
        try { RestoreVolumeOnce(); } catch { /* ignore */ }
    }

    private async void OnReceiveClick(object sender, RoutedEventArgs e)
    {
        if (_onConfirmReceive is null) return;
        _timer.Stop();
        ReceiveButton.IsEnabled = false;
        AttachmentHint.Text = "请选择保存位置并等待接收完成…";
        AttachmentHint.Visibility = Visibility.Visible;
        HintText.Text = "正在接收附件";
        try
        {
            var saved = await _onConfirmReceive();
            if (_closed) return;
            if (string.IsNullOrEmpty(saved))
            {
                ReceiveButton.IsEnabled = true;
                AttachmentHint.Text = "已取消；可在消息列表选中该消息后点「确认接收附件…」重新接收。";
                _remaining = 10;
                HintText.Text = $"{_remaining} 秒后自动关闭";
                _timer.Start();
                return;
            }
            ReceiveButton.Visibility = Visibility.Collapsed;
            AttachmentHint.Text = "已接收并保存到：\n" + saved;
            HintText.Text = "点「关 闭」或按 Esc 关闭";
        }
        catch (Exception ex)
        {
            if (_closed) return;
            ReceiveButton.IsEnabled = true;
            AttachmentHint.Text = "接收失败：" + ex.Message;
            HintText.Text = "点「关 闭」或按 Esc 关闭";
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void CaptureBlurredBackdrop()
    {
        try
        {
            var width = GetSystemMetrics(SM_CXSCREEN);
            var height = GetSystemMetrics(SM_CYSCREEN);
            var screenDc = GetDC(IntPtr.Zero);
            if (width <= 0 || height <= 0 || screenDc == IntPtr.Zero) return;
            var memoryDc = CreateCompatibleDC(screenDc);
            var hBitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (memoryDc == IntPtr.Zero || hBitmap == IntPtr.Zero)
            {
                if (memoryDc != IntPtr.Zero) DeleteDC(memoryDc);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                ReleaseDC(IntPtr.Zero, screenDc);
                return;
            }
            var old = SelectObject(memoryDc, hBitmap);
            try
            {
                if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, 0, 0, SRCCOPY)) return;
                var source = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                var scaled = new TransformedBitmap(source, new ScaleTransform(0.5, 0.5));
                scaled.Freeze();
                BackdropImage.Source = scaled;
                BackdropImage.Effect = new BlurEffect
                {
                    Radius = 24,
                    KernelType = KernelType.Gaussian,
                    RenderingBias = RenderingBias.Performance
                };
            }
            finally
            {
                SelectObject(memoryDc, old);
                DeleteObject(hBitmap);
                DeleteDC(memoryDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
        catch { /* ignore */ }
    }

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;
    private const uint SRCCOPY = 0x00CC0020;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SND_ASYNC = 0x0001;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_MEMORY = 0x0004;
    private const uint SND_PURGE = 0x0040;

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hDc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr destDc, int x, int y, int width, int height,
        IntPtr srcDc, int srcX, int srcY, uint rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hDc);
    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    private static extern bool PlaySoundMemory(byte[]? sound, IntPtr hmod, uint flags);
}
