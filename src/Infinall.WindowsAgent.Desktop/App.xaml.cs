using System;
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
        // L'app NON si avvia con Windows. Rimuove l'eventuale voce lasciata dalle build precedenti.
        // URL MCP e chiave restano fissi comunque: sono salvati su disco.
        StartupRegistration.Disable();

        _window = new MainWindow();
        _window.Activate();
    }

    private static void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        DesktopLog.Write("ui", e.Exception);
        e.Handled = true;
    }
}
