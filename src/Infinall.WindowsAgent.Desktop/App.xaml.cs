using Microsoft.UI.Xaml;

namespace Infinall.WindowsAgent.Desktop;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += App_UnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Il percorso viene aggiornato a ogni avvio, utile anche quando l'utente sostituisce la build.
        StartupRegistration.Enable();

        _window = new MainWindow();
        _window.Activate();
    }

    private static void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        e.Handled = true;
    }
}
