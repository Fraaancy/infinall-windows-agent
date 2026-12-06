using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

app.MapGet("/mcp", () => Results.Json(
    new { error = "Questo endpoint accetta solo richieste POST JSON-RPC." },
    statusCode: StatusCodes.Status405MethodNotAllowed));

app.MapPost("/mcp", async (HttpContext context, McpHandler handler, AuditLog audit) =>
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
                : await WriteAsync(context, responses, jsonOptions);
        }

        var response = await handler.HandleAsync(root, context.RequestAborted);
        return response is null
            ? Results.StatusCode(StatusCodes.Status202Accepted)
            : await WriteAsync(context, response, jsonOptions);
    }
});

// Pannello locale: visibile solo sulla porta privata.
app.MapGet("/panel/state", (ApprovalService approvals, AuditLog audit, ProcessRegistry processes, WorkspaceGuard guard) => Results.Ok(new
{
    workspace = guard.Root,
    lockdown = approvals.Lockdown,
    requireApproval = agentOptions.RequireApproval,
    mcpPort = agentOptions.McpPort,
    panelPort = agentOptions.PanelPort,
    tokenConfigured = agentOptions.AccessToken is not (null or "CHANGE_ME") && agentOptions.AccessToken.Length >= 24,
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

static async Task<IResult> WriteAsync(HttpContext context, object payload, JsonSerializerOptions options)
{
    var json = JsonSerializer.Serialize(payload, options);
    var accept = context.Request.Headers.Accept.ToString();

    if (accept.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        await context.Response.WriteAsync($"event: message\ndata: {json}\n\n", context.RequestAborted);
    }
    else
    {
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(json, context.RequestAborted);
    }

    return Results.Empty;
}

internal sealed record LockdownRequest(bool Enabled);
