using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Infinall.WindowsAgent;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection("Agent"));
builder.Services.AddSingleton<AuditLog>();
builder.Services.AddSingleton<ApprovalService>();
builder.Services.AddSingleton<ProcessRegistry>();
builder.Services.AddSingleton<WorkspaceGuard>();
builder.Services.AddSingleton<CommandRunner>();
builder.Services.AddSingleton<DesktopAutomation>();
builder.Services.AddSingleton<ClientBridge>();
builder.Services.AddSingleton<McpHandler>();

var app = builder.Build();
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var agentOptions = app.Services.GetRequiredService<IOptions<AgentOptions>>().Value;

// Separa le due porte: il tunnel pubblica solo la porta MCP, il pannello resta privato.
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? "/";
    var isMcpPort = context.Connection.LocalPort == agentOptions.McpPort;
    var isMcpPath = path.StartsWith("/mcp", StringComparison.OrdinalIgnoreCase);
    var isHealthPath = path.StartsWith("/health", StringComparison.OrdinalIgnoreCase);

    if (isMcpPort && !isMcpPath && !isHealthPath)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    if (!isMcpPort)
    {
        if (isMcpPath)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var remote = context.Connection.RemoteIpAddress;
        if (remote is not null && !IPAddress.IsLoopback(remote))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
    }

    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", (ApprovalService approvals) => Results.Ok(new
{
    status = "ok",
    service = "infinall-windows-agent",
    lockdown = approvals.Lockdown
}));

