<#
.SYNOPSIS
  Compila Infinall Windows Agent in un pacchetto Windows 11 avviabile da .exe.
#>
[CmdletBinding()]
param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",
    [bool]$SelfContained = $true
)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$artifacts = Join-Path $root "artifacts"
$desktopOut = Join-Path $artifacts "InfinallWindowsAgent"
$agentOut = Join-Path $desktopOut "agent"

& (Join-Path $PSScriptRoot "prepare-assets.ps1")
if ($LASTEXITCODE -ne 0) { throw "Preparazione degli asset non riuscita." }

if (Test-Path $desktopOut) { Remove-Item $desktopOut -Recurse -Force }
New-Item -ItemType Directory -Path $agentOut -Force | Out-Null
$selfContainedValue = if ($SelfContained) { "true" } else { "false" }

Write-Host "Compilo il server MCP..." -ForegroundColor Cyan
dotnet publish (Join-Path $root "src\Infinall.WindowsAgent\Infinall.WindowsAgent.csproj") `
    -c Release -r $Runtime --self-contained $selfContainedValue -o $agentOut -p:PublishSingleFile=false
if ($LASTEXITCODE -ne 0) { throw "Compilazione del server MCP non riuscita (codice $LASTEXITCODE)." }

Write-Host "Compilo l'app WinUI 3..." -ForegroundColor Cyan
dotnet publish (Join-Path $root "src\Infinall.WindowsAgent.Desktop\Infinall.WindowsAgent.Desktop.csproj") `
    -c Release -r $Runtime --self-contained $selfContainedValue -o $desktopOut `
    -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:PublishSingleFile=false
if ($LASTEXITCODE -ne 0) { throw "Compilazione dell'app WinUI 3 non riuscita (codice $LASTEXITCODE)." }

$exePath = Join-Path $desktopOut "Infinall.WindowsAgent.Desktop.exe"
if (-not (Test-Path $exePath)) { throw "EXE non trovato dopo la compilazione: $exePath" }

$readme = @"
INFINALL WINDOWS AGENT

1. Estrai tutto lo ZIP in una cartella, per esempio C:\InfinallWindowsAgent.
2. Apri Infinall.WindowsAgent.Desktop.exe.
3. L'agente e il tunnel si avviano automaticamente.
4. Se cloudflared manca, l'app propone di installarlo con winget.
5. Copia URL MCP e token nell'integrazione MCP di Infinall solo al primo collegamento o quando cambia l'URL temporaneo.

Il sito incorporato e' bloccato su https://app.infinall.ai.
Le operazioni MCP consentite vengono eseguite automaticamente nel workspace C:\InfinallWorkspace.
"@
Set-Content -Path (Join-Path $desktopOut "LEGGIMI.txt") -Value $readme -Encoding UTF8

$zipPath = Join-Path $artifacts "InfinallWindowsAgent-$Runtime.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path (Join-Path $desktopOut "*") -DestinationPath $zipPath

Write-Host ""
Write-Host "Build completata:" -ForegroundColor Green
Write-Host "  EXE : $exePath"
Write-Host "  ZIP : $zipPath"
