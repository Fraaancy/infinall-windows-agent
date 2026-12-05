namespace Infinall.WindowsAgent;

public sealed class AgentOptions
{
    public string Workspace { get; set; } = @"C:\InfinallWorkspace";
    public string AccessToken { get; set; } = "CHANGE_ME";
    public int CommandTimeoutSeconds { get; set; } = 300;
    public int MaxOutputCharacters { get; set; } = 100_000;
    public string[] AllowedExecutables { get; set; } =
    [
        "dotnet", "git", "node", "npm", "npx", "python", "py", "powershell", "pwsh"
    ];
}
