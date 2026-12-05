using Microsoft.Extensions.Options;

namespace Infinall.WindowsAgent;

/// <summary>
/// Risolve i percorsi usati dagli strumenti MCP. In modalità unrestricted accetta percorsi assoluti
/// su tutti i dischi e usa la cartella dell'utente solo come base per i percorsi relativi.
/// </summary>
public sealed class WorkspaceGuard
{
    private readonly bool _unrestricted;
    private readonly string _root;

    public WorkspaceGuard(IOptions<AgentOptions> options)
    {
        _unrestricted = options.Value.UnrestrictedFileSystem;
        var configured = string.IsNullOrWhiteSpace(options.Value.Workspace)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : Environment.ExpandEnvironmentVariables(options.Value.Workspace);

        _root = Path.GetFullPath(configured);
        Directory.CreateDirectory(_root);
    }

    /// <summary>Cartella predefinita per i percorsi relativi.</summary>
    public string Root => _root;

    public bool Unrestricted => _unrestricted;

    public string Resolve(string? path)
    {
        path = Environment.ExpandEnvironmentVariables(path ?? string.Empty);

        var full = Path.GetFullPath(Path.IsPathRooted(path)
            ? path
            : Path.Combine(_root, path));

        if (!_unrestricted)
        {
            var prefix = _root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.Equals(_root, StringComparison.OrdinalIgnoreCase) &&
                !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Il percorso esce dalla cartella autorizzata.");
        }

        return full;
    }

    /// <summary>Restituisce percorsi assoluti in modalità unrestricted, relativi nella modalità limitata.</summary>
    public string Relative(string fullPath) => _unrestricted
        ? Path.GetFullPath(fullPath)
        : Path.GetRelativePath(_root, fullPath);
}
