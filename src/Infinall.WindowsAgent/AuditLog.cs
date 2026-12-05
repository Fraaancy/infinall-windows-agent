using System.Collections.Concurrent;

namespace Infinall.WindowsAgent;

public sealed record AuditEntry(DateTimeOffset Time, string Tool, string Summary, string Status);

/// <summary>Registro in memoria delle ultime operazioni, mostrato nel pannello locale.</summary>
public sealed class AuditLog
{
    private const int MaxEntries = 500;
    private readonly ConcurrentQueue<AuditEntry> _entries = new();

    public void Add(string tool, string summary, string status)
    {
        _entries.Enqueue(new AuditEntry(DateTimeOffset.Now, tool, summary, status));
        while (_entries.Count > MaxEntries && _entries.TryDequeue(out _)) { }
    }

    public IReadOnlyList<AuditEntry> Recent(int count = 120) =>
        _entries.ToArray().Reverse().Take(count).ToArray();
}
