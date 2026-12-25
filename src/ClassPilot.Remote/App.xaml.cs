using System.Windows;
namespace ClassPilot.Remote;
public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var startMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        var main = new MainWindow();
        MainWindow = main;
        main.Begin(startMinimized);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (MainWindow is MainWindow main) main.PrepareForSessionEnd();
        base.OnSessionEnding(e);
    }
}
