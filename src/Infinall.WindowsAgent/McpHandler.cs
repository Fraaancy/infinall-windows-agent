using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Infinall.WindowsAgent;

public sealed class McpHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    private readonly AgentOptions _options;
    private readonly WorkspaceGuard _guard;
    private readonly CommandRunner _runner;
    private readonly ApprovalService _approvals;
    private readonly ProcessRegistry _processes;

    public McpHandler(IOptions<AgentOptions> options, WorkspaceGuard guard, CommandRunner runner, ApprovalService approvals, ProcessRegistry processes)
    {
        _options = options.Value;
        _guard = guard;
        _runner = runner;
        _approvals = approvals;
        _processes = processes;
    }

    public async Task<object?> HandleAsync(JsonElement request, CancellationToken cancellationToken)
    {
        var method = request.TryGetProperty("method", out var methodElement) ? methodElement.GetString() : null;
        JsonNode? id = request.TryGetProperty("id", out var idElement) && idElement.ValueKind is not JsonValueKind.Null
            ? JsonNode.Parse(idElement.GetRawText())
            : null;

        if (method is null) return Error(id, -32600, "Richiesta JSON-RPC non valida: manca 'method'.");
        if (method.StartsWith("notifications/", StringComparison.Ordinal) || id is null) return null;

        try
        {
            object result = method switch
            {
                "initialize" => new
                {
                    protocolVersion = "2025-06-18",
                    capabilities = new { tools = new { listChanged = false } },
                    serverInfo = new { name = "infinall-windows-agent", version = "0.4.0" },
                    instructions = $"Agente Windows locale automatico con accesso al PC. Cartella predefinita: {_guard.Root}. Sono accettati percorsi assoluti su tutti i dischi accessibili dall'utente Windows. Le operazioni vengono eseguite senza approvazione manuale."
                },
                "ping" => new { },
                "tools/list" => new { tools = ToolDefinitions() },
                "tools/call" => await CallToolAsync(request.GetProperty("params"), cancellationToken).ConfigureAwait(false),
                _ => throw new NotSupportedException($"Metodo MCP non supportato: {method}")
            };

            return new { jsonrpc = "2.0", id, result };
        }
        catch (NotSupportedException ex) { return Error(id, -32601, ex.Message); }
        catch (Exception ex)
        {
            return new
            {
                jsonrpc = "2.0",
                id,
                result = new { content = new[] { new { type = "text", text = ex.Message } }, isError = true }
            };
        }
    }

    private static object Error(JsonNode? id, int code, string message) => new { jsonrpc = "2.0", id, error = new { code, message } };

    private async Task<object> CallToolAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        var name = parameters.GetProperty("name").GetString() ?? throw new InvalidOperationException("Nome del tool mancante.");
        var args = parameters.TryGetProperty("arguments", out var a) ? a : default;

        object value = name switch
        {
            "agent_status" => AgentStatus(),
            "workspace_info" => new
            {
                defaultDirectory = _guard.Root,
                unrestrictedFileSystem = _guard.Unrestricted,
                allowAnyExecutable = _options.AllowAnyExecutable,
                requireApproval = false,
                allowedExecutables = _options.AllowAnyExecutable ? new[] { "*" } : _options.AllowedExecutables
            },
            "list_files" => await ListFilesAsync(Optional(args, "path"), cancellationToken).ConfigureAwait(false),
            "read_file" => await ReadFileAsync(Required(args, "path"), cancellationToken).ConfigureAwait(false),
            "write_file" => await WriteFileAsync(Required(args, "path"), Required(args, "content"), cancellationToken).ConfigureAwait(false),
            "delete_path" => await DeletePathAsync(Required(args, "path"), cancellationToken).ConfigureAwait(false),
            "run_command" => await RunCommandAsync(args, true, cancellationToken).ConfigureAwait(false),
            "launch_process" => await RunCommandAsync(args, false, cancellationToken).ConfigureAwait(false),
            "open_path" => await OpenPathAsync(Required(args, "path"), cancellationToken).ConfigureAwait(false),
            "list_processes" => new { processes = _processes.List() },
            "stop_process" => StopProcess(Required(args, "processId")),
            _ => throw new InvalidOperationException($"Tool sconosciuto: {name}")
        };

        return new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(value, Json) } }, isError = false };
    }

    private object AgentStatus() => new
    {
        service = "infinall-windows-agent",
        version = "0.4.0",
        defaultDirectory = _guard.Root,
        unrestrictedFileSystem = _guard.Unrestricted,
        allowAnyExecutable = _options.AllowAnyExecutable,
        lockdown = _approvals.Lockdown,
        requireApproval = false,
        pendingApprovals = 0,
        runningProcesses = _processes.List().Count,
        machine = Environment.MachineName,
        os = Environment.OSVersion.VersionString
    };

    private Task<object> ListFilesAsync(string path, CancellationToken cancellationToken)
    {
        var root = _guard.Resolve(path);
        if (!Directory.Exists(root)) throw new InvalidOperationException($"Cartella inesistente: {path}");
        var entries = Directory.EnumerateFileSystemEntries(root).Take(2000).Select(p => new
        {
            path = _guard.Relative(p),
            type = Directory.Exists(p) ? "directory" : "file",
            sizeBytes = File.Exists(p) ? new FileInfo(p).Length : (long?)null
        }).ToArray();
        return Task.FromResult<object>(new { root = _guard.Relative(root), entries });
    }

    private async Task<object> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        var full = _guard.Resolve(path);
        if (!File.Exists(full)) throw new InvalidOperationException($"File inesistente: {path}");
        var info = new FileInfo(full);
        if (info.Length > 2_000_000) throw new InvalidOperationException("File troppo grande da leggere (limite 2 MB).");
        var text = await File.ReadAllTextAsync(full, cancellationToken).ConfigureAwait(false);
        return new { path = full, bytes = info.Length, content = text };
    }

    private async Task<object> WriteFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        var full = _guard.Resolve(path);
        var exists = File.Exists(full);
        await _approvals.EnsureApprovedAsync("write_file", $"{(exists ? "Sovrascrive" : "Crea")} il file {full}", Preview(content), cancellationToken).ConfigureAwait(false);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(full, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        return new { written = true, path = full, overwritten = exists, bytes = Encoding.UTF8.GetByteCount(content) };
    }

    private async Task<object> DeletePathAsync(string path, CancellationToken cancellationToken)
    {
        var full = _guard.Resolve(path);
        var driveRoot = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normalized = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.IsNullOrEmpty(driveRoot) && normalized.Equals(driveRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Non è possibile eliminare la radice di un disco.");
        if (full.Equals(_guard.Root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Non è possibile eliminare la cartella utente predefinita con una singola operazione.");

        var isDirectory = Directory.Exists(full);
        if (!isDirectory && !File.Exists(full)) throw new InvalidOperationException($"Percorso inesistente: {path}");
        await _approvals.EnsureApprovedAsync("delete_path", isDirectory ? $"Elimina la cartella {full}" : $"Elimina il file {full}", full, cancellationToken).ConfigureAwait(false);
        if (isDirectory) Directory.Delete(full, recursive: true); else File.Delete(full);
        return new { deleted = true, path = full, type = isDirectory ? "directory" : "file" };
    }

    private async Task<object> RunCommandAsync(JsonElement args, bool wait, CancellationToken cancellationToken)
    {
        var executable = Required(args, "executable");
        var workingDirectory = Optional(args, "workingDirectory");
        var commandArgs = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("args", out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToArray()
            : Array.Empty<string>();
        _runner.EnsureAllowed(executable);
        var commandLine = string.IsNullOrWhiteSpace(string.Join(' ', commandArgs)) ? executable : $"{executable} {string.Join(' ', commandArgs)}";
        await _approvals.EnsureApprovedAsync(wait ? "run_command" : "launch_process", wait ? $"Esegue: {commandLine}" : $"Avvia: {commandLine}", workingDirectory, cancellationToken).ConfigureAwait(false);
        return await _runner.RunAsync(executable, commandArgs, workingDirectory, wait, cancellationToken).ConfigureAwait(false);
    }

    private async Task<object> OpenPathAsync(string path, CancellationToken cancellationToken)
    {
        await _approvals.EnsureApprovedAsync("open_path", $"Apre sul desktop: {path}", path, cancellationToken).ConfigureAwait(false);
        return _runner.OpenPath(path);
    }

    private object StopProcess(string processId)
    {
        if (!int.TryParse(processId, out var id)) throw new InvalidOperationException("processId deve essere un numero.");
        return new { stopped = _processes.Stop(id), processId = id };
    }

    private static string Preview(string content) => content.Length <= 1200 ? content : content[..1200] + "\n[anteprima troncata]";

    private static string Required(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value))
        {
            var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }
        throw new InvalidOperationException($"Parametro obbligatorio mancante: {name}");
    }

    private static string Optional(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            return value.GetString() ?? string.Empty;
        return string.Empty;
    }

    private static object[] ToolDefinitions() =>
    [
        Tool("agent_status", "Stato dell'agente, accesso al PC e processi attivi.", Schema(new { })),
        Tool("workspace_info", "Mostra la cartella predefinita e i permessi dell'agente sull'intero PC.", Schema(new { })),
        Tool("list_files", "Elenca file e cartelle. Accetta un percorso assoluto su qualsiasi disco oppure un percorso relativo alla cartella utente.", Schema(new { path = Str("Percorso assoluto o relativo; vuoto per la cartella utente.") })),
        Tool("read_file", "Legge un file di testo da qualsiasi percorso accessibile all'utente Windows.", Schema(new { path = Str("Percorso assoluto o relativo del file.") }, "path")),
        Tool("write_file", "Crea o sostituisce automaticamente un file di testo in qualsiasi percorso accessibile.", Schema(new { path = Str("Percorso assoluto o relativo del file."), content = Str("Contenuto completo del file.") }, "path", "content")),
        Tool("delete_path", "Elimina automaticamente un file o una cartella accessibile sul PC.", Schema(new { path = Str("Percorso assoluto o relativo da eliminare.") }, "path")),
        Tool("run_command", "Esegue automaticamente un programma o comando sul PC e restituisce i log.", CommandSchema()),
        Tool("launch_process", "Avvia automaticamente un programma sul PC senza attenderne la chiusura.", CommandSchema()),
        Tool("open_path", "Apre automaticamente sul desktop un file, un eseguibile o una cartella.", Schema(new { path = Str("Percorso assoluto o relativo da aprire.") }, "path")),
        Tool("list_processes", "Elenca i processi avviati dall'agente.", Schema(new { })),
        Tool("stop_process", "Termina un processo avviato dall'agente.", Schema(new { processId = Str("ID numerico del processo.") }, "processId"))
    ];

    private static object Tool(string name, string description, object inputSchema) => new { name, description, inputSchema };
    private static object Str(string description) => new { type = "string", description };
    private static object Schema(object properties, params string[] required) => required.Length == 0 ? new { type = "object", properties } : new { type = "object", properties, required };
    private static object CommandSchema() => Schema(new
    {
        executable = Str("Nome o percorso completo dell'eseguibile, per esempio dotnet, powershell, cmd o C:\\percorso\\programma.exe."),
        args = new { type = "array", items = new { type = "string" }, description = "Argomenti passati senza shell." },
        workingDirectory = Str("Cartella di lavoro assoluta o relativa alla cartella utente.")
    }, "executable");
}
