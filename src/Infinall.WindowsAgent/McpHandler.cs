using System.Text.Json;

namespace Infinall.WindowsAgent;

public sealed class McpHandler
{
    private readonly WorkspaceGuard _guard;
    private readonly CommandRunner _runner;
    public McpHandler(WorkspaceGuard guard, CommandRunner runner) { _guard = guard; _runner = runner; }

    public async Task<object> HandleAsync(JsonElement request, CancellationToken ct)
    {
        var id = request.TryGetProperty("id", out var idElement) ? idElement.Clone() : default;
        var method = request.GetProperty("method").GetString();
        try
        {
            object result = method switch
            {
                "initialize" => new { protocolVersion = "2025-03-26", capabilities = new { tools = new { } }, serverInfo = new { name = "infinall-windows-agent", version = "0.1.0" } },
                "notifications/initialized" => new { },
                "tools/list" => new { tools = ToolDefinitions() },
                "tools/call" => await CallToolAsync(request.GetProperty("params"), ct),
                _ => throw new InvalidOperationException($"Metodo MCP non supportato: {method}")
            };
            return new { jsonrpc = "2.0", id, result };
        }
        catch (Exception ex)
        {
            return new { jsonrpc = "2.0", id, error = new { code = -32000, message = ex.Message } };
        }
    }

    private async Task<object> CallToolAsync(JsonElement parameters, CancellationToken ct)
    {
        var name = parameters.GetProperty("name").GetString();
        var args = parameters.TryGetProperty("arguments", out var a) ? a : default;
        object value = name switch
        {
            "workspace_info" => new { root = _guard.Root },
            "list_files" => ListFiles(GetString(args, "path", "")),
            "read_file" => await File.ReadAllTextAsync(_guard.Resolve(GetString(args, "path")), ct),
            "write_file" => await WriteFileAsync(GetString(args, "path"), GetString(args, "content"), ct),
            "run_command" => await RunCommandAsync(args, true, ct),
            "launch_process" => await RunCommandAsync(args, false, ct),
            _ => throw new InvalidOperationException($"Tool sconosciuto: {name}")
        };
        return new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(value) } }, isError = false };
    }

    private object ListFiles(string path)
    {
        var root = _guard.Resolve(path);
        if (!Directory.Exists(root)) return Array.Empty<object>();
        return Directory.EnumerateFileSystemEntries(root).Take(1000).Select(p => new
        {
            path = Path.GetRelativePath(_guard.Root, p),
            type = Directory.Exists(p) ? "directory" : "file"
        }).ToArray();
    }

    private async Task<object> WriteFileAsync(string path, string content, CancellationToken ct)
    {
        var full = _guard.Resolve(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllTextAsync(full, content, ct);
        return new { written = true, path, bytes = System.Text.Encoding.UTF8.GetByteCount(content) };
    }

    private Task<object> RunCommandAsync(JsonElement args, bool wait, CancellationToken ct)
    {
        var executable = GetString(args, "executable");
        var cwd = GetString(args, "workingDirectory", "");
        var commandArgs = args.TryGetProperty("args", out var array)
            ? array.EnumerateArray().Select(x => x.GetString() ?? "").ToArray()
            : Array.Empty<string>();
        return _runner.RunAsync(executable, commandArgs, cwd, wait, ct);
    }

    private static string GetString(JsonElement element, string name, string? fallback = null)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)) return value.GetString() ?? "";
        return fallback ?? throw new InvalidOperationException($"Parametro obbligatorio mancante: {name}");
    }

    private static object[] ToolDefinitions() =>
    [
        Tool("workspace_info", "Mostra il workspace autorizzato.", new { type = "object", properties = new { } }),
        Tool("list_files", "Elenca file e cartelle nel workspace.", Schema(new { path = Str() })),
        Tool("read_file", "Legge un file UTF-8 nel workspace.", Schema(new { path = Str() }, "path")),
        Tool("write_file", "Crea o sostituisce un file nel workspace.", Schema(new { path = Str(), content = Str() }, "path", "content")),
        Tool("run_command", "Esegue un comando consentito nel workspace e restituisce i log.", CommandSchema()),
        Tool("launch_process", "Avvia un processo consentito senza attenderne la chiusura.", CommandSchema())
    ];

    private static object Tool(string name, string description, object inputSchema) => new { name, description, inputSchema };
    private static object Str() => new { type = "string" };
    private static object Schema(object properties, params string[] required) => new { type = "object", properties, required };
    private static object CommandSchema() => Schema(new { executable = Str(), args = new { type = "array", items = Str() }, workingDirectory = Str() }, "executable");
}
