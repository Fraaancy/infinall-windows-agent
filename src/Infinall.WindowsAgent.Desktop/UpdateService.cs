using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Infinall.WindowsAgent.Desktop;

/// <summary>Controlla la release GitHub piu' recente e propone l'installer solo quando serve.</summary>
internal static class UpdateService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/Fraaancy/infinall-windows-agent/releases/latest";
    private const string InstallerSuffix = "Setup-x64.exe";

    public static async Task CheckForUpdatesAsync(Window owner)
    {
        // Lascia prima completare il caricamento della finestra e del relativo XamlRoot.
        await Task.Delay(2500);

        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("InfinallWindowsAgent-Updater/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            using var response = await client.GetAsync(LatestReleaseApi);
            if (!response.IsSuccessStatusCode)
            {
                DesktopLog.Write("update", $"Controllo release non disponibile: HTTP {(int)response.StatusCode}. Se il repository e' privato GitHub non espone le release senza autenticazione.");
                return;
            }

            await using var stream = await response.Content.ReadAsStreamAsync();
            using var json = await JsonDocument.ParseAsync(stream);
            var root = json.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
            if (!TryParseVersion(tag, out var available)) return;

            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            if (available <= current)
            {
                DesktopLog.Write("update", $"Nessun aggiornamento. Installata {current}, disponibile {available}.");
                return;
            }

            string? downloadUrl = null;
            foreach (var asset in root.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? string.Empty;
                if (!name.EndsWith(InstallerSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                downloadUrl = asset.GetProperty("browser_download_url").GetString();
                break;
            }

            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                DesktopLog.Write("update", $"Release {tag} trovata, ma manca l'installer {InstallerSuffix}.");
                return;
            }

            var rootElement = owner.Content as FrameworkElement;
            if (rootElement?.XamlRoot is null) return;

            var dialog = new ContentDialog
            {
                XamlRoot = rootElement.XamlRoot,
                Title = "Aggiornamento disponibile",
                Content = $"E' disponibile Infinall Windows Agent {available}. Vuoi scaricarlo e installarlo ora? Le impostazioni MCP, il link e la chiave resteranno invariati.",
                PrimaryButtonText = "Aggiorna ora",
                CloseButtonText = "Non ora",
                DefaultButton = ContentDialogButton.Primary
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            var installer = Path.Combine(Path.GetTempPath(), $"InfinallWindowsAgent-{available}-Setup-x64.exe");
            DesktopLog.Write("update", $"Scarico {downloadUrl} in {installer}.");
            var bytes = await client.GetByteArrayAsync(downloadUrl);
            await File.WriteAllBytesAsync(installer, bytes);

            // Aspetta due secondi, cosi' la finestra e i processi figli possono chiudersi,
            // poi installa senza richiedere di riscaricare manualmente l'app.
            var command = $"timeout /t 2 /nobreak >nul & \"{installer}\" /SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS";
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                Arguments = "/d /s /c \"" + command.Replace("\"", "\"\"") + "\""
            });

            owner.Close();
        }
        catch (Exception ex)
        {
            // Nessun messaggio fastidioso se manca Internet o GitHub non risponde.
            DesktopLog.Write("update", ex);
        }
    }

    private static bool TryParseVersion(string tag, out Version version)
    {
        var clean = tag.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOf('-');
        if (dash >= 0) clean = clean[..dash];
        return Version.TryParse(clean, out version!);
    }
}
