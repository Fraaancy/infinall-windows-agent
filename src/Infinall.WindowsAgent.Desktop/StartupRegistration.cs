using System;
using System.IO;
using Microsoft.Win32;

namespace Infinall.WindowsAgent.Desktop;

/// <summary>Registra l'app per l'avvio automatico dopo l'accesso a Windows.</summary>
internal static class StartupRegistration
{
    private const string ValueName = "InfinallWindowsAgent";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Enable()
    {
        try
        {
            var executable = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable)) return;

            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            key?.SetValue(ValueName, $"\"{executable}\"", RegistryValueKind.String);
        }
        catch
        {
            // L'app continua a funzionare anche se una policy aziendale blocca il registro.
        }
    }
}
