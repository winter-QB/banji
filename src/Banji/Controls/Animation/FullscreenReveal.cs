using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Banji.Controls.Animation;

/// <summary>v1.10.1：全屏提醒的“预兆式”入场——先淡入背景，再让内容带阻尼上浮。</summary>
public static class FullscreenReveal
{
    public static void Play(Window window, FrameworkElement content, UIElement? backdrop = null,
        UIElement? dim = null)
    {
        try
        {
            if (window.Opacity < 1)
            {
                window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420))
                {
                    EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut }
                });
            }
            if (backdrop is not null)
            {
                backdrop.Opacity = 0;
                backdrop.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(520))
                {
                    EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut }
                });
            }
            if (dim is not null)
            {
                var target = dim.Opacity;
                dim.Opacity = 0;
                dim.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, target, TimeSpan.FromMilliseconds(520))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
            content.Opacity = 0;
            content.RenderTransformOrigin = new Point(0.5, 0.5);
            var scale = new ScaleTransform(0.94, 0.94);
            var translate = new TranslateTransform(0, 26);
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(translate);
            content.RenderTransform = group;
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.9 };
            content.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(460))
            {
                BeginTime = TimeSpan.FromMilliseconds(60), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            var begin = TimeSpan.FromMilliseconds(60);
            var dur = TimeSpan.FromMilliseconds(620);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1, dur) { BeginTime = begin, EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, dur) { BeginTime = begin, EasingFunction = ease });
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(26, 0, dur) { BeginTime = begin, EasingFunction = ease });
        }
        catch
        {
            try { window.Opacity = 1; content.Opacity = 1; } catch { }
        }
    }
}
