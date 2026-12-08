using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Infinall.WindowsAgent.Desktop;

internal sealed record UpdateRelease(Version Version, string Tag, string DownloadUrl, string Notes);
internal sealed record UpdateState(string Stage, int? Percent, string Message, UpdateRelease? Release = null);

/// <summary>Controlla GitHub Releases, scarica l'installer con avanzamento e avvia l'aggiornamento.</summary>
internal static class UpdateService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/Fraaancy/infinall-windows-agent/releases/latest";
    private const string InstallerSuffix = "Setup-x64.exe";
    private static readonly SemaphoreSlim CheckGate = new(1, 1);
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);

    public static event Action<UpdateState>? StateChanged;
    public static UpdateRelease? AvailableRelease { get; private set; }
    public static string InstalledVersion => (Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 1, 0)).ToString(3);

    public static async Task CheckForUpdatesAsync(Window owner)
    {
        await Task.Delay(2500);
        var release = await CheckLatestAsync();
        if (release is null) return;

        var root = owner.Content as FrameworkElement;
        if (root?.XamlRoot is null) return;

        var notes = CleanNotes(release.Notes);
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            Title = "Aggiornamento disponibile",
            Content = $"È disponibile Infinall Windows Agent {release.Version}.\n\n{notes}\n\nLink MCP, chiave e impostazioni resteranno invariati.",
            PrimaryButtonText = "Aggiorna ora",
            CloseButtonText = "Più tardi",
            DefaultButton = ContentDialogButton.Primary
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await DownloadAndInstallAsync(owner, release);
    }

    public static async Task<UpdateRelease?> CheckLatestAsync(bool force = false)
    {
        if (!await CheckGate.WaitAsync(0)) return AvailableRelease;
        try
        {
            StateChanged?.Invoke(new UpdateState("checking", null, "Controllo aggiornamenti..."));
            using var client = CreateClient(TimeSpan.FromSeconds(15));
            using var response = await client.GetAsync(LatestReleaseApi);
            if (!response.IsSuccessStatusCode)
            {
                var message = $"Controllo non riuscito: GitHub ha risposto {(int)response.StatusCode}.";
                StateChanged?.Invoke(new UpdateState("error", null, message));
                DesktopLog.Write("update", message);
                return null;
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = document.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
            if (!TryParseVersion(tag, out var available))
            {
                StateChanged?.Invoke(new UpdateState("error", null, "Versione della release non valida."));
                return null;
            }

            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 1, 0);
            if (!force && available <= current)
            {
                AvailableRelease = null;
                StateChanged?.Invoke(new UpdateState("current", null, $"Versione {InstalledVersion}: sei aggiornato."));
                return null;
            }

            if (available <= current)
            {
                AvailableRelease = null;
                StateChanged?.Invoke(new UpdateState("current", null, $"Versione {InstalledVersion}: sei aggiornato."));
                return null;
            }

            var assets = root.GetProperty("assets").EnumerateArray();
            var asset = assets.FirstOrDefault(a =>
                (a.GetProperty("name").GetString() ?? string.Empty).EndsWith(InstallerSuffix, StringComparison.OrdinalIgnoreCase));
            if (asset.ValueKind == JsonValueKind.Undefined)
            {
                StateChanged?.Invoke(new UpdateState("error", null, $"La release {tag} non contiene l'installer Windows."));
                return null;
            }

            var url = asset.GetProperty("browser_download_url").GetString() ?? string.Empty;
            var notes = root.TryGetProperty("body", out var body) ? body.GetString() ?? string.Empty : string.Empty;
            AvailableRelease = new UpdateRelease(available, tag, url, notes);
            StateChanged?.Invoke(new UpdateState("available", null, $"Versione {available} disponibile.", AvailableRelease));
            DesktopLog.Write("update", $"Aggiornamento disponibile: {available}.");
            return AvailableRelease;
        }
        catch (Exception ex)
        {
            DesktopLog.Write("update", ex);
            StateChanged?.Invoke(new UpdateState("error", null, "Impossibile controllare gli aggiornamenti: " + ex.Message));
            return null;
        }
        finally
        {
            CheckGate.Release();
        }
    }

    public static async Task DownloadAndInstallAvailableAsync(Window owner)
    {
        var release = AvailableRelease ?? await CheckLatestAsync(force: true);
        if (release is not null) await DownloadAndInstallAsync(owner, release);
    }

    private static async Task DownloadAndInstallAsync(Window owner, UpdateRelease release)
    {
        if (!await DownloadGate.WaitAsync(0)) return;
        try
        {
            var installer = Path.Combine(Path.GetTempPath(), $"InfinallWindowsAgent-{release.Version}-Setup-x64.exe");
            using var client = CreateClient(TimeSpan.FromMinutes(10));
            using var response = await client.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength;
            await using var input = await response.Content.ReadAsStreamAsync();
            await using var output = new FileStream(installer, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await input.ReadAsync(buffer)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read));
                received += read;
                var percent = total is > 0 ? (int)Math.Clamp(received * 100 / total.Value, 0, 100) : (int?)null;
                StateChanged?.Invoke(new UpdateState("downloading", percent, percent is null ? "Download aggiornamento..." : $"Download {percent}%", release));
            }
            await output.FlushAsync();

            StateChanged?.Invoke(new UpdateState("installing", 100, "Installazione in corso...", release));
            DesktopLog.Write("update", $"Installer scaricato in {installer}.");

            var command = $"timeout /t 2 /nobreak >nul & \"{installer}\" /SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS";
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                Arguments = "/d /s /c \"" + command.Replace("\"", "\\\"") + "\""
            });
            owner.Close();
        }
        catch (Exception ex)
        {
            DesktopLog.Write("update", ex);
            StateChanged?.Invoke(new UpdateState("error", null, "Aggiornamento non riuscito: " + ex.Message, release));
        }
        finally
        {
            DownloadGate.Release();
        }
    }

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("InfinallWindowsAgent-Updater/2.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static string CleanNotes(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Miglioramenti e correzioni disponibili.";
        var lines = raw.Replace("\r", string.Empty).Split('\n')
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => line.Trim().TrimStart('#').Trim())
            .Take(8);
        var result = string.Join(Environment.NewLine, lines);
        return result.Length > 900 ? result[..900] + "..." : result;
    }

    private static bool TryParseVersion(string tag, out Version version)
    {
        var clean = tag.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOf('-');
        if (dash >= 0) clean = clean[..dash];
        return Version.TryParse(clean, out version!);
    }
}
