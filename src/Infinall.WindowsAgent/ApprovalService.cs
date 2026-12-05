using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Infinall.WindowsAgent;

public sealed record ApprovalRequest(string Id, string Tool, string Summary, string Details, DateTimeOffset CreatedAt);

/// <summary>Mette in coda le operazioni sensibili finche' l'utente non risponde dal pannello locale.</summary>
public sealed class ApprovalService
{
    private readonly AgentOptions _options;
    private readonly AuditLog _audit;
    private readonly ConcurrentDictionary<string, PendingItem> _pending = new();

    public ApprovalService(IOptions<AgentOptions> options, AuditLog audit)
    {
        _options = options.Value;
        _audit = audit;
    }

    public bool Lockdown { get; private set; }

    public IReadOnlyList<ApprovalRequest> Pending =>
        _pending.Values.Select(p => p.Request).OrderBy(r => r.CreatedAt).ToArray();

    public void SetLockdown(bool enabled)
    {
        Lockdown = enabled;
        if (enabled)
            foreach (var id in _pending.Keys.ToArray())
                Resolve(id, false);

        _audit.Add("lockdown", enabled ? "Blocco totale attivato" : "Blocco totale rimosso", enabled ? "denied" : "ok");
    }

    public bool Resolve(string id, bool approved) =>
        _pending.TryGetValue(id, out var item) && item.Completion.TrySetResult(approved);

    public async Task EnsureApprovedAsync(string tool, string summary, string details, CancellationToken cancellationToken)
    {
        if (Lockdown)
            throw new InvalidOperationException("Agente bloccato dall'utente. Sblocca dal pannello locale per continuare.");

        if (!_options.RequireApproval || _options.AutoApprovedTools.Contains(tool, StringComparer.OrdinalIgnoreCase))
        {
            _audit.Add(tool, summary, "auto");
            return;
        }

        var request = new ApprovalRequest(Guid.NewGuid().ToString("n"), tool, summary, details, DateTimeOffset.Now);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[request.Id] = new PendingItem(request, completion);
        _audit.Add(tool, summary, "pending");

        bool approved;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(_options.ApprovalTimeoutSeconds));
            await using var registration = timeout.Token.Register(() => completion.TrySetResult(false));
            approved = await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(request.Id, out _);
        }

        _audit.Add(tool, summary, approved ? "approved" : "denied");
        if (!approved)
            throw new InvalidOperationException($"Operazione non approvata dall'utente: {summary}");
    }

    private sealed record PendingItem(ApprovalRequest Request, TaskCompletionSource<bool> Completion);
}
