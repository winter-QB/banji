using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace Banji.Remote;

public partial class AlertWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };

    public AlertWindow(string sender, string text, bool speak)
    {
        InitializeComponent();
        SenderText.Text = "来自 " + sender;
        BodyText.Text = text;
        _timer.Tick += (_, _) => Close();
        Loaded += (_, _) =>
        {
            _timer.Start();
            if (speak) Speak(text);
        };
        Closed += (_, _) => _timer.Stop();
        MouseDown += (_, _) => Close();
    }

    private static void Speak(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var t = new Thread(() =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (type is null) return;
                var voice = Activator.CreateInstance(type);
                if (voice is null) return;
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
                if (Marshal.IsComObject(voice)) Marshal.FinalReleaseComObject(voice);
            }
            catch { }
        }) { IsBackground = true, Name = "RemoteAlertSpeech" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }
}
