<#
.SYNOPSIS
  Avvia l'agente MCP locale con la configurazione Local e apre il pannello di controllo.
#>
[CmdletBinding()]
param(
    [switch]$NoBrowser
)

$ErrorActionPreference = "Stop"

$projectPath = Join-Path $PSScriptRoot "..\src\Infinall.WindowsAgent"
$settingsPath = Join-Path $projectPath "appsettings.Local.json"

if (-not (Test-Path $settingsPath)) {
    throw "appsettings.Local.json mancante. Esegui prima .\scripts\setup.ps1"
}

$settings = Get-Content $settingsPath -Raw | ConvertFrom-Json
$panelPort = if ($settings.Agent.PanelPort) { $settings.Agent.PanelPort } else { 4877 }

if (-not $NoBrowser) {
    Start-Job -ScriptBlock {
        param($port)
        Start-Sleep -Seconds 4
        Start-Process "http://127.0.0.1:$port/"
    } -ArgumentList $panelPort | Out-Null
}

Write-Host "Avvio dell'agente. Pannello: http://127.0.0.1:$panelPort/" -ForegroundColor Cyan
dotnet run --project $projectPath --environment Local
