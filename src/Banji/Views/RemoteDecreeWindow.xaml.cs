using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Banji.Core.Infrastructure;

namespace Banji.Views;

/// <summary>v1.8.0 手机「传旨」：全屏霸屏显示一条消息，按指定时长自动关闭（样式类似计时器超时）。</summary>
public partial class RemoteDecreeWindow : Window
{
    private readonly DispatcherTimer _timer;
    private int _remaining;

    public RemoteDecreeWindow(string message, int seconds)
    {
        InitializeComponent();
        MessageText.Text = message;
        _remaining = Math.Clamp(seconds, 1, 300);
        HintText.Text = $"{_remaining} 秒后自动关闭";
        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            _remaining--;
            if (_remaining <= 0) { Close(); return; }
            HintText.Text = $"{_remaining} 秒后自动关闭";
        };
        Loaded += OnLoaded;
        Closed += (_, _) => _timer.Stop();
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Enter or Key.Space)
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
        CaptureBlurredBackdrop();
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
}
