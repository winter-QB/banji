using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace Banji.Controls.Animation;

/// <summary>
/// v1.10.1 动画曲线：参考 iOS / HarmonyOS 的“先加速、后减速”手感。
/// 所有位移/缩放/透明度都从这里取曲线，避免线性“哐一下”。
/// </summary>
public static class Motion
{
    public static double Clamp01(double t) => t <= 0 ? 0 : t >= 1 ? 1 : t;

    /// <summary>平滑惯性：起步慢、中段快、收尾柔（类似 iOS easeInOut）。</summary>
    public static double EaseInOutCubic(double t)
    {
        t = Clamp01(t);
        return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    }

    /// <summary>出现用：快速起步 + 轻微过冲 + 回弹，像系统面板弹出。</summary>
    public static double EaseOutBack(double t, double overshoot = 1.15)
    {
        t = Clamp01(t);
        var c3 = overshoot + 1;
        return 1 + c3 * Math.Pow(t - 1, 3) + overshoot * Math.Pow(t - 1, 2);
    }

    /// <summary>消失用：起步柔、后段加速收走。</summary>
    public static double EaseInCubic(double t)
    {
        t = Clamp01(t);
        return t * t * t;
    }

    public static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>在直线两端之间加入一点垂直弧线，p=0/1 时严格落回起终点。</summary>
    public static Point ArcPoint(Point a, Point b, double p, double arc)
    {
        var x = Lerp(a.X, b.X, p);
        var y = Lerp(a.Y, b.Y, p);
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 0.001 || Math.Abs(arc) < 0.001) return new Point(x, y);
        // 垂直方向单位向量，sin(pi*p) 在两端为 0
        var bulge = Math.Sin(Math.PI * p) * arc;
        return new Point(x + (-dy / len) * bulge, y + (dx / len) * bulge);
    }
}

/// <summary>逐帧窗口矩形动画器：窗口 Left/Top/Width/Height 一起做带弧线的 morph。</summary>
public sealed class WindowRectAnimator
{
    private readonly Window _window;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private Rect _from, _to;
    private double _durationMs;
    private double _arc;
    private bool _easeOutBack;
    private Action? _completed;
    private bool _running;

    public bool IsRunning => _running;
    public event Action? Finished;

    public WindowRectAnimator(Window window)
    {
        _window = window;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        _timer.Tick += (_, _) => Tick();
    }

    public void Cancel()
    {
        _running = false;
        _timer.Stop();
        _clock.Stop();
    }

    public void Start(Rect from, Rect to, double durationMs = 420, double arc = 0, bool easeOutBack = false, Action? completed = null)
    {
        Cancel();
        _from = from;
        _to = to;
        _durationMs = Math.Max(80, durationMs);
        _arc = arc;
        _easeOutBack = easeOutBack;
        _completed = completed;
        _running = true;
        _clock.Restart();
        _timer.Start();
    }

    private void Tick()
    {
        if (!_running) return;
        var t = Math.Clamp(_clock.Elapsed.TotalMilliseconds / _durationMs, 0, 1);
        var p = _easeOutBack ? Motion.EaseOutBack(t, 1.0) : Motion.EaseInOutCubic(t);
        // 过冲只给位置/尺寸一点点弹性，不能飞出终点太多
        var w = Motion.Lerp(_from.Width, _to.Width, Math.Clamp(p, 0, 1.02));
        var h = Motion.Lerp(_from.Height, _to.Height, Math.Clamp(p, 0, 1.02));
        var c = Motion.ArcPoint(new Point(_from.Left + _from.Width / 2, _from.Top + _from.Height / 2),
            new Point(_to.Left + _to.Width / 2, _to.Top + _to.Height / 2), Motion.Clamp01(p), _arc);
        try
        {
            _window.Width = Math.Max(1, w);
            _window.Height = Math.Max(1, h);
            _window.Left = Math.Round(c.X - w / 2);
            _window.Top = Math.Round(c.Y - h / 2);
        }
        catch { /* window closing */ }
        if (t >= 1)
        {
            _running = false;
            _timer.Stop();
            _clock.Stop();
            try
            {
                _window.Width = Math.Max(1, _to.Width);
                _window.Height = Math.Max(1, _to.Height);
                _window.Left = Math.Round(_to.Left);
                _window.Top = Math.Round(_to.Top);
            }
            catch { }
            var cb = _completed ?? Finished;
            _completed = null;
            cb?.Invoke();
        }
    }
}
