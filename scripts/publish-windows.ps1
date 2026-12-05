<#
.SYNOPSIS
  Compila l'app desktop e l'agente in una cartella pronta da copiare su Windows 11.
#>
[CmdletBinding()]
param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",
    [switch]$SelfContained
)

$ErrorActionPreference = "Stop"

$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$artifacts = Join-Path $root "artifacts"
$desktopOut = Join-Path $artifacts "InfinallWindowsAgent"
$agentOut = Join-Path $desktopOut "agent"

if (Test-Path $desktopOut) { Remove-Item $desktopOut -Recurse -Force }
New-Item -ItemType Directory -Path $agentOut -Force | Out-Null

$selfContainedValue = if ($SelfContained) { "true" } else { "false" }

Write-Host "Compilo il servizio MCP..." -ForegroundColor Cyan
dotnet publish (Join-Path $root "src\Infinall.WindowsAgent\Infinall.WindowsAgent.csproj") `
    -c Release -r $Runtime --self-contained $selfContainedValue -o $agentOut

Write-Host "Compilo l'app desktop..." -ForegroundColor Cyan
dotnet publish (Join-Path $root "src\Infinall.WindowsAgent.Desktop\Infinall.WindowsAgent.Desktop.csproj") `
    -c Release -r $Runtime --self-contained $selfContainedValue -o $desktopOut

$zipPath = Join-Path $artifacts "InfinallWindowsAgent-$Runtime.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path (Join-Path $desktopOut "*") -DestinationPath $zipPath

Write-Host ""
Write-Host "Build completata:" -ForegroundColor Green
Write-Host "  App : $desktopOut\Infinall.WindowsAgent.Desktop.exe"
Write-Host "  ZIP : $zipPath"
if (-not $SelfContained) {
    Write-Host "Nota: questa build richiede .NET 8 Desktop Runtime sul PC." -ForegroundColor Yellow
}
