using System;
using System.IO;
using System.Text;

namespace Infinall.WindowsAgent.Desktop;

/// <summary>
/// Registro su file di tutto l'avvio: serve a capire perche' agente o tunnel non partono.
/// Percorso: %LOCALAPPDATA%\InfinallWindowsAgent\desktop.log
/// </summary>
internal static class DesktopLog
{
    private static readonly object Gate = new();
    private const long MaxBytes = 1_000_000;

    public static string Path => System.IO.Path.Combine(DesktopSettings.SettingsDirectory, "desktop.log");

    public static void Write(string scope, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DesktopSettings.SettingsDirectory);

                var file = new FileInfo(Path);
                if (file.Exists && file.Length > MaxBytes)
                    File.WriteAllText(Path, string.Empty, Encoding.UTF8);

                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{scope}] {message}{Environment.NewLine}";
                File.AppendAllText(Path, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Il registro non deve mai bloccare l'app.
        }
    }

    public static void Write(string scope, Exception exception)
    {
        Write(scope, $"ECCEZIONE {exception.GetType().Name}: {exception.Message}");
        for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
            Write(scope, $"  causa: {inner.GetType().Name}: {inner.Message}");
        if (!string.IsNullOrWhiteSpace(exception.StackTrace))
            Write(scope, "  stack: " + exception.StackTrace.Replace(Environment.NewLine, " | "));
    }

    public static void Section(string title)
    {
        Write("app", new string('-', 12) + " " + title + " " + new string('-', 12));
    }
}
