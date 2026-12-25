using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Views;

/// <summary>v1.9.5：自愿捐赠页。不在启动时弹窗，不设付费墙；收款码可由作者随包内置或放到数据目录覆盖。</summary>
public partial class DonateWindow : Window
{
    private static string DonateDir => Path.Combine(AppPaths.Root, "donate");

    private static readonly string[] Phrases =
    {
        "给CP作者和大肥鱼喂一盆白米饭吧，求求了！！TAT",
        "真心感谢你支持ClassPilot呀！！",
        "我去了这波你要是捐赠了我直接感谢你全家好吧！",
        "钱来！钱来！钱来！钱来！钱来！钱来！钱来！",
        "伟大的开源精神、伟大的共产主义万岁！！"
    };

    public DonateWindow()
    {
        InitializeComponent();
        try
        {
            Directory.CreateDirectory(DonateDir);
            PhraseText.Text = Phrases[Random.Shared.Next(Phrases.Length)];
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            LoadQr("wechat", WeChatQr, WeChatMissing, used);
            LoadQr("alipay", AlipayQr, AlipayMissing, used);
            LoadMemes(used);
            var message = Path.Combine(DonateDir, "message.txt");
            if (File.Exists(message))
            {
                var text = File.ReadAllText(message).Trim();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    MessageText.Text = text;
                    MessageText.Visibility = Visibility.Visible;
                }
            }
            MissingHint.Visibility = WeChatQr.Visibility == Visibility.Visible || AlipayQr.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        catch (Exception ex)
        {
            Log.Warn($"加载捐赠页失败：{ex.Message}");
        }
    }

    private static void LoadQr(string name, Image image, TextBlock missing, HashSet<string> used)
    {
        var aliases = name == "wechat"
            ? new[] { "wechat", "weixin", "wepay", "微信" }
            : new[] { "alipay", "zhifubao", "支付宝" };
        foreach (var dir in ImageDirs())
        {
            if (!Directory.Exists(dir)) continue;
            var candidates = Directory.EnumerateFiles(dir)
                .Where(p => IsImage(p))
                .Where(p => aliases.Any(a => Path.GetFileName(p).Contains(a, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(p => Path.GetFileName(p).StartsWith(name, StringComparison.OrdinalIgnoreCase))
                .ThenBy(p => p)
                .ToArray();
            foreach (var path in candidates)
            {
                if (TryLoadImage(path, image))
                {
                    missing.Visibility = Visibility.Collapsed;
                    used.Add(path);
                    return;
                }
            }
        }
        image.Visibility = Visibility.Collapsed;
        missing.Visibility = Visibility.Visible;
    }

    private void LoadMemes(HashSet<string> used)
    {
        var paths = ImageDirs()
            .Where(Directory.Exists)
            .SelectMany(dir => Directory.EnumerateFiles(dir).Where(IsImage))
            .Where(p => !used.Contains(p))
            .OrderBy(p => p)
            .Take(2)
            .ToArray();
        var images = new[] { Meme1, Meme2 };
        var loaded = 0;
        foreach (var path in paths)
        {
            if (loaded >= 2) break;
            if (TryLoadImage(path, images[loaded])) loaded++;
        }
        MemePanel.Visibility = loaded > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (loaded < 1) return;
        if (loaded < 2) Meme2.Visibility = Visibility.Collapsed;
    }

    private static IEnumerable<string> ImageDirs()
    {
        yield return DonateDir;
        yield return Path.Combine(AppPaths.AppBaseDir, "Assets", "Donate");
    }

    private static bool IsImage(string path) =>
        path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);

    private static bool TryLoadImage(string path, Image image)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            image.Source = bitmap;
            image.Visibility = Visibility.Visible;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(DonateDir);
            Process.Start(new ProcessStartInfo { FileName = DonateDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打开失败：{ex.Message}\n\n目录：{DonateDir}", "支持 ClassPilot",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
