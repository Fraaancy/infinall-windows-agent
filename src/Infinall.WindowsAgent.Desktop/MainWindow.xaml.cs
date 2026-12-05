using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;

namespace Infinall.WindowsAgent.Desktop;

public partial class MainWindow : Window
{
    private static readonly Regex TunnelUrlPattern = new(@"https://[a-z0-9-]+\.trycloudflare\.com", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly DesktopSettings _settings = DesktopSettings.LoadOrCreate();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private Process? _agentProcess;
    private Process? _tunnelProcess;
    private string? _mcpUrl;
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        AddressBox.Text = _settings.PortalUrl;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await InfinallWeb.EnsureCoreWebView2Async();
            await PanelWeb.EnsureCoreWebView2Async();

            ConfigureBrowser(InfinallWeb.CoreWebView2);
            ConfigureBrowser(PanelWeb.CoreWebView2);

            InfinallWeb.Source = new Uri(_settings.PortalUrl);

            var agentReady = await EnsureAgentAsync();
            if (agentReady)
            {
                AgentStatus.Text = $"Agente: attivo • workspace {_settings.Workspace}";
                PanelWeb.Source = new Uri($"http://127.0.0.1:{_settings.PanelPort}/");
            }
            else
            {
                AgentStatus.Text = "Agente: avvio non riuscito. Controlla che .NET 8 sia installato.";
            }
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(
                "WebView2 Runtime non e' installato. Su Windows 11 di norma e' gia' presente; aggiorna Microsoft Edge WebView2 Runtime e riapri l'app.",
                "Componente WebView2 mancante",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch (Exception ex)
        {
            AgentStatus.Text = "Errore: " + ex.Message;
        }
    }

    private static void ConfigureBrowser(CoreWebView2 webView)
    {
        webView.Settings.AreDevToolsEnabled = true;
        webView.Settings.AreDefaultContextMenusEnabled = true;
        webView.Settings.IsStatusBarEnabled = false;
    }

    private async Task<bool> EnsureAgentAsync()
    {
        if (await IsAgentHealthyAsync()) return true;

        var startInfo = CreateAgentStartInfo();
        if (startInfo is null)
        {
            AgentStatus.Text = "Agente non trovato. Esegui scripts\\publish-windows.ps1 oppure avvia dal repository.";
            return false;
        }

        startInfo.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{_settings.McpPort};http://127.0.0.1:{_settings.PanelPort}";
        startInfo.Environment["Agent__Workspace"] = _settings.Workspace;
        startInfo.Environment["Agent__AccessToken"] = _settings.AccessToken;
        startInfo.Environment["Agent__McpPort"] = _settings.McpPort.ToString();
        startInfo.Environment["Agent__PanelPort"] = _settings.PanelPort.ToString();
        startInfo.Environment["Agent__RequireApproval"] = "true";

        _agentProcess = Process.Start(startInfo);
        if (_agentProcess is null) return false;

        for (var attempt = 0; attempt < 40; attempt++)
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

        var developmentProject = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "Infinall.WindowsAgent", "Infinall.WindowsAgent.csproj"));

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

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (InfinallWeb.CanGoBack) InfinallWeb.GoBack();
    }

    private void Reload_Click(object sender, RoutedEventArgs e) => InfinallWeb.Reload();

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        Navigate(AddressBox.Text);
    }

    private void Navigate(string raw)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            MessageBox.Show("Inserisci un indirizzo http o https valido.", "Indirizzo non valido");
            return;
        }

        _settings.PortalUrl = uri.ToString();
        _settings.Save();
        InfinallWeb.Source = uri;
    }

    private void InfinallWeb_NavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (InfinallWeb.Source is not null) AddressBox.Text = InfinallWeb.Source.ToString();
    }

    private void OpenBrowser_Click(object sender, RoutedEventArgs e)
    {
        var address = InfinallWeb.Source?.ToString() ?? _settings.PortalUrl;
        Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
    }

    private void CopyToken_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_settings.AccessToken);
        AgentStatus.Text = "Token copiato. Incollalo nel campo Access token del connettore MCP.";
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (_mcpUrl is null) return;
        Clipboard.SetText(_mcpUrl);
        TunnelStatus.Text = "URL MCP copiato: " + _mcpUrl;
    }

    private void TunnelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_tunnelProcess is { HasExited: false })
        {
            StopProcess(_tunnelProcess);
            _tunnelProcess = null;
            _mcpUrl = null;
            TunnelButton.Content = "Avvia tunnel";
            TunnelStatus.Text = "Tunnel: spento";
            CopyUrlButton.IsEnabled = false;
            return;
        }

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
            _tunnelProcess.Exited += (_, _) => Dispatcher.Invoke(() =>
            {
                if (_closing) return;
                TunnelButton.Content = "Avvia tunnel";
                TunnelStatus.Text = "Tunnel: terminato";
                CopyUrlButton.IsEnabled = false;
            });

            _tunnelProcess.Start();
            _tunnelProcess.BeginOutputReadLine();
            _tunnelProcess.BeginErrorReadLine();
            TunnelButton.Content = "Ferma tunnel";
            TunnelStatus.Text = "Tunnel: connessione in corso...";
        }
        catch (Win32Exception)
        {
            MessageBox.Show(
                "cloudflared non e' installato. Apri PowerShell e usa:\n\nwinget install --id Cloudflare.cloudflared -e\n\nPoi riapri l'app.",
                "Tunnel non disponibile",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    private void TunnelOutput(object sender, DataReceivedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Data)) return;
        var match = TunnelUrlPattern.Match(e.Data);
        if (!match.Success) return;

        Dispatcher.Invoke(() =>
        {
            _mcpUrl = match.Value.TrimEnd('/') + "/mcp";
            TunnelStatus.Text = "Tunnel attivo: " + _mcpUrl;
            CopyUrlButton.IsEnabled = true;
        });
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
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
            // La chiusura dell'app non deve restare bloccata se un processo e' gia' terminato.
        }
    }
}