// Canale SSE persistente: permette al server di inviare richieste al client (es. sampling).
app.MapGet("/mcp", async Task<IResult> (HttpContext context, ClientBridge bridge) =>
{
    var token = agentOptions.AccessToken;
    if (string.IsNullOrWhiteSpace(token) || !IsAuthorized(context, token))
        return Results.Unauthorized();

    var accept = context.Request.Headers.Accept.ToString();
    if (!accept.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
        return Results.Json(
            new { error = "Usa POST JSON-RPC, oppure GET con Accept: text/event-stream per aprire il canale." },
            statusCode: StatusCodes.Status405MethodNotAllowed);

    return await OpenListeningStreamAsync(context, bridge);
});

app.MapPost("/mcp", async Task<IResult> (HttpContext context, McpHandler handler, AuditLog audit, ClientBridge bridge) =>
{
    var token = agentOptions.AccessToken;
    if (string.IsNullOrWhiteSpace(token) || token == "CHANGE_ME" || token.Length < 24)
        return Results.Problem("Configura Agent:AccessToken con un valore casuale di almeno 24 caratteri.", statusCode: StatusCodes.Status503ServiceUnavailable);

    if (!IsAuthorized(context, token))
    {
        audit.Add("auth", "Richiesta rifiutata: token mancante o errato", "denied");
        return Results.Unauthorized();
    }

    JsonDocument document;
    try
    {
        document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
    }
    catch (JsonException)
    {
        return Results.BadRequest(new { error = "JSON non valido." });
    }

    using (document)
    {
        var root = document.RootElement;

        // Risposte del client alle richieste inviate dal server (sampling, roots, ...).
        if (TryHandleClientResponses(root, bridge))
            return Results.StatusCode(StatusCodes.Status202Accepted);

        var wantsStream = context.Request.Headers.Accept.ToString()
            .Contains("text/event-stream", StringComparison.OrdinalIgnoreCase);

        if (wantsStream)
            return await HandleStreamingAsync(context, handler, bridge, root, jsonOptions);

        if (root.ValueKind == JsonValueKind.Array)
        {
            var responses = new List<object>();
            foreach (var element in root.EnumerateArray())
            {
                var item = await handler.HandleAsync(element, context.RequestAborted);
                if (item is not null) responses.Add(item);
            }

            return responses.Count == 0
                ? Results.StatusCode(StatusCodes.Status202Accepted)
                : JsonResponse(responses, jsonOptions);
        }

        var response = await handler.HandleAsync(root, context.RequestAborted);
        return response is null
            ? Results.StatusCode(StatusCodes.Status202Accepted)
            : JsonResponse(response, jsonOptions);
    }
});

// Pannello locale: visibile solo sulla porta privata.
app.MapGet("/panel/state", (ApprovalService approvals, AuditLog audit, ProcessRegistry processes, WorkspaceGuard guard, ClientBridge bridge) => Results.Ok(new
{
    workspace = guard.Root,
    lockdown = approvals.Lockdown,
    mode = approvals.Mode.ToString().ToLowerInvariant(),
    modeLabel = ApprovalService.ModeLabel(approvals.Mode),
    requireApproval = agentOptions.RequireApproval,
    mcpPort = agentOptions.McpPort,
    panelPort = agentOptions.PanelPort,
    tokenConfigured = agentOptions.AccessToken is not (null or "CHANGE_ME") && agentOptions.AccessToken.Length >= 24,
    mcpClient = bridge.Summary(),
    pending = approvals.Pending,
    processes = processes.List(),
    audit = audit.Recent()
}));

app.MapPost("/panel/approvals/{id}/approve", (string id, ApprovalService approvals) =>
    approvals.Resolve(id, true) ? Results.Ok(new { resolved = true }) : Results.NotFound());

app.MapPost("/panel/approvals/{id}/reject", (string id, ApprovalService approvals) =>
    approvals.Resolve(id, false) ? Results.Ok(new { resolved = true }) : Results.NotFound());

app.MapPost("/panel/lockdown", (LockdownRequest request, ApprovalService approvals) =>
{
    approvals.SetLockdown(request.Enabled);
    return Results.Ok(new { lockdown = approvals.Lockdown });
});

app.MapPost("/panel/mode", (ModeRequest request, ApprovalService approvals) =>
{
    if (!Enum.TryParse<AgentMode>(request.Mode, ignoreCase: true, out var mode))
        return Results.BadRequest(new { error = "Modalita' non valida. Usa free, prudent, blocked o paused." });

    approvals.SetMode(mode);
    return Results.Ok(new { mode = approvals.Mode.ToString().ToLowerInvariant(), label = ApprovalService.ModeLabel(approvals.Mode) });
});

app.MapPost("/panel/processes/stop-all", (ProcessRegistry processes, AuditLog audit) =>
{
    var stopped = processes.StopAll();
    audit.Add("stop_all", $"Processi terminati dal pannello: {stopped}", "ok");
    return Results.Ok(new { stopped });
});

app.MapPost("/panel/processes/{processId:int}/stop", (int processId, ProcessRegistry processes, AuditLog audit) =>
{
    var stopped = processes.Stop(processId);
    audit.Add("stop_process", $"Richiesta di arresto del processo {processId}", stopped ? "ok" : "denied");
    return Results.Ok(new { stopped, processId });
});

var guard = app.Services.GetRequiredService<WorkspaceGuard>();
app.Logger.LogInformation("Workspace autorizzato: {Workspace}", guard.Root);
app.Logger.LogInformation("Endpoint MCP locale: http://127.0.0.1:{Port}/mcp", agentOptions.McpPort);
app.Logger.LogInformation("Pannello di controllo: http://127.0.0.1:{Port}/", agentOptions.PanelPort);

app.Run();

static bool IsAuthorized(HttpContext context, string token)
{
    var header = context.Request.Headers.Authorization.ToString();
    const string prefix = "Bearer ";

    if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        return false;

    var supplied = Encoding.UTF8.GetBytes(header[prefix.Length..].Trim());
    var expected = Encoding.UTF8.GetBytes(token);
    return CryptographicOperations.FixedTimeEquals(supplied, expected);
}

static IResult JsonResponse(object value, JsonSerializerOptions options, int statusCode = StatusCodes.Status200OK) =>
    Results.Text(JsonSerializer.Serialize(value, options), "application/json; charset=utf-8", Encoding.UTF8, statusCode);

// Il client risponde alle richieste del server con un POST normale: qui le smistiamo.
static bool TryHandleClientResponses(JsonElement root, ClientBridge bridge)
{
    if (root.ValueKind == JsonValueKind.Object)
    {
        if (root.TryGetProperty("method", out _)) return false;
        if (!root.TryGetProperty("result", out _) && !root.TryGetProperty("error", out _)) return false;
        bridge.TryResolveResponse(root);
        return true;
    }

    if (root.ValueKind == JsonValueKind.Array)
    {
        var handled = false;
        foreach (var element in root.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object) return false;
            if (element.TryGetProperty("method", out _)) return false;
            if (!element.TryGetProperty("result", out _) && !element.TryGetProperty("error", out _)) return false;
            bridge.TryResolveResponse(element);
            handled = true;
        }

        return handled;
    }

    return false;
}

