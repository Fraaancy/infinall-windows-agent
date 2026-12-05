<#
.SYNOPSIS
  Prepara l'agente: genera il token, crea il workspace e scrive appsettings.Local.json.
#>
[CmdletBinding()]
param(
    [string]$Workspace = "C:\InfinallWorkspace",
    [int]$McpPort = 4876,
    [int]$PanelPort = 4877
)

$ErrorActionPreference = "Stop"

$projectPath = Join-Path $PSScriptRoot "..\src\Infinall.WindowsAgent"
$settingsPath = Join-Path $projectPath "appsettings.Local.json"

if (-not (Test-Path $projectPath)) {
    throw "Progetto non trovato in $projectPath"
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "dotnet non e' installato. Installa il .NET 8 SDK e riprova."
}

New-Item -ItemType Directory -Path $Workspace -Force | Out-Null

$bytes = New-Object byte[] 48
[System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
$token = [Convert]::ToBase64String($bytes).Replace('+','-').Replace('/','_').TrimEnd('=')

$settings = [ordered]@{
    Urls  = "http://127.0.0.1:$McpPort;http://127.0.0.1:$PanelPort"
    Agent = [ordered]@{
        Workspace   = $Workspace
        AccessToken = $token
        McpPort     = $McpPort
        PanelPort   = $PanelPort
    }
}

$settings | ConvertTo-Json -Depth 5 | Set-Content -Path $settingsPath -Encoding UTF8

Write-Host ""
Write-Host "Configurazione creata." -ForegroundColor Green
Write-Host "File      : $settingsPath"
Write-Host "Workspace : $Workspace"
Write-Host "Pannello  : http://127.0.0.1:$PanelPort/"
Write-Host ""
Write-Host "Access token da incollare in Infinall:" -ForegroundColor Yellow
Write-Host $token
Write-Host ""
Write-Host "Passi successivi:"
Write-Host "  1. .\scripts\run-agent.ps1"
Write-Host "  2. .\scripts\start-tunnel.ps1"
Write-Host "  3. In Infinall aggiungi il connettore con URL <tunnel>/mcp e il token qui sopra."
