using System.Collections.Concurrent;
using System.Diagnostics;

namespace Infinall.WindowsAgent;

/// <summary>Tiene traccia dei processi avviati dall'agente per poterli fermare dal pannello.</summary>
public sealed class ProcessRegistry
{
    private readonly ConcurrentDictionary<int, Process> _processes = new();

    public void Track(Process process)
    {
        _processes[process.Id] = process;
        try
        {
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => _processes.TryRemove(process.Id, out _);
        }
        catch (InvalidOperationException)
        {
            // Il processo e' gia' terminato.
            _processes.TryRemove(process.Id, out _);
        }
    }

    public IReadOnlyList<object> List() => _processes.Values
        .Where(p => !HasExited(p))
        .Select(p => (object)new { processId = p.Id, name = NameOf(p), startedAt = StartedAt(p) })
        .ToArray();

    public bool Stop(int processId)
    {
        if (!_processes.TryGetValue(processId, out var process)) return false;
        return Kill(process);
    }

    public int StopAll()
    {
        var stopped = 0;
        foreach (var process in _processes.Values.ToArray())
            if (Kill(process)) stopped++;
        return stopped;
    }

    private bool Kill(Process process)
    {
        try
        {
            if (HasExited(process)) return false;
            process.Kill(entireProcessTree: true);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            _processes.TryRemove(process.Id, out _);
        }
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch (Exception) { return true; }
    }

    private static string NameOf(Process process)
    {
        try { return process.ProcessName; }
        catch (Exception) { return "sconosciuto"; }
    }

    private static string StartedAt(Process process)
    {
        try { return process.StartTime.ToString("HH:mm:ss"); }
        catch (Exception) { return "-"; }
    }
}
