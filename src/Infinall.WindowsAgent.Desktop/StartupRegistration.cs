using Microsoft.Win32;

namespace Infinall.WindowsAgent.Desktop;

/// <summary>
/// L'app non deve avviarsi con Windows. Questa classe si limita a rimuovere
/// la voce di avvio automatico lasciata dalle build precedenti.
/// URL MCP e chiave di accesso restano comunque fissi: sono salvati su disco
/// e non dipendono dall'avvio automatico.
/// </summary>
internal static class StartupRegistration
{
    private const string ValueName = "InfinallWindowsAgent";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Disable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is not null)
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch
        {
            // Se una policy blocca il registro l'app continua a funzionare normalmente.
        }
    }
}
