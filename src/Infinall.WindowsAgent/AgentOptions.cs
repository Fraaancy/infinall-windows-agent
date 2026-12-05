namespace Infinall.WindowsAgent;

public sealed class AgentOptions
{
    public string Workspace { get; set; } = @"C:\InfinallWorkspace";
    public string AccessToken { get; set; } = "CHANGE_ME";

    /// <summary>Porta esposta tramite il tunnel HTTPS. Serve solo /mcp e /health.</summary>
    public int McpPort { get; set; } = 4876;

    /// <summary>Porta locale diagnostica. Non viene esposta dal tunnel.</summary>
    public int PanelPort { get; set; } = 4877;

    public int CommandTimeoutSeconds { get; set; } = 300;
    public int MaxOutputCharacters { get; set; } = 100_000;

    /// <summary>L'app desktop forza false: le richieste MCP vengono eseguite automaticamente.</summary>
    public bool RequireApproval { get; set; } = false;

    public string[] AutoApprovedTools { get; set; } =
    [
        "agent_status", "workspace_info", "list_files", "read_file", "write_file", "delete_path",
        "run_command", "launch_process", "open_path", "list_processes", "stop_process"
    ];

    public string[] AllowedExecutables { get; set; } =
    [
        "dotnet", "git", "node", "npm", "npx", "python", "py", "pwsh", "powershell", "msbuild"
    ];
}
