using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace Infinall.WindowsAgent;

public sealed class CommandRunner
{
    private readonly AgentOptions _options;
    private readonly WorkspaceGuard _guard;
    private readonly ProcessRegistry _registry;

    public CommandRunner(IOptions<AgentOptions> options, WorkspaceGuard guard, ProcessRegistry registry)
    {
        _options = options.Value;
        _guard = guard;
        _registry = registry;
    }

    public void EnsureAllowed(string executable)
    {
        var name = Path.GetFileNameWithoutExtension(executable);
        if (string.IsNullOrWhiteSpace(name) || executable.Contains(Path.DirectorySeparatorChar) || executable.Contains(Path.AltDirectorySeparatorChar))
            throw new InvalidOperationException("Indica solo il nome dell'eseguibile, non un percorso.");

        if (!_options.AllowedExecutables.Contains(name, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Eseguibile non consentito: {executable}. Aggiungilo ad AllowedExecutables se lo ritieni sicuro.");
    }

    public async Task<object> RunAsync(string executable, IReadOnlyList<string> args, string workingDirectory, bool wait, CancellationToken cancellationToken)
    {
        EnsureAllowed(executable);

        var cwd = _guard.Resolve(workingDirectory);
        Directory.CreateDirectory(cwd);

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = wait,
            RedirectStandardError = wait,
            CreateNoWindow = wait
        };

        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Impossibile avviare il processo.");
        _registry.Track(process);

        if (!wait)
            return new { started = true, processId = process.Id, executable, workingDirectory = _guard.Relative(cwd) };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.CommandTimeoutSeconds));

        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);

        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _registry.Stop(process.Id);
            throw new InvalidOperationException($"Comando interrotto dopo {_options.CommandTimeoutSeconds} secondi: {executable}");
        }

        var stdout = Limit(await stdoutTask.ConfigureAwait(false));
        var stderr = Limit(await stderrTask.ConfigureAwait(false));

        return new
        {
            exitCode = process.ExitCode,
            succeeded = process.ExitCode == 0,
            executable,
            workingDirectory = _guard.Relative(cwd),
            stdout,
            stderr
        };
    }

    public object OpenPath(string relativePath)
    {
        var full = _guard.Resolve(relativePath);
        if (!File.Exists(full) && !Directory.Exists(full))
            throw new InvalidOperationException($"Percorso inesistente nel workspace: {relativePath}");

        var startInfo = new ProcessStartInfo
        {
            FileName = full,
            WorkingDirectory = Directory.Exists(full) ? full : Path.GetDirectoryName(full)!,
            UseShellExecute = true
        };

        var process = Process.Start(startInfo);
        if (process is not null) _registry.Track(process);

        return new { opened = true, path = relativePath, processId = process?.Id };
    }

    private string Limit(string value) => value.Length <= _options.MaxOutputCharacters
        ? value
        : value[.._options.MaxOutputCharacters] + "\n[output troncato]";
}