// Risposta in streaming: mentre il tool lavora, il server puo' inviare richieste al client.
static async Task<IResult> HandleStreamingAsync(HttpContext context, McpHandler handler, ClientBridge bridge, JsonElement root, JsonSerializerOptions options)
{
    context.Response.ContentType = "text/event-stream";
    context.Response.Headers.CacheControl = "no-cache";
    await context.Response.Body.FlushAsync(context.RequestAborted);

    var channel = Channel.CreateUnbounded<string>();
    var streamId = bridge.AddStream(channel);

    var pump = Task.Run(async () =>
    {
        try
        {
            await foreach (var message in channel.Reader.ReadAllAsync(context.RequestAborted))
            {
                await context.Response.WriteAsync($"event: message\ndata: {message}\n\n", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
            }
        }
        catch (OperationCanceledException) { }
        catch (ChannelClosedException) { }
    });

    try
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in root.EnumerateArray())
            {
                var item = await handler.HandleAsync(element, context.RequestAborted);
                if (item is not null) channel.Writer.TryWrite(JsonSerializer.Serialize(item, options));
            }
        }
        else
        {
            var response = await handler.HandleAsync(root, context.RequestAborted);
            if (response is not null) channel.Writer.TryWrite(JsonSerializer.Serialize(response, options));
        }
    }
    finally
    {
        bridge.RemoveStream(streamId);
        channel.Writer.TryComplete();
        try { await pump; } catch { }
    }

    return Results.Empty;
}

// Canale aperto su GET: resta in ascolto finche' il client non chiude.
static async Task<IResult> OpenListeningStreamAsync(HttpContext context, ClientBridge bridge)
{
    context.Response.ContentType = "text/event-stream";
    context.Response.Headers.CacheControl = "no-cache";
    await context.Response.Body.FlushAsync(context.RequestAborted);

    var channel = Channel.CreateUnbounded<string>();
    var streamId = bridge.AddStream(channel);

    try
    {
        while (!context.RequestAborted.IsCancellationRequested)
        {
            string? message = null;
            try
            {
                using var waiting = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                waiting.CancelAfter(TimeSpan.FromSeconds(20));
                message = await channel.Reader.ReadAsync(waiting.Token);
            }
            catch (OperationCanceledException)
            {
                if (context.RequestAborted.IsCancellationRequested) break;
            }

            if (message is null)
                await context.Response.WriteAsync(": keep-alive\n\n", context.RequestAborted);
            else
                await context.Response.WriteAsync($"event: message\ndata: {message}\n\n", context.RequestAborted);

            await context.Response.Body.FlushAsync(context.RequestAborted);
        }
    }
    catch (OperationCanceledException) { }
    catch (ChannelClosedException) { }
    finally
    {
        bridge.RemoveStream(streamId);
    }

    return Results.Empty;
}

internal sealed record LockdownRequest(bool Enabled);
internal sealed record ModeRequest(string Mode);
