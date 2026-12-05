namespace Infinall.WindowsAgent;

public sealed class AgentOptions
{
    public string Workspace { get; set; } = @"C:\InfinallWorkspace";
    public string AccessToken { get; set; } = "CHANGE_ME";

    /// <summary>Porta esposta tramite il tunnel HTTPS. Serve solo /mcp e /health.</summary>
    public int McpPort { get; set; } = 4876;

    /// <summary>Porta del pannello locale. Non va mai esposta al tunnel.</summary>
    public int PanelPort { get; set; } = 4877;

    public int CommandTimeoutSeconds { get; set; } = 300;
    public int MaxOutputCharacters { get; set; } = 100_000;

    /// <summary>Secondi di attesa di un'approvazione dal pannello prima del rifiuto automatico.</summary>
    public int ApprovalTimeoutSeconds { get; set; } = 180;

    /// <summary>Se false l'agente esegue tutto senza chiedere. Sconsigliato.</summary>
    public bool RequireApproval { get; set; } = true;

    public string[] AutoApprovedTools { get; set; } =
    [
        "agent_status", "workspace_info", "list_files", "read_file", "list_processes", "stop_process"
    ];

    public string[] AllowedExecutables { get; set; } =
    [
        "dotnet", "git", "node", "npm", "npx", "python", "py", "pwsh", "powershell", "msbuild"
    ];
}
