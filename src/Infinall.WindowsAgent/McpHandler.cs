using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Infinall.WindowsAgent;

public sealed class McpHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };
    private const string AgentVersion = "0.6.0";

    private readonly AgentOptions _options;
    private readonly WorkspaceGuard _guard;
    private readonly CommandRunner _runner;
    private readonly ApprovalService _approvals;
    private readonly ProcessRegistry _processes;
    private readonly DesktopAutomation _desktop;
    private readonly ClientBridge _client;

    public McpHandler(
        IOptions<AgentOptions> options,
        WorkspaceGuard guard,
        CommandRunner runner,
        ApprovalService approvals,
        ProcessRegistry processes,
        DesktopAutomation desktop,
        ClientBridge client)
    {
        _options = options.Value;
        _guard = guard;
        _runner = runner;
        _approvals = approvals;
        _processes = processes;
        _desktop = desktop;
        _client = client;
    }

    public async Task<object?> HandleAsync(JsonElement request, CancellationToken cancellationToken)
    {
        var method = request.TryGetProperty("method", out var methodElement) ? methodElement.GetString() : null;
        JsonNode? id = request.TryGetProperty("id", out var idElement) && idElement.ValueKind is not JsonValueKind.Null
            ? JsonNode.Parse(idElement.GetRawText())
            : null;
        var parameters = request.TryGetProperty("params", out var paramsElement) ? paramsElement : default;

        if (method is null) return Error(id, -32600, "Richiesta JSON-RPC non valida: manca 'method'.");
        if (method.StartsWith("notifications/", StringComparison.Ordinal)) return null;

        try
        {
            object result = method switch
            {
                "initialize" => Initialize(parameters),
                "ping" => new { },
                "tools/list" => new { tools = ToolDefinitions() },
                "tools/call" => await CallToolAsync(parameters, cancellationToken).ConfigureAwait(false),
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

    private object Initialize(JsonElement parameters)
    {
        _client.CaptureInitialize(parameters);
        _approvals.Record("mcp_initialize",
            $"Client: {_client.ClientName ?? "sconosciuto"} {_client.ClientVersion} | protocollo {_client.ProtocolVersion} | capabilities {_client.RawCapabilities ?? "{}"}");

        return new
        {
            protocolVersion = "2025-06-18",
            capabilities = new { tools = new { listChanged = false } },
            serverInfo = new { name = "infinall-windows-agent", version = AgentVersion },
            instructions =
                $"Agente Windows con pieno accesso al PC di {Environment.UserName} ({Environment.MachineName}). " +
                $"Cartella predefinita: {_guard.Root}. Percorsi assoluti consentiti su tutti i dischi. " +
                $"Modalita' di sicurezza: {ApprovalService.ModeLabel(_approvals.Mode)}. " +
                "Per andare veloce usa un solo tool quando basta: write_file crea anche le cartelle mancanti; " +
                "run_script esegue piu' comandi PowerShell in una sola chiamata; " +
                "batch esegue piu' tool in una sola richiesta. " +
                "Usa screenshot per vedere lo schermo, mouse_click/type_text/press_keys per usare mouse e tastiera. " +
                "mcp_client_info e probe_sampling servono a verificare se il client supporta il sampling MCP."
        };
    }

    private static object Error(JsonNode? id, int code, string message) => new { jsonrpc = "2.0", id, error = new { code, message } };

    private async Task<object> CallToolAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        var name = parameters.GetProperty("name").GetString() ?? throw new InvalidOperationException("Nome del tool mancante.");
        var args = parameters.TryGetProperty("arguments", out var a) ? a : default;

        _approvals.EnsureToolAllowed(name);

        if (string.Equals(name, "batch", StringComparison.OrdinalIgnoreCase))
            return await RunBatchAsync(args, cancellationToken).ConfigureAwait(false);

        if (string.Equals(name, "screenshot", StringComparison.OrdinalIgnoreCase))
            return await ScreenshotResultAsync(args, cancellationToken).ConfigureAwait(false);

        var value = await ExecuteAsync(name, args, cancellationToken).ConfigureAwait(false);
        return new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(value, Json) } }, isError = false };
    }

    private async Task<object> ExecuteAsync(string name, JsonElement args, CancellationToken cancellationToken) => name switch
    {
        "agent_status" => AgentStatus(),
        "workspace_info" => new
        {
            defaultDirectory = _guard.Root,
            unrestrictedFileSystem = _guard.Unrestricted,
            allowAnyExecutable = _options.AllowAnyExecutable,
            requireApproval = false,
            securityMode = _approvals.Mode.ToString().ToLowerInvariant(),
            securityModeLabel = ApprovalService.ModeLabel(_approvals.Mode),
            allowedExecutables = _options.AllowAnyExecutable ? new[] { "*" } : _options.AllowedExecutables
        },
        "mcp_client_info" => _client.Summary(),
        "probe_sampling" => await ProbeSamplingAsync(args, cancellationToken).ConfigureAwait(false),
        "list_files" => ListFiles(Optional(args, "path"), OptionalBool(args, "recursive", false)),
        "read_file" => await ReadFileAsync(Required(args, "path"), cancellationToken).ConfigureAwait(false),
        "write_file" => await WriteFileAsync(Required(args, "path"), Required(args, "content"), OptionalBool(args, "append", false), cancellationToken).ConfigureAwait(false),
        "delete_path" => DeletePath(Required(args, "path")),
        "run_command" => await RunCommandAsync(args, true, cancellationToken).ConfigureAwait(false),
        "launch_process" => await RunCommandAsync(args, false, cancellationToken).ConfigureAwait(false),
        "run_script" => await RunScriptAsync(args, cancellationToken).ConfigureAwait(false),
        "open_path" => _runner.OpenPath(Required(args, "path")),
        "list_processes" => new { processes = _processes.List() },
        "stop_process" => StopProcess(Required(args, "processId")),
        "desktop_state" => _desktop.GetDesktopState(),
        "mouse_move" => await _desktop.MoveMouseAsync(RequiredInt(args, "x"), RequiredInt(args, "y"), OptionalInt(args, "durationMs", 0), cancellationToken).ConfigureAwait(false),
        "mouse_click" => await _desktop.ClickMouseAsync(Optional(args, "button"), OptionalNullableInt(args, "x"), OptionalNullableInt(args, "y"), OptionalInt(args, "clicks", 1), cancellationToken).ConfigureAwait(false),
        "mouse_scroll" => await _desktop.ScrollAsync(OptionalInt(args, "delta", -360), cancellationToken).ConfigureAwait(false),
        "type_text" => await _desktop.TypeTextAsync(Required(args, "text"), OptionalInt(args, "intervalMs", 0), OptionalBool(args, "paste", true), cancellationToken).ConfigureAwait(false),
        "press_keys" => await _desktop.PressKeysAsync(StringArray(args, "keys"), OptionalInt(args, "repeat", 1), cancellationToken).ConfigureAwait(false),
        "screenshot" => _desktop.CaptureScreenshot(Optional(args, "path"), OptionalBool(args, "includeCursor", true)),
        _ => throw new InvalidOperationException($"Tool sconosciuto: {name}")
    };

    /// <summary>Chiede al client MCP di generare una risposta con il proprio modello (sampling/createMessage).</summary>
    private async Task<object> ProbeSamplingAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var prompt = Optional(args, "prompt");
        if (string.IsNullOrWhiteSpace(prompt))
            prompt = "Rispondi esattamente con la parola PONG, senza altro testo.";

        var timeoutSeconds = Math.Clamp(OptionalInt(args, "timeoutSeconds", 60), 5, 240);
        var started = DateTimeOffset.Now;
        var declared = _client.SupportsSampling;

        var payload = new Dictionary<string, object?>
        {
            ["messages"] = new object[]
            {
                new { role = "user", content = new { type = "text", text = prompt } }
            },
            ["maxTokens"] = OptionalInt(args, "maxTokens", 64),
            ["modelPreferences"] = new { intelligencePriority = 0.3, speedPriority = 0.9, costPriority = 0.6 }
        };

        var system = Optional(args, "systemPrompt");
        if (system.Length > 0) payload["systemPrompt"] = system;

        _approvals.Record("probe_sampling", Shorten(prompt, 120));

        try
        {
            var result = await _client.SendRequestAsync("sampling/createMessage", payload, TimeSpan.FromSeconds(timeoutSeconds), cancellationToken).ConfigureAwait(false);
            return new
            {
                supported = true,
                declaredInCapabilities = declared,
                elapsedMs = (long)(DateTimeOffset.Now - started).TotalMilliseconds,
                client = _client.Summary(),
                prompt,
                response = result,
                verdict = "Il client MCP ha risposto al sampling: un ponte che usa questo modello come API e' tecnicamente possibile."
            };
        }
        catch (Exception ex)
        {
            return new
            {
                supported = false,
                declaredInCapabilities = declared,
                elapsedMs = (long)(DateTimeOffset.Now - started).TotalMilliseconds,
                client = _client.Summary(),
                prompt,
                error = ex.Message,
                verdict = declared
                    ? "Il client dichiara il sampling ma non ha completato la richiesta: vedi 'error'."
                    : "Il client non dichiara il sampling: non puo' generare risposte su richiesta del server."
            };
        }
    }

    /// <summary>Esegue in sequenza piu' tool in una sola richiesta: riduce drasticamente i tempi di attesa.</summary>
    private async Task<object> RunBatchAsync(JsonElement args, CancellationToken cancellationToken)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("batch richiede 'steps': un elenco di { tool, arguments }.");

        var stopOnError = OptionalBool(args, "stopOnError", true);
        var results = new List<object>();
        var failed = false;

        foreach (var step in steps.EnumerateArray())
        {
            var tool = step.TryGetProperty("tool", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(tool)) throw new InvalidOperationException("Ogni passo del batch richiede 'tool'.");
            var stepArgs = step.TryGetProperty("arguments", out var sa) ? sa : default;

            try
            {
                _approvals.EnsureToolAllowed(tool!);
                var value = await ExecuteAsync(tool!, stepArgs, cancellationToken).ConfigureAwait(false);
                results.Add(new { tool, ok = true, result = value });
            }
            catch (Exception ex)
            {
                failed = true;
                results.Add(new { tool, ok = false, error = ex.Message });
                if (stopOnError) break;
            }
        }

        var payload = new { steps = results.Count, completed = results, stoppedEarly = failed && stopOnError };
        return new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(payload, Json) } }, isError = failed };
    }

    /// <summary>Restituisce l'immagine direttamente nella risposta MCP, cosi' il modello la vede senza altre chiamate.</summary>
    private async Task<object> ScreenshotResultAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var shot = _desktop.CaptureScreenshot(Optional(args, "path"), OptionalBool(args, "includeCursor", true));
        var inline = OptionalBool(args, "inline", true);

        var summary = JsonSerializer.Serialize(new { shot.Path, shot.Width, shot.Height, shot.Bytes, shot.Foreground }, Json);
        if (!inline || shot.Bytes > 4_500_000)
            return new { content = new object[] { new { type = "text", text = summary } }, isError = false };

        var bytes = await File.ReadAllBytesAsync(shot.Path, cancellationToken).ConfigureAwait(false);
        return new
        {
            content = new object[]
            {
                new { type = "image", data = Convert.ToBase64String(bytes), mimeType = shot.MimeType },
                new { type = "text", text = summary }
            },
            isError = false
        };
    }

    private object AgentStatus() => new
    {
        service = "infinall-windows-agent",
        version = AgentVersion,
        defaultDirectory = _guard.Root,
        unrestrictedFileSystem = _guard.Unrestricted,
        allowAnyExecutable = _options.AllowAnyExecutable,
        desktopAutomation = true,
        lockdown = _approvals.Lockdown,
        securityMode = _approvals.Mode.ToString().ToLowerInvariant(),
        securityModeLabel = ApprovalService.ModeLabel(_approvals.Mode),
        requireApproval = false,
        runningProcesses = _processes.List().Count,
        mcpClient = _client.Summary(),
        user = Environment.UserName,
        machine = Environment.MachineName,
        os = Environment.OSVersion.VersionString
    };

    private object ListFiles(string path, bool recursive)
    {
        var root = _guard.Resolve(path);
        if (!Directory.Exists(root)) throw new InvalidOperationException($"Cartella inesistente: {path}");
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = recursive, MaxRecursionDepth = 6 };

        var entries = Directory.EnumerateFileSystemEntries(root, "*", options)
            .Take(recursive ? 4000 : 2000)
            .Select(p =>
            {
                var isDirectory = Directory.Exists(p);
                return new
                {
                    path = p,
                    type = isDirectory ? "directory" : "file",
                    sizeBytes = isDirectory ? (long?)null : SafeLength(p)
                };
            })
            .ToArray();
        return new { root, count = entries.Length, entries };
    }

    private static long? SafeLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return null; }
    }

    private async Task<object> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        var full = _guard.Resolve(path);
        if (!File.Exists(full)) throw new InvalidOperationException($"File inesistente: {path}");
        var info = new FileInfo(full);
        if (info.Length > 4_000_000) throw new InvalidOperationException("File troppo grande da leggere (limite 4 MB).");
        var text = await File.ReadAllTextAsync(full, cancellationToken).ConfigureAwait(false);
        return new { path = full, bytes = info.Length, content = text };
    }

    private async Task<object> WriteFileAsync(string path, string content, bool append, CancellationToken cancellationToken)
    {
        var full = _guard.Resolve(path);
        var exists = File.Exists(full);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var encoding = new UTF8Encoding(false);
        if (append && exists)
            await File.AppendAllTextAsync(full, content, encoding, cancellationToken).ConfigureAwait(false);
        else
            await File.WriteAllTextAsync(full, content, encoding, cancellationToken).ConfigureAwait(false);

        _approvals.Record("write_file", $"{(exists ? "Aggiornato" : "Creato")} {full}");
        return new { written = true, path = full, overwritten = exists && !append, appended = append && exists, bytes = Encoding.UTF8.GetByteCount(content) };
    }

    private object DeletePath(string path)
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
        if (isDirectory) Directory.Delete(full, recursive: true); else File.Delete(full);
        _approvals.Record("delete_path", $"Eliminato {full}");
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
        _approvals.Record(wait ? "run_command" : "launch_process", $"{executable} {string.Join(' ', commandArgs)}".Trim());
        return await _runner.RunAsync(executable, commandArgs, workingDirectory, wait, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Esegue uno script PowerShell completo: evita decine di chiamate separate.</summary>
    private async Task<object> RunScriptAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var script = Required(args, "script");
        var workingDirectory = Optional(args, "workingDirectory");
        var shell = Optional(args, "shell");
        var useCmd = shell.Equals("cmd", StringComparison.OrdinalIgnoreCase);

        _approvals.Record("run_script", Shorten(script, 160));

        if (useCmd)
            return await _runner.RunAsync("cmd", ["/d", "/c", script], workingDirectory, true, cancellationToken).ConfigureAwait(false);

        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return await _runner.RunAsync("powershell", ["-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded], workingDirectory, true, cancellationToken).ConfigureAwait(false);
    }

    private object StopProcess(string processId)
    {
        if (!int.TryParse(processId, out var id)) throw new InvalidOperationException("processId deve essere un numero.");
        return new { stopped = _processes.Stop(id), processId = id };
    }

    private static string Shorten(string value, int max) => value.Length <= max ? value : value[..max] + "...";

    private static string Required(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value))
        {
            var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
            if (!string.IsNullOrEmpty(text)) return text;
        }
        throw new InvalidOperationException($"Parametro obbligatorio mancante: {name}");
    }

    private static string Optional(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            return value.GetString() ?? string.Empty;
        return string.Empty;
    }

    private static bool OptionalBool(JsonElement element, string name, bool fallback)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) ? parsed : fallback,
            _ => fallback
        };
    }

    private static int RequiredInt(JsonElement element, string name) =>
        OptionalNullableInt(element, name) ?? throw new InvalidOperationException($"Parametro obbligatorio mancante o non numerico: {name}");

    private static int OptionalInt(JsonElement element, string name, int fallback) => OptionalNullableInt(element, name) ?? fallback;

    private static int? OptionalNullableInt(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static string[] StringArray(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value))
        {
            if (value.ValueKind == JsonValueKind.Array)
                return value.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? string.Empty : x.GetRawText()).Where(s => s.Length > 0).ToArray();
            if (value.ValueKind == JsonValueKind.String)
                return (value.GetString() ?? string.Empty).Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        throw new InvalidOperationException($"Parametro obbligatorio mancante: {name}");
    }

    private static object[] ToolDefinitions() =>
    [
        Tool("agent_status", "Stato agente, utente, PC e processi.", Schema(new { })),
        Tool("workspace_info", "Cartella predefinita e permessi sul PC.", Schema(new { })),
        Tool("mcp_client_info", "Mostra cosa dichiara il client MCP collegato: nome, protocollo e capability (sampling, roots, elicitation).", Schema(new { })),
        Tool("probe_sampling", "Test: chiede al client MCP di generare una risposta con il suo modello (sampling/createMessage) e riporta se funziona.", Schema(new
        {
            prompt = Str("Prompt di prova; vuoto = chiede di rispondere PONG."),
            systemPrompt = Str("Prompt di sistema opzionale."),
            maxTokens = Num("Token massimi della risposta (predefinito 64)."),
            timeoutSeconds = Num("Attesa massima in secondi (5-240, predefinito 60).")
        })),
        Tool("list_files", "Elenca file e cartelle di un percorso.", Schema(new
        {
            path = Str("Percorso assoluto o relativo; vuoto = cartella utente."),
            recursive = Bool("Include le sottocartelle (max 6 livelli).")
        })),
        Tool("read_file", "Legge un file di testo (max 4 MB).", Schema(new { path = Str("Percorso del file.") }, "path")),
        Tool("write_file", "Crea o sovrascrive un file, creando le cartelle mancanti.", Schema(new
        {
            path = Str("Percorso del file."),
            content = Str("Contenuto completo."),
            append = Bool("true per aggiungere in coda invece di sovrascrivere.")
        }, "path", "content")),
        Tool("delete_path", "Elimina un file o una cartella.", Schema(new { path = Str("Percorso da eliminare.") }, "path")),
        Tool("run_command", "Esegue un programma e attende i log.", CommandSchema()),
        Tool("launch_process", "Avvia un programma senza attendere.", CommandSchema()),
        Tool("run_script", "Esegue uno script PowerShell (o cmd) completo in una sola chiamata. Preferiscilo a piu' run_command.", Schema(new
        {
            script = Str("Script completo, anche su piu' righe."),
            shell = Str("powershell (predefinito) oppure cmd."),
            workingDirectory = Str("Cartella di lavoro.")
        }, "script")),
        Tool("open_path", "Apre file, cartella o programma sul desktop.", Schema(new { path = Str("Percorso da aprire.") }, "path")),
        Tool("list_processes", "Processi avviati dall'agente.", Schema(new { })),
        Tool("stop_process", "Termina un processo avviato dall'agente.", Schema(new { processId = Str("ID numerico.") }, "processId")),
        Tool("batch", "Esegue piu' tool in una sola richiesta, in ordine. Usalo per risparmiare tempo.", Schema(new
        {
            steps = new
            {
                type = "array",
                description = "Elenco ordinato di passi.",
                items = new
                {
                    type = "object",
                    properties = new { tool = Str("Nome del tool."), arguments = new { type = "object", description = "Argomenti del tool." } },
                    required = new[] { "tool" }
                }
            },
            stopOnError = Bool("true (predefinito) interrompe al primo errore.")
        }, "steps")),
        Tool("screenshot", "Cattura lo schermo e restituisce l'immagine, per vedere cosa succede sul PC.", Schema(new
        {
            path = Str("File .jpg o .png dove salvarla; vuoto = cartella temporanea."),
            includeCursor = Bool("Disegna anche il puntatore (predefinito true)."),
            inline = Bool("Restituisce l'immagine nella risposta (predefinito true).")
        })),
        Tool("desktop_state", "Posizione del cursore, finestra in primo piano e risoluzione.", Schema(new { })),
        Tool("mouse_move", "Sposta il puntatore a una coordinata dello schermo.", Schema(new
        {
            x = Num("Coordinata X."),
            y = Num("Coordinata Y."),
            durationMs = Num("Durata del movimento in ms (0 = istantaneo).")
        }, "x", "y")),
        Tool("mouse_click", "Clic del mouse, con posizione opzionale.", Schema(new
        {
            button = Str("left (predefinito), right o middle."),
            x = Num("Coordinata X opzionale."),
            y = Num("Coordinata Y opzionale."),
            clicks = Num("1 singolo, 2 doppio clic.")
        })),
        Tool("mouse_scroll", "Scorre la rotellina: valori negativi scendono.", Schema(new { delta = Num("Multipli di 120, es. -360.") })),
        Tool("type_text", "Scrive testo nella finestra attiva.", Schema(new
        {
            text = Str("Testo da scrivere."),
            paste = Bool("true (predefinito) incolla tutto subito, false scrive carattere per carattere."),
            intervalMs = Num("Pausa tra i caratteri in modalita' carattere per carattere.")
        }, "text")),
        Tool("press_keys", "Preme una combinazione di tasti, es. ctrl+s, alt+tab, enter.", Schema(new
        {
            keys = new { type = "array", items = new { type = "string" }, description = "Tasti premuti insieme, es. [\"ctrl\",\"s\"]." },
            repeat = Num("Quante volte ripetere (max 20).")
        }, "keys"))
    ];

    private static object Tool(string name, string description, object inputSchema) => new { name, description, inputSchema };
    private static object Str(string description) => new { type = "string", description };
    private static object Bool(string description) => new { type = "boolean", description };
    private static object Num(string description) => new { type = "integer", description };
    private static object Schema(object properties, params string[] required) => required.Length == 0 ? new { type = "object", properties } : new { type = "object", properties, required };
    private static object CommandSchema() => Schema(new
    {
        executable = Str("Nome o percorso completo, es. dotnet, powershell, C:\\\\percorso\\\\programma.exe."),
        args = new { type = "array", items = new { type = "string" }, description = "Argomenti, senza shell." },
        workingDirectory = Str("Cartella di lavoro.")
    }, "executable");
}
