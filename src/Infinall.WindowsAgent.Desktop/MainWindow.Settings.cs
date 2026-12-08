using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Infinall.WindowsAgent.Desktop;

/// <summary>Pagina Impostazioni: diagnosi, test completo, attività, sicurezza, configurazione e aggiornamenti.</summary>
public sealed partial class MainWindow
{
    private bool _settingsInitialized;
    private bool _suppressModeChange;

    private string PanelBase => $"http://127.0.0.1:{_settings.PanelPort}";

    private void InitializeSettingsPage()
    {
        if (_settingsInitialized) return;
        _settingsInitialized = true;
        UpdateService.StateChanged += state => DispatcherQueue.TryEnqueue(() => ApplyUpdateState(state));
        InstalledVersionText.Text = $"Versione installata {UpdateService.InstalledVersion}";
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        InitializeSettingsPage();
        BrowserHost.Visibility = Visibility.Collapsed;
        SettingsHost.Visibility = Visibility.Visible;
        HomeButton.Style = (Style)Application.Current.Resources["SidebarButtonStyle"];
        SettingsButton.Style = (Style)Application.Current.Resources["ActiveSidebarButtonStyle"];
        await RefreshSettingsPageAsync();
    }

    private void CloseSettings_Click(object sender, RoutedEventArgs e) => ShowBrowser();

    private void ShowBrowser()
    {
        SettingsHost.Visibility = Visibility.Collapsed;
        BrowserHost.Visibility = Visibility.Visible;
        HomeButton.Style = (Style)Application.Current.Resources["ActiveSidebarButtonStyle"];
        SettingsButton.Style = (Style)Application.Current.Resources["SidebarButtonStyle"];
    }

    private async Task RefreshSettingsPageAsync()
    {
        SetupSummaryText.Text = _settings.NgrokConfigured
            ? $"Configurato. Dominio: {_settings.NormalizedNgrokDomain}"
            : "ngrok non configurato: avvia la configurazione guidata.";
        await RefreshDiagnosticsAsync();
        await RefreshActivityAsync();
    }

    // ---------------------------------------------------------------- Diagnosi

