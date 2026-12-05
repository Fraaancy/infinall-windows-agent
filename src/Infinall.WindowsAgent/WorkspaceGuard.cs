using Microsoft.Extensions.Options;

namespace Infinall.WindowsAgent;

public sealed class WorkspaceGuard
{
    private readonly string _root;

    public WorkspaceGuard(IOptions<AgentOptions> options)
    {
        _root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(options.Value.Workspace));
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    public string Resolve(string relativePath)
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
}
