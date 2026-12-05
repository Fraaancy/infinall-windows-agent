using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace Infinall.WindowsAgent;

public sealed class CommandRunner
{
    private readonly AgentOptions _options;
    private readonly WorkspaceGuard _guard;

    public CommandRunner(IOptions<AgentOptions> options, WorkspaceGuard guard)
    {
        _options = options.Value;
        _guard = guard;
    }

    public async Task<object> RunAsync(string executable, IReadOnlyList<string> args, string workingDirectory, bool wait, CancellationToken cancellationToken)
    {
        var name = Path.GetFileNameWithoutExtension(executable);
        if (!_options.AllowedExecutables.Contains(name, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Eseguibile non consentito: {executable}");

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
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Impossibile avviare il processo.");
        if (!wait) return new { started = true, processId = process.Id };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.CommandTimeoutSeconds));
        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        var stdout = Limit(await stdoutTask);
        var stderr = Limit(await stderrTask);
        return new { exitCode = process.ExitCode, stdout, stderr };
    }

    private string Limit(string value) => value.Length <= _options.MaxOutputCharacters
        ? value
        : value[.._options.MaxOutputCharacters] + "\n[output troncato]";
}
