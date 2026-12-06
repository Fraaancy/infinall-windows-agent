using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;

namespace Infinall.WindowsAgent.Desktop;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += App_UnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) DesktopLog.Write("crash", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            DesktopLog.Write("task", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // L'app non si avvia con Windows. URL MCP, chiave e configurazione ngrok restano su disco.
        StartupRegistration.Disable();

        // La distribuzione include una versione corrente di ngrok accanto all'EXE.
        // Anteponendo la cartella dell'app al PATH, questa copia ha la precedenza su
        // eventuali versioni vecchie installate da winget o Microsoft Store.
        var currentPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Process) ?? string.Empty;
        var appDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        Environment.SetEnvironmentVariable("PATH", appDirectory + Path.PathSeparator + currentPath, EnvironmentVariableTarget.Process);

        _window = new MainWindow();
        _window.Activate();

        // Il controllo e' silenzioso: compare una finestra solo se esiste davvero una nuova release.
        _ = UpdateService.CheckForUpdatesAsync(_window);
    }

    private static void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        DesktopLog.Write("ui", e.Exception);
        e.Handled = true;
    }
}
