using Microsoft.Extensions.Options;

namespace Infinall.WindowsAgent;

public sealed record ApprovalRequest(string Id, string Tool, string Summary, string Details, DateTimeOffset CreatedAt);

/// <summary>Livello di controllo scelto dall'utente nell'app.</summary>
public enum AgentMode
{
    /// <summary>Tutto automatico.</summary>
    Free,
    /// <summary>Blocca le operazioni rischiose (cancellazioni, comandi, script).</summary>
    Prudent,
    /// <summary>Solo lettura: niente scrittura, cancellazioni o comandi.</summary>
    Blocked,
    /// <summary>Rifiuta ogni richiesta.</summary>
    Paused
}

/// <summary>
/// Gestisce il lockdown, la modalita' di sicurezza e il log delle operazioni.
/// Con RequireApproval=false tutte le richieste consentite vengono eseguite automaticamente.
/// </summary>
public sealed class ApprovalService
{
    private static readonly HashSet<string> ReadOnlyTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "agent_status", "workspace_info", "mcp_client_info", "probe_sampling",
        "list_files", "read_file", "list_processes", "screenshot", "desktop_state",
        // batch passa il controllo esterno: ogni passo viene verificato singolarmente.
        "batch"
    };

    private static readonly HashSet<string> DangerousTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "delete_path", "run_command", "launch_process", "run_script", "stop_process", "open_path",
        "mouse_move", "mouse_click", "mouse_scroll", "type_text", "press_keys"
    };

    private readonly AgentOptions _options;
    private readonly AuditLog _audit;

    public ApprovalService(IOptions<AgentOptions> options, AuditLog audit)
    {
        _options = options.Value;
        _audit = audit;
    }

    public bool Lockdown { get; private set; }

    public AgentMode Mode { get; private set; } = AgentMode.Free;

    /// <summary>Nessuna richiesta in attesa: le approvazioni manuali sono disabilitate.</summary>
    public IReadOnlyList<ApprovalRequest> Pending => Array.Empty<ApprovalRequest>();

    public void SetLockdown(bool enabled)
    {
        Lockdown = enabled;
        _audit.Add("lockdown", enabled ? "Blocco totale attivato" : "Blocco totale rimosso", enabled ? "denied" : "ok");
    }

    public void SetMode(AgentMode mode)
    {
        Mode = mode;
        _audit.Add("mode", "Modalita' impostata: " + ModeLabel(mode), "ok");
    }

    public static string ModeLabel(AgentMode mode) => mode switch
    {
        AgentMode.Free => "Libera (tutto automatico)",
        AgentMode.Prudent => "Prudente (operazioni rischiose bloccate)",
        AgentMode.Blocked => "Bloccata (sola lettura)",
        AgentMode.Paused => "Pausa (richieste rifiutate)",
        _ => mode.ToString()
    };

    /// <summary>
    /// Applica lockdown e modalita' di sicurezza prima di eseguire un tool.
    /// Lancia un'eccezione con messaggio chiaro quando l'operazione non e' consentita.
    /// </summary>
    public void EnsureToolAllowed(string tool)
    {
        if (Lockdown)
            throw new InvalidOperationException("Operazione rifiutata: Blocca tutto e' attivo. Disattivalo dall'app per continuare.");

        switch (Mode)
        {
            case AgentMode.Paused:
                throw new InvalidOperationException("Agente in pausa: nessuna operazione viene eseguita. Cambia modalita' dall'app (Impostazioni > Sicurezza).");
            case AgentMode.Blocked:
                if (!ReadOnlyTools.Contains(tool))
                    throw new InvalidOperationException("Modalita' Bloccata (sola lettura): questa operazione e' disabilitata. Passa a Libera dall'app per eseguirla.");
                break;
            case AgentMode.Prudent:
                if (DangerousTools.Contains(tool))
                    throw new InvalidOperationException("Modalita' Prudente: le operazioni rischiose (cancellazioni, comandi, controllo del mouse/tastiera) sono bloccate. Passa a Libera dall'app per eseguirle.");
                break;
        }
    }

    /// <summary>Registra un'operazione automatica e la blocca se Blocca tutto e' attivo.</summary>
    public void Record(string tool, string summary)
    {
        if (Lockdown)
        {
            _audit.Add(tool, summary, "denied");
            throw new InvalidOperationException("Operazione rifiutata: Blocca tutto e' attivo.");
        }

        _audit.Add(tool, summary, "ok");
    }

    public bool Resolve(string id, bool approved) => false;

    /// <summary>
    /// Verifica il lockdown e registra l'operazione nel log.
    /// Con RequireApproval=false restituisce sempre immediatamente senza attendere.
    /// </summary>
    public Task EnsureApprovedAsync(string tool, string summary, string details, CancellationToken cancellationToken)
    {
        if (Lockdown)
            throw new InvalidOperationException("Agente bloccato dall'utente. Sblocca dal pannello locale per continuare.");

        _audit.Add(tool, summary, "auto");
        return Task.CompletedTask;
    }
}
