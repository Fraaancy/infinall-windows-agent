using Microsoft.Extensions.Options;

namespace Infinall.WindowsAgent;

public sealed record ApprovalRequest(string Id, string Tool, string Summary, string Details, DateTimeOffset CreatedAt);

/// <summary>
/// Gestisce il lockdown e il log delle operazioni.
/// Con RequireApproval=false tutte le richieste vengono eseguite automaticamente.
/// </summary>
public sealed class ApprovalService
{
    private readonly AgentOptions _options;
    private readonly AuditLog _audit;

    public ApprovalService(IOptions<AgentOptions> options, AuditLog audit)
    {
        _options = options.Value;
        _audit = audit;
    }

    public bool Lockdown { get; private set; }

    /// <summary>Nessuna richiesta in attesa: le approvazioni manuali sono disabilitate.</summary>
    public IReadOnlyList<ApprovalRequest> Pending => Array.Empty<ApprovalRequest>();

    public void SetLockdown(bool enabled)
    {
        Lockdown = enabled;
        _audit.Add("lockdown", enabled ? "Blocco totale attivato" : "Blocco totale rimosso", enabled ? "denied" : "ok");
    }

    /// <summary>Sempre false: senza approvazioni manuali non ci sono ID da risolvere.</summary>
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

        // Tutte le operazioni sono automatiche: nessuna attesa di conferma.
        _audit.Add(tool, summary, "auto");
        return Task.CompletedTask;
    }
}
