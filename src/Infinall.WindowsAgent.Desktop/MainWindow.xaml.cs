using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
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
    private static readonly Uri PortalUri = new(DesktopSettings.InfinallAppUrl);
    private const string AgentProcessName = "Infinall.WindowsAgent";

    private enum TunnelOutcome
    {
        Online,
        FlagRejected,
        Failed
    }

    private readonly DesktopSettings _settings = DesktopSettings.LoadOrCreate();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly AppWindow _appWindow;
    private readonly Queue<string> _agentOutput = new();
    private readonly Queue<string> _tunnelOutput = new();

    private Process? _agentProcess;
    private Process? _tunnelProcess;
    private string _agentStatus = "Avvio...";
    private string _tunnelStatus = "In attesa dell'agente...";
    private string? _lastError;
    private bool _closing;
    private CancellationTokenSource? _tunnelMonitorCts;
    private int _publicHealthFailures;
    private bool _tunnelConnected;
    private bool _tunnelConnecting;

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

    /// <summary>L'URL MCP è noto appena il dominio è salvato: non dipende dallo stato del tunnel.</summary>
    private string? McpUrl => string.IsNullOrWhiteSpace(_settings.NormalizedNgrokDomain)
        ? null
        : $"https://{_settings.NormalizedNgrokDomain}/mcp";

    private void ConfigureWindow()
    {
        _appWindow.Resize(new SizeInt32(1500, 920));

        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "infinall-mark.ico");
        if (File.Exists(icon)) _appWindow.SetIcon(icon);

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
        DesktopLog.Section("Avvio app");
        DesktopLog.Write("app", $"Cartella app: {AppContext.BaseDirectory}");
        _ = InitializeWebAsync();
        _ = StartServicesAsync();
    }

    // ---------------------------------------------------------------- Sito

    private async Task InitializeWebAsync()
    {
        try
        {
            await InfinallWeb.EnsureCoreWebView2Async();
            ConfigureBrowser(InfinallWeb.CoreWebView2);
            InfinallWeb.Source = PortalUri;
            DesktopLog.Write("web", "WebView2 pronto, carico app.infinall.ai");
        }
        catch (Exception ex) when (IsWebView2RuntimeUnavailable(ex))
        {
            DesktopLog.Write("web", ex);
            await ShowMessageAsync("Componente WebView2 mancante", "Installa o aggiorna Microsoft Edge WebView2 Runtime, quindi riapri l'app.");
        }
        catch (Exception ex)
        {
            DesktopLog.Write("web", ex);
            await ShowMessageAsync("Errore nel caricamento di Infinall", ex.Message);
        }
    }

    // ---------------------------------------------------------------- Agente + tunnel

    private async Task StartServicesAsync()
    {
        if (!await _startGate.WaitAsync(0)) return;
        try
        {
            _lastError = null;

            SetAgentState("Avvio...");
            SetTunnelState("Connessione in corso...", false, transient: true);
            var agentError = await StartAgentAsync();
            if (agentError is not null)
            {
                Fail("agent", "Agente locale non avviato", agentError);
                SetAgentState("Errore: " + agentError);
                SetTunnelState("Non avviato: l'agente locale non è attivo", false);
                return;
            }

            SetAgentState($"Attivo · porta {_settings.McpPort}");
            await EnsureNgrokAndStartTunnelAsync();
        }
        catch (Exception ex)
        {
            DesktopLog.Write("start", ex);
            Fail("start", "Errore di avvio", ex.Message);
            SetAgentState("Errore di avvio: " + ex.Message);
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>
    /// Riconnessione leggera: se l'agente locale risponde ancora riavvia solo il tunnel,
    /// così non interrompe le operazioni in corso. Riavvia l'agente solo se è caduto.
    /// </summary>
    private async Task ReconnectAsync()
    {
        if (!await _startGate.WaitAsync(0)) return;
        try
        {
            if (!await IsAgentHealthyAsync().ConfigureAwait(false))
            {
                SetAgentState("Riavvio...");
                var agentError = await StartAgentAsync().ConfigureAwait(false);
                if (agentError is not null)
                {
                    Fail("agent", "Agente locale non riavviato", agentError);
                    SetAgentState("Errore: " + agentError);
                    SetTunnelState("Non avviato: l'agente locale non è attivo", false);
                    return;
                }
            }

            SetAgentState($"Attivo \u00B7 porta {_settings.McpPort}");
            await EnsureNgrokAndStartTunnelAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DesktopLog.Write("reconnect", ex);
            _lastError = ex.Message;
        }
        finally
        {
            _startGate.Release();
        }
    }

    private async Task<string?> StartAgentAsync()
    {
        // Un agente rimasto aperto da una sessione precedente può avere un token vecchio: lo chiudo sempre.
        KillProcessesByName(AgentProcessName, "agent");
        await Task.Delay(400);

        if (!IsPortFree(_settings.McpPort))
            return $"la porta {_settings.McpPort} è occupata da un altro programma. Chiudilo oppure riavvia il PC.";
        if (!IsPortFree(_settings.PanelPort))
            return $"la porta {_settings.PanelPort} è occupata da un altro programma. Chiudilo oppure riavvia il PC.";

        var startInfo = CreateAgentStartInfo(out var lookedAt);
        if (startInfo is null)
        {
            DesktopLog.Write("agent", $"Eseguibile agente non trovato. Cercato in: {lookedAt}");
            return "non trovo la cartella 'agent' accanto all'app. Estrai TUTTO lo ZIP in una cartella (non aprire l'exe da dentro lo ZIP) e non spostare la cartella 'agent'.";
        }

        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{_settings.McpPort};http://127.0.0.1:{_settings.PanelPort}";
        startInfo.Environment["URLS"] = startInfo.Environment["ASPNETCORE_URLS"];
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        startInfo.Environment["Agent__Workspace"] = _settings.Workspace;
        startInfo.Environment["Agent__AccessToken"] = _settings.AccessToken;
        startInfo.Environment["Agent__McpPort"] = _settings.McpPort.ToString();
        startInfo.Environment["Agent__PanelPort"] = _settings.PanelPort.ToString();
        startInfo.Environment["Agent__RequireApproval"] = "false";
        startInfo.Environment["Agent__UnrestrictedFileSystem"] = "true";
        startInfo.Environment["Agent__AllowAnyExecutable"] = "true";

        DesktopLog.Write("agent", $"Avvio: {startInfo.FileName}");

        try
        {
            _agentProcess = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            _agentProcess.OutputDataReceived += (_, e) => Capture(_agentOutput, "agent", e.Data);
            _agentProcess.ErrorDataReceived += (_, e) => Capture(_agentOutput, "agent!", e.Data);
            _agentProcess.Exited += (_, _) =>
            {
                var code = SafeExitCode(_agentProcess);
                DesktopLog.Write("agent", $"Processo agente terminato (codice {code}).");
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_closing) return;
                    SetAgentState($"Terminato (codice {code}) · premi Riprova");
                    SetTunnelState("Offline: l'agente locale si è chiuso", false);
                });
            };

            _agentProcess.Start();
            _agentProcess.BeginOutputReadLine();
            _agentProcess.BeginErrorReadLine();
        }
        catch (Win32Exception ex)
        {
            DesktopLog.Write("agent", ex);
            return "Windows ha impedito l'avvio dell'agente (" + ex.Message + "). Controlla che l'antivirus non lo blocchi.";
        }

        for (var attempt = 0; attempt < 60; attempt++)
        {
            await Task.Delay(250);
            if (await IsAgentHealthyAsync())
            {
                DesktopLog.Write("agent", "Agente attivo e raggiungibile su /health.");
                return null;
            }

            if (_agentProcess.HasExited)
            {
                var tail = LastLines(_agentOutput, 4);
                return $"l'agente si è chiuso subito (codice {SafeExitCode(_agentProcess)}). {tail}".Trim();
            }
        }

        return "l'agente non risponde dopo 15 secondi. " + LastLines(_agentOutput, 4);
    }

    private ProcessStartInfo? CreateAgentStartInfo(out string lookedAt)
    {
        var packagedAgent = Path.Combine(AppContext.BaseDirectory, "agent", AgentProcessName + ".exe");
        lookedAt = packagedAgent;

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

        var developmentProject = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Infinall.WindowsAgent", "Infinall.WindowsAgent.csproj"));
        lookedAt += "; " + developmentProject;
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

    private async Task EnsureNgrokAndStartTunnelAsync()
    {
        var ngrok = FindNgrok();
        if (ngrok is null)
        {
            SetTunnelState("ngrok non installato", false);
            ngrok = await PromptNgrokInstallAsync();
            if (ngrok is null)
            {
                SetTunnelState("ngrok non installato · premi Riprova dopo averlo installato", false);
                return;
            }
        }

        DesktopLog.Write("tunnel", $"ngrok trovato: {ngrok} (versione: {await ReadNgrokVersionAsync(ngrok)})");

        if (!_settings.NgrokConfigured)
        {
            SetTunnelState("Configurazione ngrok richiesta", false);
            var configured = await ShowNgrokSetupDialogAsync();
            if (!configured)
            {
                SetTunnelState("ngrok non configurato · apri Connessione MCP → Configura ngrok", false);
                return;
            }
        }

        await AuthenticateNgrokAsync(ngrok);
        await StartNgrokTunnelAsync(ngrok);
    }

    private async Task<string?> PromptNgrokInstallAsync()
    {
        var install = await ShowDialogAsync(new ContentDialog
        {
            Title = "ngrok richiesto",
            Content = "Per il link fisso l'app usa ngrok. Vuoi installarlo ora con Windows Package Manager?",
            PrimaryButtonText = "Installa",
            CloseButtonText = "Non ora",
            DefaultButton = ContentDialogButton.Primary
        });

        if (install != ContentDialogResult.Primary) return null;

        SetTunnelState("Installazione ngrok in corso...", false);
        var output = await RunWingetAsync("install");
        DesktopLog.Write("tunnel", "winget install ngrok: " + Shorten(output, 600));

        var ngrok = FindNgrok();
        if (ngrok is null)
            await ShowMessageAsync("Installazione non riuscita", "Installa ngrok da https://ngrok.com/download e poi apri Connessione MCP → Riprova.");
        return ngrok;
    }

    private static async Task<string> RunWingetAsync(string verb)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = "winget",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in new[] { verb, "--id", "Ngrok.Ngrok", "-e", "--accept-package-agreements", "--accept-source-agreements", "--silent" })
                info.ArgumentList.Add(arg);

            using var proc = Process.Start(info);
            if (proc is null) return "winget non disponibile.";

            var stdout = await proc.StandardOutput.ReadToEndAsync();
            var stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return $"codice {proc.ExitCode}: {stdout} {stderr}";
        }
        catch (Exception ex)
        {
            DesktopLog.Write("tunnel", ex);
            return ex.Message;
        }
    }

    private static async Task<string> ReadNgrokVersionAsync(string ngrok)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = ngrok,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            info.ArgumentList.Add("version");

            using var proc = Process.Start(info);
            if (proc is null) return "sconosciuta";
            var stdout = await proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return Shorten(stdout, 80);
        }
        catch { return "sconosciuta"; }
    }

    private async Task<bool> ShowNgrokSetupDialogAsync()
    {
        var setupDlg = new NgrokSetupDialog();

        while (true)
        {
            var result = await ShowDialogAsync(setupDlg);
            if (result != ContentDialogResult.Primary) return false;
            if (!setupDlg.Validate()) continue;

            _settings.NgrokAuthToken = setupDlg.AuthToken;
            _settings.NgrokDomain = setupDlg.Domain;
            _settings.Save();
            return true;
        }
    }

    private async Task AuthenticateNgrokAsync(string ngrok)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = ngrok,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            info.ArgumentList.Add("config");
            info.ArgumentList.Add("add-authtoken");
            info.ArgumentList.Add(_settings.NgrokAuthToken);

            using var proc = Process.Start(info);
            if (proc is null) return;
            var stdout = await proc.StandardOutput.ReadToEndAsync();
            var stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            DesktopLog.Write("tunnel", $"ngrok config add-authtoken → codice {proc.ExitCode} {Shorten(stdout + " " + stderr, 300)}");
        }
        catch (Exception ex)
        {
            DesktopLog.Write("tunnel", ex);
        }
    }

    /// <summary>
    /// Le versioni recenti di ngrok vogliono --url, quelle precedenti --domain.
    /// Se il primo formato viene rifiutato, riprovo automaticamente con l'altro.
    /// </summary>
    private async Task StartNgrokTunnelAsync(string ngrok)
    {
        _tunnelMonitorCts?.Cancel();
        StopProcess(_tunnelProcess);
        _tunnelProcess = null;

        // Il piano gratuito ammette una sola sessione: chiudo eventuali ngrok rimasti aperti.
        KillProcessesByName("ngrok", "tunnel");
        await Task.Delay(600);

        var domain = _settings.NormalizedNgrokDomain;
        var styles = new[] { $"--url=https://{domain}", $"--domain={domain}" };

        for (var attempt = 0; attempt < styles.Length; attempt++)
        {
            var outcome = await TryStartTunnelAsync(ngrok, styles[attempt], domain);

            if (outcome == TunnelOutcome.Online)
            {
                SetTunnelState($"Attivo · {domain}", true);
                DesktopLog.Write("tunnel", "Tunnel raggiungibile da Internet.");
                await VerifyMcpThroughTunnelAsync(domain);
                StartTunnelMonitor(domain);
                return;
            }

            if (outcome == TunnelOutcome.FlagRejected && attempt + 1 < styles.Length)
            {
                DesktopLog.Write("tunnel", $"ngrok ha rifiutato '{styles[attempt]}', riprovo con '{styles[attempt + 1]}'.");
                SetTunnelState("Riprovo con un formato compatibile...", false);
                KillProcessesByName("ngrok", "tunnel");
                await Task.Delay(600);
                continue;
            }

            if (outcome == TunnelOutcome.FlagRejected)
            {
                var message = "la tua versione di ngrok non accetta né --url né --domain. Aggiornala da Connessione MCP → Aggiorna ngrok.";
                _lastError = message;
                SetTunnelState("Tunnel non avviato: " + message, false);
            }

            return;
        }
    }

    private async Task<TunnelOutcome> TryStartTunnelAsync(string ngrok, string domainFlag, string domain)
    {
        lock (_tunnelOutput) _tunnelOutput.Clear();

        var info = new ProcessStartInfo
        {
            FileName = ngrok,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add("http");
        info.ArgumentList.Add(domainFlag);
        info.ArgumentList.Add("--log=stdout");
        info.ArgumentList.Add("--log-format=logfmt");
        info.ArgumentList.Add($"127.0.0.1:{_settings.McpPort}");

        DesktopLog.Write("tunnel", $"Avvio: ngrok http {domainFlag} 127.0.0.1:{_settings.McpPort}");

        Process process;
        try
        {
            process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => Capture(_tunnelOutput, "ngrok", e.Data);
            process.ErrorDataReceived += (_, e) => Capture(_tunnelOutput, "ngrok!", e.Data);
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Win32Exception ex)
        {
            DesktopLog.Write("tunnel", ex);
            _lastError = ex.Message;
            SetTunnelState("Impossibile avviare ngrok: " + ex.Message, false);
            return TunnelOutcome.Failed;
        }

        _tunnelProcess = process;
        SetTunnelState("Connessione a ngrok...", false);

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        client.DefaultRequestHeaders.Add("ngrok-skip-browser-warning", "1");

        for (var i = 0; i < 30 && !process.HasExited; i++)
        {
            await Task.Delay(700);
            try
            {
                using var response = await client.GetAsync($"https://{domain}/health");
                if (response.IsSuccessStatusCode)
                {
                    HookTunnelExit(process);
                    return TunnelOutcome.Online;
                }
            }
            catch { }
        }

        if (!process.HasExited)
        {
            var hint = ExplainNgrokError(AllLines(_tunnelOutput));
            _lastError = hint;
            SetTunnelState($"Connessione in corso · {domain}", false, transient: true);
            DesktopLog.Write("tunnel", "Tunnel avviato ma /health non ancora raggiungibile. " + AllLines(_tunnelOutput));
            HookTunnelExit(process);
            StartTunnelMonitor(domain);
            return TunnelOutcome.Online;
        }

        var output = AllLines(_tunnelOutput);
        DesktopLog.Write("tunnel", $"ngrok terminato (codice {SafeExitCode(process)}). Output: {Shorten(output, 1500)}");

        if (IsFlagRejection(output)) return TunnelOutcome.FlagRejected;

        var reason = ExplainNgrokError(output);
        _lastError = reason;
        SetTunnelState("Tunnel chiuso: " + reason, false);
        return TunnelOutcome.Failed;
    }

    private void HookTunnelExit(Process process)
    {
        process.Exited += (_, _) =>
        {
            var reason = ExplainNgrokError(AllLines(_tunnelOutput));
            DesktopLog.Write("tunnel", $"ngrok terminato (codice {SafeExitCode(process)}). {reason}");
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_closing || !ReferenceEquals(process, _tunnelProcess)) return;
                _lastError = reason;
                SetTunnelState("Riconnessione in corso...", false, transient: true);
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1500).ConfigureAwait(false);
                    if (!_closing) await ReconnectAsync().ConfigureAwait(false);
                });
            });
        };
    }

    /// <summary>
    /// Controlla che Infinall possa davvero parlare con l'agente attraverso il tunnel:
    /// una risposta HTML significa che ngrok ha restituito la sua pagina di avviso.
    /// </summary>
    private void StartTunnelMonitor(string domain)
    {
        _tunnelMonitorCts?.Cancel();
        _tunnelMonitorCts?.Dispose();
        _tunnelMonitorCts = new CancellationTokenSource();
        var token = _tunnelMonitorCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                while (!token.IsCancellationRequested && !_closing)
                {
                    if (await CheckPublicHealthAsync(domain, token).ConfigureAwait(false))
                    {
                        _publicHealthFailures = 0;
                        if (!_tunnelConnected) SetTunnelState("Attivo · " + domain, true);
                    }
                    else
                    {
                        _publicHealthFailures++;
                        DesktopLog.Write("tunnel", $"Controllo pubblico fallito ({_publicHealthFailures}/3).");
                        if (_publicHealthFailures >= 3)
                        {
                            _publicHealthFailures = 0;
                            _lastError = "Il link pubblico non risponde: riavvio automatico del tunnel.";
                            SetTunnelState("Riconnessione in corso...", false, transient: true);
                            await ReconnectAsync().ConfigureAwait(false);
                            return;
                        }
                    }

                    await Task.Delay(_tunnelConnected ? TimeSpan.FromSeconds(30) : TimeSpan.FromSeconds(4), token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DesktopLog.Write("tunnel", ex); }
        }, token);
    }

    private static async Task<bool> CheckPublicHealthAsync(string domain, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            client.DefaultRequestHeaders.Add("ngrok-skip-browser-warning", "1");
            using var response = await client.GetAsync($"https://{domain}/health", cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return false; }
    }
    private async Task VerifyMcpThroughTunnelAsync(string domain)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _settings.AccessToken);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");

            const string body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2024-11-05\",\"capabilities\":{},\"clientInfo\":{\"name\":\"infinall-desktop\",\"version\":\"1.0\"}}}";
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync($"https://{domain}/mcp", content);
            var text = await response.Content.ReadAsStringAsync();

            if (response.IsSuccessStatusCode && text.Contains("protocolVersion", StringComparison.OrdinalIgnoreCase))
            {
                DesktopLog.Write("mcp", "Verifica MCP riuscita attraverso il tunnel.");
                SetTunnelState($"Attivo e verificato · {domain}", true);
                return;
            }

            string problem;
            if (text.Contains("<html", StringComparison.OrdinalIgnoreCase))
                problem = "ngrok ha risposto con una pagina web al posto dell'agente.";
            else if ((int)response.StatusCode == 401)
                problem = "chiave di accesso rifiutata: ricopiala in Infinall da Connessione MCP.";
            else
                problem = $"risposta inattesa ({(int)response.StatusCode}): {Shorten(text, 160)}";

            _lastError = problem;
            DesktopLog.Write("mcp", "Verifica MCP non riuscita: " + problem);
            SetTunnelState($"Tunnel attivo ma MCP non risponde · {problem}", false);
        }
        catch (Exception ex)
        {
            DesktopLog.Write("mcp", ex);
            _lastError = ex.Message;
        }
    }

    /// <summary>
    /// winget installa ngrok in cartelle che finiscono nel PATH solo nelle sessioni successive:
    /// lo cerco anche lì per non obbligare a riavviare il PC.
    /// </summary>
    private static string? FindNgrok()
    {
        var candidates = new List<string>();

        var path = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Process) ?? string.Empty;
        var userPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? string.Empty;
        var machinePath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? string.Empty;
        foreach (var dir in (path + ";" + userPath + ";" + machinePath).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { candidates.Add(Path.Combine(Environment.ExpandEnvironmentVariables(dir.Trim()), "ngrok.exe")); }
            catch { }
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(local, "Microsoft", "WinGet", "Links", "ngrok.exe"));
        candidates.Add(Path.Combine(local, "Microsoft", "WindowsApps", "ngrok.exe"));
        candidates.Add(Path.Combine(local, "ngrok", "ngrok.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ngrok", "ngrok.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ngrok.exe"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "ngrok.exe"));

        var packages = Path.Combine(local, "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(packages))
        {
            try
            {
                candidates.AddRange(Directory.EnumerateDirectories(packages, "Ngrok.Ngrok*")
                    .SelectMany(d => Directory.EnumerateFiles(d, "ngrok.exe", SearchOption.AllDirectories)));
            }
            catch { }
        }

        foreach (var candidate in candidates)
        {
            try
            {
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    /// <summary>ngrok stampa il proprio testo di aiuto quando un parametro non esiste.</summary>
    private static bool IsFlagRejection(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;
        return output.Contains("unknown flag", StringComparison.OrdinalIgnoreCase)
            || output.Contains("unknown shorthand", StringComparison.OrdinalIgnoreCase)
            || output.Contains("flag provided but not defined", StringComparison.OrdinalIgnoreCase)
            || output.Contains("TERMS OF SERVICE", StringComparison.OrdinalIgnoreCase)
            || output.Contains("ngrok exposes local networked services", StringComparison.OrdinalIgnoreCase)
            || output.Contains("EXAMPLES:", StringComparison.Ordinal);
    }

    private static string ExplainNgrokError(string output)
    {
        output = StripHelpText(output);
        if (string.IsNullOrWhiteSpace(output)) return "ngrok si è chiuso senza messaggi.";
        if (output.Contains("ERR_NGROK_108")) return "c'è già un'altra sessione ngrok aperta sul tuo account: chiudila dalla dashboard o riavvia il PC.";
        if (output.Contains("ERR_NGROK_105") || output.Contains("ERR_NGROK_107"))
            return "authtoken ngrok non valido. Apri Connessione MCP → Configura ngrok e reincollalo.";
        if (output.Contains("ERR_NGROK_320") || output.Contains("ERR_NGROK_319") || output.Contains("ERR_NGROK_313"))
            return "dominio non tuo o non riservato. Copia il dominio esatto da dashboard.ngrok.com/domains.";
        if (output.Contains("ERR_NGROK_334")) return "il dominio è già in uso da un'altra sessione ngrok.";
        if (output.Contains("failed to reconnect", StringComparison.OrdinalIgnoreCase))
            return "ngrok non riesce a raggiungere Internet: controlla rete, VPN o firewall.";
        return Shorten(output, 240);
    }

    /// <summary>Toglie il manuale di ngrok dall'output, così resta solo l'errore vero.</summary>
    private static string StripHelpText(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return string.Empty;

        var markers = new[] { "USAGE:", "DESCRIPTION:", "ngrok exposes local networked services", "TERMS OF SERVICE", "EXAMPLES:", "Usage:" };
        var cut = output.Length;
        foreach (var marker in markers)
        {
            var index = output.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index >= 0 && index < cut) cut = index;
        }

        var head = output[..cut].Trim(' ', '|', '\t');
        if (!string.IsNullOrWhiteSpace(head)) return head;

        return output.Contains("unknown flag", StringComparison.OrdinalIgnoreCase)
            ? "ngrok ha rifiutato un parametro: versione troppo vecchia."
            : string.Empty;
    }

    // ---------------------------------------------------------------- Barra laterale

    private void Home_Click(object sender, RoutedEventArgs e) => InfinallWeb.Source = PortalUri;

    private void Reload_Click(object sender, RoutedEventArgs e) => InfinallWeb.Reload();

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(DesktopSettings.SettingsDirectory);
            await Windows.System.Launcher.LaunchFolderAsync(folder);
        }
        catch (Exception ex) { await ShowMessageAsync("Impostazioni non disponibili", ex.Message); }
    }

    private async void McpConnection_Click(object sender, RoutedEventArgs e)
    {
        var url = McpUrl;
        var muted = new SolidColorBrush(ColorHelper.FromArgb(255, 183, 183, 189));
        var content = new StackPanel { Spacing = 10, Width = 520 };

        content.Children.Add(new TextBlock
        {
            Text = $"Tunnel: {_tunnelStatus}\nAgente locale: {_agentStatus}",
            TextWrapping = TextWrapping.Wrap,
            Foreground = muted
        });

        if (!string.IsNullOrWhiteSpace(_lastError))
        {
            content.Children.Add(new TextBlock
            {
                Text = "Ultimo errore: " + _lastError,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 232, 93, 77))
            });
        }

        content.Children.Add(new TextBox
        {
            Header = "URL MCP (fisso)",
            Text = url ?? "Configura ngrok per ottenere l'URL fisso",
            IsReadOnly = true
        });
        content.Children.Add(new PasswordBox
        {
            Header = "Chiave di accesso (fissa)",
            Password = _settings.AccessToken,
            PasswordRevealMode = PasswordRevealMode.Peek
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var retry = new Button { Content = "Riprova" };
        var configure = new Button { Content = "Configura ngrok" };
        var update = new Button { Content = "Aggiorna ngrok" };
        var openLog = new Button { Content = "Apri registro" };
        actions.Children.Add(retry);
        actions.Children.Add(configure);
        actions.Children.Add(update);
        actions.Children.Add(openLog);
        content.Children.Add(actions);

        content.Children.Add(new TextBlock
        {
            Text = "Non condividere la chiave: permette a Infinall di usare il PC.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = muted
        });

        var dialog = new ContentDialog
        {
            Title = "Connessione MCP",
            Content = content,
            PrimaryButtonText = "Copia URL",
            SecondaryButtonText = "Copia chiave",
            CloseButtonText = "Chiudi",
            IsPrimaryButtonEnabled = url is not null,
            DefaultButton = ContentDialogButton.Close
        };

        string? followUp = null;
        retry.Click += (_, _) => { followUp = "retry"; dialog.Hide(); };
        configure.Click += (_, _) => { followUp = "configure"; dialog.Hide(); };
        update.Click += (_, _) => { followUp = "update"; dialog.Hide(); };
        openLog.Click += (_, _) => { followUp = "log"; dialog.Hide(); };

        var result = await ShowDialogAsync(dialog);
        if (result == ContentDialogResult.Primary && url is not null) CopyText(url);
        else if (result == ContentDialogResult.Secondary) CopyText(_settings.AccessToken);

        switch (followUp)
        {
            case "retry":
                _ = StartServicesAsync();
                break;
            case "configure":
                if (await ShowNgrokSetupDialogAsync()) _ = StartServicesAsync();
                break;
            case "update":
                SetTunnelState("Aggiornamento ngrok in corso...", false);
                var output = await RunWingetAsync("upgrade");
                DesktopLog.Write("tunnel", "winget upgrade ngrok: " + Shorten(output, 600));
                await ShowMessageAsync("Aggiornamento ngrok", "Aggiornamento completato. Riavvio il tunnel.");
                _ = StartServicesAsync();
                break;
            case "log":
                OpenLog();
                break;
        }
    }

    private static void OpenLog()
    {
        try
        {
            if (!File.Exists(DesktopLog.Path)) DesktopLog.Write("app", "Registro creato.");
            Process.Start(new ProcessStartInfo { FileName = "notepad.exe", Arguments = $"\"{DesktopLog.Path}\"", UseShellExecute = true });
        }
        catch (Exception ex) { DesktopLog.Write("app", ex); }
    }

    // ---------------------------------------------------------------- Navigazione bloccata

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

    private static void ConfigureBrowser(CoreWebView2 webView)
    {
        webView.Settings.AreDevToolsEnabled = false;
        webView.Settings.AreDefaultContextMenusEnabled = false;
        webView.Settings.IsStatusBarEnabled = false;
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

    // ---------------------------------------------------------------- Stato e utilità

    private void SetAgentState(string message)
    {
        _agentStatus = message;
        DesktopLog.Write("stato", "Agente: " + message);
    }

    private void SetTunnelState(string message, bool connected, bool transient = false)
    {
        _tunnelStatus = message;
        _tunnelConnected = connected;
        _tunnelConnecting = transient && !connected;
        DesktopLog.Write("stato", "Tunnel: " + message);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closing) return;
            var color = connected
                ? ColorHelper.FromArgb(255, 76, 195, 138)
                : _tunnelConnecting
                    ? ColorHelper.FromArgb(255, 245, 181, 76)
                    : ColorHelper.FromArgb(255, 232, 93, 77);
            McpStatusDot.Fill = new SolidColorBrush(color);
        });
    }

    private void Fail(string scope, string title, string detail)
    {
        _lastError = detail;
        DesktopLog.Write(scope, $"{title}: {detail}");
        _ = ShowMessageAsync(title, detail + "\n\nDettagli completi: Connessione MCP → Apri registro.");
    }

    private void Capture(Queue<string> buffer, string scope, string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (buffer)
        {
            buffer.Enqueue(line);
            while (buffer.Count > 80) buffer.Dequeue();
        }
        DesktopLog.Write(scope, line);
    }

    private static string LastLines(Queue<string> buffer, int count)
    {
        lock (buffer)
        {
            return string.Join(" | ", buffer.Skip(Math.Max(0, buffer.Count - count)));
        }
    }

    private static string AllLines(Queue<string> buffer)
    {
        lock (buffer)
        {
            return string.Join(" | ", buffer);
        }
    }

    private static string Shorten(string text, int max)
    {
        text = (text ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }

    private static int SafeExitCode(Process? process)
    {
        try { return process is { HasExited: true } ? process.ExitCode : -1; }
        catch { return -1; }
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            using var listener = new TcpListener(System.Net.IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException) { return false; }
    }

    private static void KillProcessesByName(string name, string scope)
    {
        try
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    if (process.Id == Environment.ProcessId) continue;
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(3000);
                    DesktopLog.Write(scope, $"Chiuso processo rimasto aperto: {name} (pid {process.Id}).");
                }
                catch (Exception ex) { DesktopLog.Write(scope, $"Impossibile chiudere {name}: {ex.Message}"); }
                finally { process.Dispose(); }
            }
        }
        catch (Exception ex) { DesktopLog.Write(scope, ex); }
    }

    private static void StopProcess(Process? process)
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch { }
        finally
        {
            try { process.Dispose(); } catch { }
        }
    }

    private static void CopyText(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text ?? string.Empty);
            Clipboard.SetContent(package);
        }
        catch (Exception ex) { DesktopLog.Write("app", ex); }
    }

    private Task ShowMessageAsync(string title, string message) => ShowDialogAsync(new ContentDialog
    {
        Title = title,
        Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
        CloseButtonText = "Chiudi"
    });

    /// <summary>WinUI ammette una sola ContentDialog per volta: le metto in coda.</summary>
    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        if (_closing) return ContentDialogResult.None;

        await _dialogGate.WaitAsync();
        try
        {
            var completion = new TaskCompletionSource<ContentDialogResult>();
            var queued = DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    if (_closing || Content?.XamlRoot is null)
                    {
                        completion.TrySetResult(ContentDialogResult.None);
                        return;
                    }

                    dialog.XamlRoot = Content.XamlRoot;
                    dialog.RequestedTheme = ElementTheme.Dark;
                    completion.TrySetResult(await dialog.ShowAsync());
                }
                catch (Exception ex)
                {
                    DesktopLog.Write("dialog", ex);
                    completion.TrySetResult(ContentDialogResult.None);
                }
            });

            if (!queued) return ContentDialogResult.None;
            return await completion.Task;
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    private void Window_Closed(object sender, WindowEventArgs args)
    {
        _closing = true;
        _tunnelMonitorCts?.Cancel();
        DesktopLog.Write("app", "Chiusura app: fermo agente e tunnel.");
        StopProcess(_tunnelProcess);
        StopProcess(_agentProcess);
        KillProcessesByName("ngrok", "tunnel");
        KillProcessesByName(AgentProcessName, "agent");
        _http.Dispose();
    }
}
