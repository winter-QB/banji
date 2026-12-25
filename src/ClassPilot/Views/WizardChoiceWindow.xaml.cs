using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClassPilot.Views;

/// <summary>首次配置向导的轻量选择弹窗：可选 2~3 个互斥选项。</summary>
public partial class WizardChoiceWindow : Window
{
    public int SelectedIndex { get; private set; } = -1;

    public WizardChoiceWindow(string title, string message, params string[] options)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        for (var i = 0; i < options.Length; i++)
        {
            var index = i;
            var isPrimary = i == 0;
            var label = new TextBlock
            {
                Text = options[i],
                Foreground = isPrimary ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x3A, 0x42, 0x50)),
                FontWeight = isPrimary ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var button = new Button
            {
                Content = label,
                Height = 44,
                Margin = new Thickness(0, 0, 0, 9),
                Padding = new Thickness(16, 0, 16, 0),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                FontFamily = (FontFamily)FindResource("Font.Medium"),
                FontSize = 14,
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = isPrimary ? new SolidColorBrush(Color.FromRgb(0x31, 0x7F, 0xFF)) : new SolidColorBrush(Color.FromRgb(0xF1, 0xF4, 0xFA)),
                BorderThickness = new Thickness(0)
            };
            button.Click += (_, _) => { SelectedIndex = index; DialogResult = true; };
            OptionsPanel.Children.Add(button);
        }
    }
}
