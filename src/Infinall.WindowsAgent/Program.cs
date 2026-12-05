using System.Text.Json;
using Infinall.WindowsAgent;

var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection("Agent"));
builder.Services.AddSingleton<WorkspaceGuard>();
builder.Services.AddSingleton<CommandRunner>();
builder.Services.AddSingleton<McpHandler>();

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "infinall-windows-agent" }));

app.MapPost("/mcp", async (HttpContext context, McpHandler handler, IConfiguration config) =>
{
    var configuredToken = config["Agent:AccessToken"];
    if (string.IsNullOrWhiteSpace(configuredToken) || configuredToken == "CHANGE_ME")
        return Results.Problem("Configura Agent:AccessToken prima di avviare il server.", statusCode: 503);

    var supplied = context.Request.Headers.Authorization.ToString();
    if (!supplied.Equals($"Bearer {configuredToken}", StringComparison.Ordinal))
        return Results.Unauthorized();

    JsonDocument request;
    try { request = await JsonDocument.ParseAsync(context.Request.Body); }
    catch (JsonException) { return Results.BadRequest(new { error = "Invalid JSON" }); }

    var response = await handler.HandleAsync(request.RootElement, context.RequestAborted);
    return Results.Json(response);
});

app.Run();