    private async Task RefreshDiagnosticsAsync()
    {
        var agentOk = await IsAgentHealthyAsync();
        DiagnosticAgentText.Text = agentOk ? "Attivo" : "Non risponde (" + _agentStatus + ")";

        var portFree = IsPortFree(_settings.McpPort);
        DiagnosticPortText.Text = agentOk
            ? $"{_settings.McpPort} in uso dall'agente"
            : portFree ? $"{_settings.McpPort} libera, agente spento" : $"{_settings.McpPort} occupata da un altro programma";

        DiagnosticTunnelText.Text = _tunnelStatus;
        DiagnosticPublicText.Text = McpUrl ?? "Dominio ngrok non configurato";

        var state = await GetPanelStateAsync();
        if (state is { } root && root.TryGetProperty("mcpClient", out var client) && client.ValueKind == JsonValueKind.Object)
        {
            var name = client.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            var at = client.TryGetProperty("initializedAt", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            DiagnosticClientText.Text = name is null
                ? "Nessun client collegato da quando l'agente è partito"
                : $"Sì, {name}" + (DateTimeOffset.TryParse(at, out var when) ? $" (ultima connessione {when.LocalDateTime:HH:mm:ss})" : string.Empty);
        }
        else
        {
            DiagnosticClientText.Text = "Sconosciuto: pannello agente non raggiungibile";
        }

        if (state is { } s && s.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String)
            SelectModeInCombo(mode.GetString() ?? "free");

        DiagnosticErrorText.Text = string.IsNullOrWhiteSpace(_lastError) ? "Nessuno" : _lastError;
    }

    private async Task<JsonElement?> GetPanelStateAsync()
    {
        try
        {
            using var response = await _http.GetAsync(PanelBase + "/panel/state");
            if (!response.IsSuccessStatusCode) return null;
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return document.RootElement.Clone();
        }
        catch { return null; }
    }

    private async void RunFullTest_Click(object sender, RoutedEventArgs e)
    {
        DiagnosticProgress.Visibility = Visibility.Visible;
        DiagnosticResultsText.Visibility = Visibility.Visible;
        DiagnosticResultsText.Text = "Test in corso...";
        var report = await RunFullTestAsync();
        DiagnosticResultsText.Text = report;
        DiagnosticProgress.Visibility = Visibility.Collapsed;
        await RefreshDiagnosticsAsync();
    }

    private async Task<string> RunFullTestAsync()
    {
        var sb = new StringBuilder();
        var watch = Stopwatch.StartNew();
        var allOk = true;
        void Line(string label, bool ok, string detail)
        {
            allOk &= ok;
            sb.AppendLine($"{(ok ? "OK  " : "ERR ")} {label,-18} {detail}");
        }

        var agentOk = await IsAgentHealthyAsync();
        Line("Agente locale", agentOk, agentOk ? $"porta {_settings.McpPort}" : "non risponde");

        Line("Configurazione", _settings.NgrokConfigured, _settings.NgrokConfigured ? _settings.NormalizedNgrokDomain : "authtoken o dominio mancanti");

        var publicOk = false;
        if (_settings.NgrokConfigured)
        {
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                client.DefaultRequestHeaders.Add("ngrok-skip-browser-warning", "1");
                using var response = await client.GetAsync($"https://{_settings.NormalizedNgrokDomain}/health");
                publicOk = response.IsSuccessStatusCode;
                Line("Tunnel pubblico", publicOk, $"HTTP {(int)response.StatusCode}");
            }
            catch (Exception ex) { Line("Tunnel pubblico", false, Shorten(ex.Message, 80)); }
        }
        else Line("Tunnel pubblico", false, "saltato");

        var tokenOk = false;
        var mcpOk = false;
        if (publicOk)
        {
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                client.DefaultRequestHeaders.Add("ngrok-skip-browser-warning", "1");
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _settings.AccessToken);
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
                const string body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\",\"params\":{}}";
                using var response = await client.PostAsync(McpUrl, new StringContent(body, Encoding.UTF8, "application/json"));
                tokenOk = response.StatusCode != System.Net.HttpStatusCode.Unauthorized;
                Line("Chiave di accesso", tokenOk, tokenOk ? "accettata" : "rifiutata (401)");
                var text = await response.Content.ReadAsStringAsync();
                mcpOk = response.IsSuccessStatusCode && text.Contains("\"tools\"", StringComparison.Ordinal);
                Line("MCP tools/list", mcpOk, mcpOk ? "strumenti disponibili" : $"HTTP {(int)response.StatusCode}");
            }
            catch (Exception ex) { Line("MCP tools/list", false, Shorten(ex.Message, 80)); }
        }
        else
        {
            Line("Chiave di accesso", false, "saltato");
            Line("MCP tools/list", false, "saltato");
        }

        var probe = Path.Combine(Path.GetTempPath(), $"infinall-agent-test-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(probe, "test");
            File.Delete(probe);
            Line("Scrittura file", true, "creato ed eliminato file temporaneo");
        }
        catch (Exception ex) { Line("Scrittura file", false, Shorten(ex.Message, 80)); }

        sb.AppendLine();
        sb.AppendLine($"{(allOk ? "Tutto funziona" : "Ci sono problemi")} · tempo totale {watch.Elapsed.TotalSeconds:0.0}s");
        DesktopLog.Write("test", sb.ToString().Replace(Environment.NewLine, " | "));
        return sb.ToString();
    }

    private async void CopyDebugReport_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        sb.AppendLine("INFINALL WINDOWS AGENT - REPORT DEBUG");
        sb.AppendLine($"Data: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Versione app: {UpdateService.InstalledVersion}");
        sb.AppendLine($"Windows: {Environment.OSVersion.VersionString}");
        sb.AppendLine($"Agente: {_agentStatus}");
        sb.AppendLine($"Tunnel: {_tunnelStatus}");
        sb.AppendLine($"Dominio: {(_settings.NgrokConfigured ? _settings.NormalizedNgrokDomain : "non configurato")}");
        sb.AppendLine($"Porta MCP: {_settings.McpPort} · porta pannello: {_settings.PanelPort}");
        sb.AppendLine($"Ultimo errore: {_lastError ?? "nessuno"}");
        sb.AppendLine();
        sb.AppendLine("Ultime righe del registro:");
        try
        {
            if (File.Exists(DesktopLog.Path))
            {
                using var stream = new FileStream(DesktopLog.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                var lines = (await reader.ReadToEndAsync()).Split('\n');
                foreach (var line in lines.TakeLast(31)) sb.AppendLine(line.TrimEnd());
            }
        }
        catch (Exception ex) { sb.AppendLine("Registro non leggibile: " + ex.Message); }

        var report = sb.ToString()
            .Replace(_settings.AccessToken, "[CHIAVE NASCOSTA]")
            .Replace(string.IsNullOrEmpty(_settings.NgrokAuthToken) ? "\u0000" : _settings.NgrokAuthToken, "[AUTHTOKEN NASCOSTO]");
        CopyText(report);
        DiagnosticResultsText.Visibility = Visibility.Visible;
        DiagnosticResultsText.Text = "Report copiato negli appunti (chiave e authtoken esclusi).";
    }

    // ---------------------------------------------------------------- Attività

    private async void RefreshActivity_Click(object sender, RoutedEventArgs e) => await RefreshActivityAsync();

    private async Task RefreshActivityAsync()
    {
        var state = await GetPanelStateAsync();
        if (state is not { } root || !root.TryGetProperty("audit", out var audit) || audit.ValueKind != JsonValueKind.Array)
        {
            ActivityText.Text = "Attività non disponibili: l'agente locale non risponde.";
            return;
        }

        var sb = new StringBuilder();
        foreach (var entry in audit.EnumerateArray().Take(150))
        {
            var time = entry.TryGetProperty("time", out var t) && DateTimeOffset.TryParse(t.GetString(), out var when) ? when.LocalDateTime.ToString("HH:mm:ss") : "--:--:--";
            var tool = entry.TryGetProperty("tool", out var tl) ? tl.GetString() : "?";
            var status = entry.TryGetProperty("status", out var st) ? st.GetString() : "";
            var summary = entry.TryGetProperty("summary", out var sm) ? sm.GetString() : "";
            var mark = status is "denied" or "error" ? "✕" : "✓";
            sb.AppendLine($"{time}  {mark}  {tool,-15} {Shorten(summary ?? string.Empty, 140)}");
        }
        ActivityText.Text = sb.Length == 0 ? "Nessuna operazione registrata da quando l'agente è partito." : sb.ToString();
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e) => OpenLog();

    // ---------------------------------------------------------------- Sicurezza

    private void SelectModeInCombo(string mode)
    {
        _suppressModeChange = true;
        foreach (var item in SecurityModeCombo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, mode, StringComparison.OrdinalIgnoreCase))
            {
                SecurityModeCombo.SelectedItem = item;
                break;
            }
        }
        SecurityModeDescription.Text = DescribeMode(mode);
        _suppressModeChange = false;
    }

    private static string DescribeMode(string mode) => mode switch
    {
        "prudent" => "Blocca cancellazioni, comandi, script, chiusura di processi, mouse e tastiera. Lettura, scrittura file e screenshot restano attivi.",
        "blocked" => "Solo lettura: l'AI può leggere file, vedere lo stato e fare screenshot, ma non modificare nulla.",
        "paused" => "L'agente rifiuta ogni richiesta finché non cambi modalità.",
        _ => "Tutte le operazioni vengono eseguite automaticamente."
    };

    private async void SecurityModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressModeChange || !_settingsInitialized) return;
        if (SecurityModeCombo.SelectedItem is not ComboBoxItem { Tag: string mode }) return;

        SecurityModeDescription.Text = DescribeMode(mode);
        _settings.SecurityMode = mode;
        _settings.Save();

        var ok = await ApplySecurityModeAsync(mode);
        SecuritySaveInfo.Severity = ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
        SecuritySaveInfo.Message = ok ? "Modalità aggiornata." : "Salvata: verrà applicata appena l'agente risponde.";
        SecuritySaveInfo.IsOpen = true;
    }

    private async Task<bool> ApplySecurityModeAsync(string mode)
    {
        try
        {
            var body = JsonSerializer.Serialize(new { mode });
            using var response = await _http.PostAsync(PanelBase + "/panel/mode", new StringContent(body, Encoding.UTF8, "application/json"));
            DesktopLog.Write("mode", $"Modalità {mode}: HTTP {(int)response.StatusCode}");
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            DesktopLog.Write("mode", ex);
            return false;
        }
    }

    /// <summary>Rimanda all'agente la modalità salvata: l'agente riparte sempre in Libera.</summary>
    private async Task ApplySavedSecurityModeAsync()
    {
        var mode = string.IsNullOrWhiteSpace(_settings.SecurityMode) ? "free" : _settings.SecurityMode;
        if (mode == "free") return;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (await ApplySecurityModeAsync(mode)) return;
            await Task.Delay(1000);
        }
    }

    // ---------------------------------------------------------------- Configurazione guidata

    private async void ConfigureNgrok_Click(object sender, RoutedEventArgs e)
    {
        if (!await ShowNgrokSetupDialogAsync()) return;

        SetupSummaryText.Text = "Configurazione salvata. Riavvio del tunnel e test in corso...";
        await ReconnectAsync();

        DiagnosticProgress.Visibility = Visibility.Visible;
        DiagnosticResultsText.Visibility = Visibility.Visible;
        DiagnosticResultsText.Text = "Test della nuova configurazione...";
        await Task.Delay(3000);
        DiagnosticResultsText.Text = await RunFullTestAsync();
        DiagnosticProgress.Visibility = Visibility.Collapsed;
        await RefreshSettingsPageAsync();
    }

    // ---------------------------------------------------------------- Aggiornamenti

    private async void UpdateStatus_Click(object sender, RoutedEventArgs e)
    {
        Settings_Click(sender, e);
        if (UpdateService.AvailableRelease is null) await UpdateService.CheckLatestAsync();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        InitializeSettingsPage();
        await UpdateService.CheckLatestAsync();
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        InstallUpdateButton.IsEnabled = false;
        await UpdateService.DownloadAndInstallAvailableAsync(this);
        InstallUpdateButton.IsEnabled = true;
    }

    private void ApplyUpdateState(UpdateState state)
    {
        if (_closing) return;
        UpdateDetailsText.Text = state.Message;

        switch (state.Stage)
        {
            case "available":
                InstallUpdateButton.Visibility = Visibility.Visible;
                UpdateProgressBadge.Visibility = Visibility.Visible;
                UpdateProgressText.Text = "1";
                UpdateProgressBar.Visibility = Visibility.Collapsed;
                ToolTipService.SetToolTip(UpdateStatusButton, state.Message);
                if (state.Release is not null && !string.IsNullOrWhiteSpace(state.Release.Notes))
                    UpdateDetailsText.Text = state.Message + Environment.NewLine + Shorten(state.Release.Notes.Replace("\r", string.Empty), 600);
                break;
            case "downloading":
                InstallUpdateButton.Visibility = Visibility.Collapsed;
                UpdateProgressBadge.Visibility = Visibility.Visible;
                UpdateProgressText.Text = state.Percent is { } p ? $"{p}%" : "…";
                UpdateProgressBar.Visibility = Visibility.Visible;
                UpdateProgressBar.IsIndeterminate = state.Percent is null;
                UpdateProgressBar.Value = state.Percent ?? 0;
                ToolTipService.SetToolTip(UpdateStatusButton, state.Message);
                break;
            case "installing":
                UpdateProgressText.Text = "100%";
                UpdateProgressBar.Value = 100;
                break;
            case "current":
                InstallUpdateButton.Visibility = Visibility.Collapsed;
                UpdateProgressBadge.Visibility = Visibility.Collapsed;
                UpdateProgressBar.Visibility = Visibility.Collapsed;
                ToolTipService.SetToolTip(UpdateStatusButton, "Aggiornamenti: nessuno disponibile");
                break;
            case "error":
                UpdateProgressBar.Visibility = Visibility.Collapsed;
                if (UpdateService.AvailableRelease is null) UpdateProgressBadge.Visibility = Visibility.Collapsed;
                else UpdateProgressText.Text = "1";
                break;
        }
    }
}
