using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using WinRT.Interop;

namespace Infinall.WindowsAgent.Desktop;

public sealed partial class MainWindow : Window
{
    private static readonly Regex TunnelUrlPattern = new(@"https://[a-z0-9-]+\.trycloudflare\.com", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Uri PortalUri = new(DesktopSettings.InfinallAppUrl);

    private readonly DesktopSettings _settings = DesktopSettings.LoadOrCreate();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private readonly AppWindow _appWindow;
    private Process? _agentProcess;
    private Process? _tunnelProcess;
    private string? _mcpUrl;
    private bool _closing;
    private bool _installPromptShown;

    public MainWindow()
    {
        InitializeComponent();

        Title = "Infinall Windows Agent";
        SystemBackdrop = new MicaBackdrop();

        var windowHandle = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(windowHandle);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        ConfigureWindow();

        Activated += Window_Activated;
        Closed += Window_Closed;
    }

    private void ConfigureWindow()
    {
        _appWindow.Resize(new SizeInt32(1500, 920));
        _appWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "infinall-mark.ico"));
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragRegion);

        var titleBar = _appWindow.TitleBar;
        titleBar.ButtonForegroundColor = Colors.White;
        titleBar.ButtonInactiveForegroundColor = ColorHelper.FromArgb(255, 150, 150, 155);
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonHoverBackgroundColor = ColorHelper.FromArgb(255, 53, 53, 57);
        titleBar.ButtonPressedBackgroundColor = ColorHelper.FromArgb(255, 65, 65, 70);
    }

    private void Window_Activated(object sender, WindowActivatedEventArgs args)
    {
        Activated -= Window_Activated;
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            await InfinallWeb.EnsureCoreWebView2Async();
            ConfigureBrowser(InfinallWeb.CoreWebView2);
            InfinallWeb.Source = PortalUri;

            var agentReady = await EnsureAgentAsync();
            if (!agentReady)
            {
                SetAgentState("Avvio non riuscito", false);
                await ShowMessageAsync("Agente non disponibile", "Il componente MCP non è stato trovato o non si è avviato. Scarica il pacchetto completo prodotto da GitHub Actions.");
                return;
            }

            SetAgentState("Attivo · automatico", true);
            await StartTunnelAutomaticallyAsync();
        }
        catch (Exception ex) when (IsWebView2RuntimeUnavailable(ex))
        {
            SetAgentState("WebView2 non disponibile", false);
            await ShowMessageAsync("Componente WebView2 mancante", "Installa o aggiorna Microsoft Edge WebView2 Runtime, quindi riapri l'app.");
        }
        catch (Exception ex)
        {
            SetAgentState("Errore di avvio", false);
            await ShowMessageAsync("Errore", ex.Message);
        }
    }

    private static bool IsWebView2RuntimeUnavailable(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            const int ClassNotRegistered = unchecked((int)0x80040154);
            if (current.HResult == ClassNotRegistered) return true;

            if (current.Message.Contains("WebView2", StringComparison.OrdinalIgnoreCase) &&
                (current.Message.Contains("runtime", StringComparison.OrdinalIgnoreCase) ||
                 current.Message.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                 current.Message.Contains("non trovato", StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        return false;
    }

    private static void ConfigureBrowser(CoreWebView2 webView)
    {
        webView.Settings.AreDevToolsEnabled = false;
        webView.Settings.AreDefaultContextMenusEnabled = false;
        webView.Settings.IsStatusBarEnabled = false;
    }

    private async Task<bool> EnsureAgentAsync()
    {
        if (await IsAgentHealthyAsync()) return true;

        var startInfo = CreateAgentStartInfo();
        if (startInfo is null) return false;

        startInfo.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{_settings.McpPort};http://127.0.0.1:{_settings.PanelPort}";
        startInfo.Environment["Agent__Workspace"] = _settings.Workspace;
        startInfo.Environment["Agent__AccessToken"] = _settings.AccessToken;
        startInfo.Environment["Agent__McpPort"] = _settings.McpPort.ToString();
        startInfo.Environment["Agent__PanelPort"] = _settings.PanelPort.ToString();
        startInfo.Environment["Agent__RequireApproval"] = "false";

        _agentProcess = Process.Start(startInfo);
        if (_agentProcess is null) return false;

        for (var attempt = 0; attempt < 48; attempt++)
        {
            await Task.Delay(250);
            if (await IsAgentHealthyAsync()) return true;
            if (_agentProcess.HasExited) return false;
        }

        return false;
    }

    private ProcessStartInfo? CreateAgentStartInfo()
    {
        var packagedAgent = Path.Combine(AppContext.BaseDirectory, "agent", "Infinall.WindowsAgent.exe");
        if (File.Exists(packagedAgent))
        {
            return new ProcessStartInfo
            {
                FileName = packagedAgent,
                WorkingDirectory = Path.GetDirectoryName(packagedAgent)!,
                UseShellExecute = false,
                CreateNoWindow = true
            };
        }

        var developmentProject = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Infinall.WindowsAgent", "Infinall.WindowsAgent.csproj"));
        if (!File.Exists(developmentProject)) return null;

        var info = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = Path.GetDirectoryName(developmentProject)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        info.ArgumentList.Add("run");
        info.ArgumentList.Add("--project");
        info.ArgumentList.Add(developmentProject);
        info.ArgumentList.Add("--no-launch-profile");
        return info;
    }

    private async Task<bool> IsAgentHealthyAsync()
    {
        try
        {
            using var response = await _http.GetAsync($"http://127.0.0.1:{_settings.McpPort}/health");
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException) { return false; }
        catch (TaskCanceledException) { return false; }
    }

    private void Home_Click(object sender, RoutedEventArgs e) => InfinallWeb.Source = PortalUri;

    private async void Workspace_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(_settings.Workspace);
            await Windows.System.Launcher.LaunchFolderAsync(folder);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Workspace non disponibile", ex.Message);
        }
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(DesktopSettings.SettingsDirectory);
            await Windows.System.Launcher.LaunchFolderAsync(folder);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Impostazioni non disponibili", ex.Message);
        }
    }

    private void Reload_Click(object sender, RoutedEventArgs e) => InfinallWeb.Reload();

    private void InfinallWeb_NavigationStarting(WebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (IsAllowedPortalUri(args.Uri)) return;
        args.Cancel = true;
    }

    private static bool IsAllowedPortalUri(string? raw)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme == Uri.UriSchemeHttps &&
               (uri.Host.Equals("app.infinall.ai", StringComparison.OrdinalIgnoreCase) ||
                uri.Host.EndsWith(".app.infinall.ai", StringComparison.OrdinalIgnoreCase));
    }

    private void CopyToken_Click(object sender, RoutedEventArgs e)
    {
        CopyText(_settings.AccessToken);
        AgentStatus.Text = "Token copiato";
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (_mcpUrl is null) return;
        CopyText(_mcpUrl);
        TunnelStatus.Text = "URL MCP copiato";
    }

    private async Task StartTunnelAutomaticallyAsync()
    {
        if (_tunnelProcess is { HasExited: false }) return;

        try
        {
            var info = new ProcessStartInfo
            {
                FileName = "cloudflared",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            info.ArgumentList.Add("tunnel");
            info.ArgumentList.Add("--url");
            info.ArgumentList.Add($"http://127.0.0.1:{_settings.McpPort}");

            _tunnelProcess = new Process { StartInfo = info, EnableRaisingEvents = true };
            _tunnelProcess.OutputDataReceived += TunnelOutput;
            _tunnelProcess.ErrorDataReceived += TunnelOutput;
            _tunnelProcess.Exited += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_closing) return;
                _mcpUrl = null;
                TunnelStatus.Text = "Tunnel terminato";
                CopyUrlButton.IsEnabled = false;
            });

            _tunnelProcess.Start();
            _tunnelProcess.BeginOutputReadLine();
            _tunnelProcess.BeginErrorReadLine();
            TunnelStatus.Text = "Connessione automatica...";
        }
        catch (Win32Exception)
        {
            TunnelStatus.Text = "cloudflared assente";
            await PromptCloudflaredInstallAsync();
        }
    }

    private async Task PromptCloudflaredInstallAsync()
    {
        if (_installPromptShown) return;
        _installPromptShown = true;

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = "Cloudflare Tunnel richiesto",
            Content = "Per collegare automaticamente Infinall al tuo PC manca cloudflared. Vuoi installarlo ora con Windows Package Manager? Windows potrebbe chiedere una conferma.",
            PrimaryButtonText = "Installa",
            CloseButtonText = "Non ora",
            DefaultButton = ContentDialogButton.Primary
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        try
        {
            var install = Process.Start(new ProcessStartInfo
            {
                FileName = "winget",
                Arguments = "install --id Cloudflare.cloudflared -e --accept-package-agreements --accept-source-agreements",
                UseShellExecute = true
            });

            if (install is not null) await install.WaitForExitAsync();
            _installPromptShown = false;
            await StartTunnelAutomaticallyAsync();
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Installazione non riuscita", $"Installa cloudflared dal Terminale con:\nwinget install --id Cloudflare.cloudflared -e\n\n{ex.Message}");
        }
    }

    private void TunnelOutput(object sender, DataReceivedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Data)) return;
        var match = TunnelUrlPattern.Match(e.Data);
        if (!match.Success) return;

        DispatcherQueue.TryEnqueue(() =>
        {
            _mcpUrl = match.Value.TrimEnd('/') + "/mcp";
            TunnelStatus.Text = "Tunnel attivo";
            CopyUrlButton.IsEnabled = true;
        });
    }

    private void SetAgentState(string message, bool healthy)
    {
        AgentStatus.Text = message;
        AgentDot.Fill = new SolidColorBrush(healthy ? ColorHelper.FromArgb(255, 76, 195, 138) : ColorHelper.FromArgb(255, 232, 93, 77));
    }

    private static void CopyText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = title,
            Content = message,
            CloseButtonText = "OK"
        };
        await dialog.ShowAsync();
    }

    private void Window_Closed(object sender, WindowEventArgs args)
    {
        _closing = true;
        StopProcess(_tunnelProcess);
        StopProcess(_agentProcess);
        _http.Dispose();
    }

    private static void StopProcess(Process? process)
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // Il processo può essere già terminato.
        }
    }
}
