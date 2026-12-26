using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Views;

/// <summary>v1.8.0 手机「传旨」：全屏霸屏显示一条消息，按指定时长自动关闭（样式类似计时器超时）。</summary>
public partial class RemoteDecreeWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _ttsStartTimer;
    private readonly Func<string?>? _confirmReceive;
    private SystemVolume.VolumeSnapshot? _volumeSnapshot;
    private int _remaining;
    private bool _closed;

    public RemoteDecreeWindow(string message, int seconds, string sender = "", string attachmentName = "",
        long attachmentSize = 0, Func<string?>? confirmReceive = null)
    {
        InitializeComponent();
        // v1.15（R13）：在窗口显示前抓取桌面背景（与远端 AlertWindow 一致），避免把传旨窗口自身/其他弹窗抓进模糊底图。
        CaptureBlurredBackdrop();
        MessageText.Text = message;
        _confirmReceive = confirmReceive;
        if (!string.IsNullOrWhiteSpace(sender))
        {
            SenderText.Text = "来自 " + sender;
            SenderText.Visibility = Visibility.Visible;
        }
        if (!string.IsNullOrEmpty(attachmentName) || confirmReceive is not null)
        {
            AttachmentText.Text = $"📎 {attachmentName}（{FormatSize(attachmentSize)}）\n点击「确认接收…」后选择保存位置";
            AttachmentPanel.Visibility = Visibility.Visible;
            if (confirmReceive is null) ConfirmReceiveButton.Visibility = Visibility.Collapsed;
        }
        _remaining = Math.Clamp(seconds, 1, 300);
        HintText.Text = $"{_remaining} 秒后自动关闭";
        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            _remaining--;
            if (_remaining <= 0) { Close(); return; }
            HintText.Text = $"{_remaining} 秒后自动关闭";
        };
        _ttsStartTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(4200) };
        _ttsStartTimer.Tick += (_, _) => StartDecreeSpeech();
        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _ttsStartTimer.Stop();
            try { PlaySound(null, IntPtr.Zero, SND_PURGE); } catch { }
            try { SystemSpeech.Stop(); } catch { /* ignore */ }
            RestoreDecreeVolume(); // 幂等：朗读结束回调之后再次调用不会重复恢复
        };
        KeyDown += (_, e) =>
        {
            // v1.15（R13）：Enter/Space 在焦点不是按钮且附件面板可见时不应误关（与远端 AlertWindow 规则一致）。
            if (e.Key == Key.Escape || ((e.Key is Key.Enter or Key.Space) &&
                                        Keyboard.FocusedElement is not Button &&
                                        AttachmentPanel.Visibility != Visibility.Visible))
            {
                Close();
                e.Handled = true;
            }
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Normal;
        Left = 0;
        Top = 0;
        Width = Math.Max(1, SystemParameters.PrimaryScreenWidth);
        Height = Math.Max(1, SystemParameters.PrimaryScreenHeight);
        PlayDecreeAlert();
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.SetToolWindow(hwnd, true);
            NativeMethods.ReassertTopmost(hwnd);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { NativeMethods.ReassertTopmost(hwnd); } catch { /* ignore */ }
            }), DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            Log.Warn($"传旨窗口置顶失败：{ex.Message}");
        }
        _timer.Start();
    }

    private void PlayDecreeAlert()
    {
        var wav = Path.Combine(AppContext.BaseDirectory, "Assets", "Audio", "decree-alert.wav");
        if (!File.Exists(wav))
        {
            // v1.15（R13）：提示音缺失只跳过提示音（不提升系统音量），仍按 4.2 秒计时进入朗读，不再直接 return 导致不朗读。
            Log.Warn($"传旨提示音缺失（跳过提示音，仍继续朗读）：{wav}");
            _ttsStartTimer.Start();
            return;
        }
        // 必须在管理员权限下；失败只记录日志，不影响传旨窗口显示。
        _volumeSnapshot = SystemVolume.RaiseToMaximum();
        try
        {
            PlaySound(wav, IntPtr.Zero, SND_FILENAME | SND_ASYNC | SND_NODEFAULT);
            Log.Info($"传旨提示音已播放（约 4 秒，系统音量已设为 100%；原音量 {_volumeSnapshot?.Level:P0}，静音={_volumeSnapshot?.Mute}）");
        }
        catch (Exception ex)
        {
            Log.Warn($"传旨提示音播放失败：{ex.Message}");
        }
        finally
        {
            _ttsStartTimer.Start();
        }
    }

    private void StartDecreeSpeech()
    {
        _ttsStartTimer.Stop();
        if (_closed) { RestoreDecreeVolume(); return; }
        Action done = () =>
        {
            // 朗读线程 → UI 线程恢复音量；窗口已关闭时 RestoreDecreeVolume 是幂等的空操作。
            try { Dispatcher.BeginInvoke(new Action(RestoreDecreeVolume)); } catch { RestoreDecreeVolume(); }
        };
        try
        {
            var s = AppServices.Current.Settings.Current;
            if (string.Equals(s.Ai.TtsEngine, "piper", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(s.Ai.PiperExePath) && File.Exists(s.Ai.PiperModelPath))
            {
                Log.Info("传旨提示音结束，开始 Piper 自然语音朗读");
                SystemSpeech.SpeakPiperAsync(MessageText.Text, s.Ai.PiperExePath, s.Ai.PiperModelPath, done);
                return;
            }
        }
        catch { /* fallback to SAPI */ }
        Log.Info("传旨提示音结束，开始系统语音朗读");
        try { SystemSpeech.SpeakAsync(MessageText.Text, done); }
        catch (Exception ex)
        {
            // 朗读无法启动时也要恢复音量（正常路径由 SystemSpeech 的 done 回调保证）。
            Log.Warn($"传旨朗读启动失败：{ex.Message}");
            RestoreDecreeVolume();
        }
    }

    private void RestoreDecreeVolume()
    {
        _ttsStartTimer.Stop();
        var snapshot = _volumeSnapshot;
        _volumeSnapshot = null;
        if (snapshot is not null) SystemVolume.Restore(snapshot);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnConfirmReceiveClick(object sender, RoutedEventArgs e)
    {
        if (_confirmReceive is null) return;
        _timer.Stop();
        ConfirmReceiveButton.IsEnabled = false;
        AttachmentHint.Text = "请选择保存位置…";
        AttachmentHint.Visibility = Visibility.Visible;
        HintText.Text = "正在确认接收附件";
        try
        {
            var saved = _confirmReceive();
            if (string.IsNullOrEmpty(saved))
            {
                ConfirmReceiveButton.IsEnabled = true;
                AttachmentHint.Text = "已取消接收；可稍后在「远端消息…」里点击确认接收。";
                _remaining = Math.Max(_remaining, 8);
                HintText.Text = $"{_remaining} 秒后自动关闭";
                _timer.Start();
                return;
            }
            ConfirmReceiveButton.Visibility = Visibility.Collapsed;
            AttachmentHint.Text = "已接收并保存到：\n" + saved;
            HintText.Text = "已接收 · 点「关 闭」或按 Esc 关闭";
        }
        catch (Exception ex)
        {
            ConfirmReceiveButton.IsEnabled = true;
            AttachmentHint.Text = "接收失败：" + ex.Message;
            HintText.Text = "点「关 闭」或按 Esc 关闭";
        }
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB"
        : bytes >= 1024 ? $"{bytes / 1024.0:0.0} KB" : $"{bytes} B";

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
        catch (Exception ex)
        {
            Log.Warn($"传旨背景模糊失败：{ex.Message}");
        }
    }

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;
    private const uint SRCCOPY = 0x00CC0020;

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hDc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hDc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr destDc, int x, int y, int width, int height,
        IntPtr srcDc, int srcX, int srcY, uint rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hDc);
    private const uint SND_FILENAME = 0x00020000;
    private const uint SND_ASYNC = 0x0001;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_PURGE = 0x0040;
    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool PlaySound(string? sound, IntPtr hmod, uint flags);
}
