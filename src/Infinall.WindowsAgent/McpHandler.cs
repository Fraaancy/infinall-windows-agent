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

        if (method is null)
            return Error(id, -32600, "Richiesta JSON-RPC non valida: manca 'method'.");

        // Le notifiche non ricevono risposta.
        if (method.StartsWith("notifications/", StringComparison.Ordinal) || id is null)
            return null;

        try
        {
            object result = method switch
            {
                "initialize" => new
                {
                    protocolVersion = "2025-06-18",
                    capabilities = new { tools = new { listChanged = false } },
                    serverInfo = new { name = "infinall-windows-agent", version = "0.2.0" },
                    instructions = $"Agente Windows locale. Workspace: {_guard.Root}. Le operazioni di scrittura ed esecuzione richiedono l'approvazione dell'utente dal pannello locale."
                },
                "ping" => new { },
                "tools/list" => new { tools = ToolDefinitions() },
                "tools/call" => await CallToolAsync(request.GetProperty("params"), cancellationToken).ConfigureAwait(false),
                _ => throw new NotSupportedException($"Metodo MCP non supportato: {method}")
            };

            return new { jsonrpc = "2.0", id, result };
        }
        catch (NotSupportedException ex)
        {
            return Error(id, -32601, ex.Message);
        }
        catch (Exception ex)
        {
            // Errore applicativo: lo restituiamo come contenuto cosi' il modello puo' correggersi.
            return new
            {
                jsonrpc = "2.0",
                id,
                result = new
                {
                    content = new[] { new { type = "text", text = ex.Message } },
                    isError = true
                }
            };
        }
    }

    private static object Error(JsonNode? id, int code, string message) =>
        new { jsonrpc = "2.0", id, error = new { code, message } };

    private async Task<object> CallToolAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        var name = parameters.GetProperty("name").GetString() ?? throw new InvalidOperationException("Nome del tool mancante.");
        var args = parameters.TryGetProperty("arguments", out var a) ? a : default;

        object value = name switch
        {
            "agent_status" => AgentStatus(),
            "workspace_info" => new { root = _guard.Root, requireApproval = _options.RequireApproval, allowedExecutables = _options.AllowedExecutables },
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

        return new
        {
            content = new[] { new { type = "text", text = JsonSerializer.Serialize(value, Json) } },
            isError = false
        };
    }

    private object AgentStatus() => new
    {
        service = "infinall-windows-agent",
        version = "0.2.0",
        workspace = _guard.Root,
        lockdown = _approvals.Lockdown,
        requireApproval = _options.RequireApproval,
        pendingApprovals = _approvals.Pending.Count,
        runningProcesses = _processes.List().Count,
        machine = Environment.MachineName,
        os = Environment.OSVersion.VersionString
    };

    private Task<object> ListFilesAsync(string path, CancellationToken cancellationToken)
    {
        var root = _guard.Resolve(path);
        if (!Directory.Exists(root))
            throw new InvalidOperationException($"Cartella inesistente: {path}");

        var entries = Directory.EnumerateFileSystemEntries(root)
            .Take(2000)
            .Select(p => new
            {
                path = _guard.Relative(p),
                type = Directory.Exists(p) ? "directory" : "file",
                sizeBytes = File.Exists(p) ? new FileInfo(p).Length : (long?)null
            })
            .ToArray();

        return Task.FromResult<object>(new { root = _guard.Relative(root), entries });
    }

    private async Task<object> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        var full = _guard.Resolve(path);
        if (!File.Exists(full))
            throw new InvalidOperationException($"File inesistente: {path}");

        var info = new FileInfo(full);
        if (info.Length > 2_000_000)
            throw new InvalidOperationException("File troppo grande da leggere (limite 2 MB).");

        var text = await File.ReadAllTextAsync(full, cancellationToken).ConfigureAwait(false);
        return new { path, bytes = info.Length, content = text };
    }

    private async Task<object> WriteFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        var full = _guard.Resolve(path);
        var exists = File.Exists(full);
        var action = exists ? "Sovrascrive" : "Crea";

        await _approvals.EnsureApprovedAsync(
            "write_file",
            $"{action} il file {path}",
            Preview(content),
            cancellationToken).ConfigureAwait(false);

        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        await File.WriteAllTextAsync(full, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        return new { written = true, path, overwritten = exists, bytes = Encoding.UTF8.GetByteCount(content) };
    }

    private async Task<object> DeletePathAsync(string path, CancellationToken cancellationToken)
    {
        var full = _guard.Resolve(path);
        if (full.Equals(_guard.Root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Non e' possibile eliminare la radice del workspace.");

        var isDirectory = Directory.Exists(full);
        if (!isDirectory && !File.Exists(full))
            throw new InvalidOperationException($"Percorso inesistente: {path}");

        await _approvals.EnsureApprovedAsync(
            "delete_path",
            isDirectory ? $"Elimina la cartella {path} e tutto il contenuto" : $"Elimina il file {path}",
            full,
            cancellationToken).ConfigureAwait(false);

        if (isDirectory) Directory.Delete(full, recursive: true);
        else File.Delete(full);

        return new { deleted = true, path, type = isDirectory ? "directory" : "file" };
    }

    private async Task<object> RunCommandAsync(JsonElement args, bool wait, CancellationToken cancellationToken)
    {
        var executable = Required(args, "executable");
        var workingDirectory = Optional(args, "workingDirectory");
        var commandArgs = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("args", out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToArray()
            : Array.Empty<string>();

        _runner.EnsureAllowed(executable);

        var commandLine = string.IsNullOrWhiteSpace(string.Join(' ', commandArgs))
            ? executable
            : $"{executable} {string.Join(' ', commandArgs)}";

        var folder = string.IsNullOrWhiteSpace(workingDirectory) ? "(radice del workspace)" : workingDirectory;

        await _approvals.EnsureApprovedAsync(
            wait ? "run_command" : "launch_process",
            wait ? $"Esegue: {commandLine}" : $"Avvia senza attendere: {commandLine}",
            $"Cartella: {folder}",
            cancellationToken).ConfigureAwait(false);

        return await _runner.RunAsync(executable, commandArgs, workingDirectory, wait, cancellationToken).ConfigureAwait(false);
    }

    private async Task<object> OpenPathAsync(string path, CancellationToken cancellationToken)
    {
        await _approvals.EnsureApprovedAsync(
            "open_path",
            $"Apre sul desktop: {path}",
            "Il file o la cartella viene aperto con l'applicazione predefinita di Windows.",
            cancellationToken).ConfigureAwait(false);

        return _runner.OpenPath(path);
    }

    private object StopProcess(string processId)
    {
        if (!int.TryParse(processId, out var id))
            throw new InvalidOperationException("processId deve essere un numero.");

        return new { stopped = _processes.Stop(id), processId = id };
    }

    private static string Preview(string content)
    {
        const int limit = 1200;
        return content.Length <= limit ? content : content[..limit] + "\n[anteprima troncata]";
    }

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
        Tool("agent_status", "Stato dell'agente: workspace, blocco, approvazioni in attesa e processi attivi.", Schema(new { })),
        Tool("workspace_info", "Mostra il workspace autorizzato e gli eseguibili consentiti.", Schema(new { })),
        Tool("list_files", "Elenca file e cartelle dentro il workspace.", Schema(new { path = Str("Percorso relativo, vuoto per la radice.") })),
        Tool("read_file", "Legge un file di testo del workspace.", Schema(new { path = Str("Percorso relativo del file.") }, "path")),
        Tool("write_file", "Crea o sostituisce un file di testo nel workspace. Richiede approvazione.", Schema(new { path = Str("Percorso relativo del file."), content = Str("Contenuto completo del file.") }, "path", "content")),
        Tool("delete_path", "Elimina un file o una cartella del workspace. Richiede approvazione.", Schema(new { path = Str("Percorso relativo da eliminare.") }, "path")),
        Tool("run_command", "Esegue un comando consentito nel workspace e restituisce exit code, stdout e stderr. Richiede approvazione.", CommandSchema()),
        Tool("launch_process", "Avvia un processo consentito senza attenderne la chiusura, utile per server di sviluppo. Richiede approvazione.", CommandSchema()),
        Tool("open_path", "Apre un file, un eseguibile o una cartella del workspace sul desktop dell'utente. Richiede approvazione.", Schema(new { path = Str("Percorso relativo da aprire.") }, "path")),
        Tool("list_processes", "Elenca i processi avviati dall'agente.", Schema(new { })),
        Tool("stop_process", "Termina un processo avviato dall'agente.", Schema(new { processId = Str("ID numerico del processo.") }, "processId"))
    ];

    private static object Tool(string name, string description, object inputSchema) => new { name, description, inputSchema };

    private static object Str(string description) => new { type = "string", description };

    private static object Schema(object properties, params string[] required) =>
        required.Length == 0
            ? new { type = "object", properties }
            : new { type = "object", properties, required };

    private static object CommandSchema() => Schema(new
    {
        executable = Str("Nome dell'eseguibile consentito, per esempio dotnet, npm, git, python."),
        args = new { type = "array", items = new { type = "string" }, description = "Argomenti passati senza shell." },
        workingDirectory = Str("Cartella relativa al workspace.")
    }, "executable");
}
