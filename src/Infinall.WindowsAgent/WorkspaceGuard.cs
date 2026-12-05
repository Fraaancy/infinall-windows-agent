using Microsoft.Extensions.Options;

namespace Infinall.WindowsAgent;

/// <summary>Impedisce qualsiasi accesso fuori dalla cartella di lavoro autorizzata.</summary>
public sealed class WorkspaceGuard
{
    private static readonly string[] BlockedSegments =
    [
        "windows", "system32", "appdata", "programdata", "program files", "program files (x86)", ".ssh", ".aws", ".gnupg"
    ];

    private readonly string _root;

    public WorkspaceGuard(IOptions<AgentOptions> options)
    {
        _root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(options.Value.Workspace));

        foreach (var blocked in BlockedSegments)
        {
            var needle = Path.DirectorySeparatorChar + blocked + Path.DirectorySeparatorChar;
            var candidate = _root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (candidate.Contains(needle, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Workspace non ammesso perche' contiene una cartella di sistema: {blocked}");
        }

        if (Path.GetPathRoot(_root)?.Equals(_root, StringComparison.OrdinalIgnoreCase) == true)
            throw new InvalidOperationException("Il workspace non puo' essere la radice di un disco.");

        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    public string Resolve(string? relativePath)
    {
        relativePath ??= string.Empty;

        if (Path.IsPathRooted(relativePath))
            throw new InvalidOperationException("Sono ammessi solo percorsi relativi al workspace.");

        var full = Path.GetFullPath(Path.Combine(_root, relativePath));
        var prefix = _root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        if (!full.Equals(_root, StringComparison.OrdinalIgnoreCase) &&
            !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Il percorso esce dal workspace autorizzato.");

        return full;
    }

    public string Relative(string fullPath) => Path.GetRelativePath(_root, fullPath);
}
