<#
.SYNOPSIS
  Compila Infinall Windows Agent in un pacchetto Windows 11 avviabile da .exe.
.DESCRIPTION
  Produce artifacts\InfinallWindowsAgent-win-x64.zip. Dopo l'estrazione basta aprire
  Infinall.WindowsAgent.Desktop.exe. La cartella agent contiene il server MCP avviato
  automaticamente dall'app desktop.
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

if (Test-Path $desktopOut) { Remove-Item $desktopOut -Recurse -Force }
New-Item -ItemType Directory -Path $agentOut -Force | Out-Null

$selfContainedValue = if ($SelfContained) { "true" } else { "false" }

Write-Host "Compilo il server MCP..." -ForegroundColor Cyan
dotnet publish (Join-Path $root "src\Infinall.WindowsAgent\Infinall.WindowsAgent.csproj") `
    -c Release -r $Runtime --self-contained $selfContainedValue -o $agentOut `
    -p:PublishSingleFile=false
if ($LASTEXITCODE -ne 0) { throw "Compilazione del server MCP non riuscita (codice $LASTEXITCODE)." }

Write-Host "Compilo l'app WinUI 3..." -ForegroundColor Cyan
dotnet publish (Join-Path $root "src\Infinall.WindowsAgent.Desktop\Infinall.WindowsAgent.Desktop.csproj") `
    -c Release -r $Runtime --self-contained $selfContainedValue -o $desktopOut `
    -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true `
    -p:PublishSingleFile=false
if ($LASTEXITCODE -ne 0) { throw "Compilazione dell'app WinUI 3 non riuscita (codice $LASTEXITCODE)." }

$exePath = Join-Path $desktopOut "Infinall.WindowsAgent.Desktop.exe"
if (-not (Test-Path $exePath)) { throw "EXE non trovato dopo la compilazione: $exePath" }

$readme = @"
INFINALL WINDOWS AGENT

1. Estrai tutto lo ZIP in una cartella, per esempio C:\InfinallWindowsAgent.
2. Apri Infinall.WindowsAgent.Desktop.exe.
3. Premi Avvia tunnel.
4. Copia URL MCP e token nell'integrazione MCP di Infinall.

Nota: per il tunnel serve cloudflared. Se manca, installalo una volta con:
winget install --id Cloudflare.cloudflared -e

Non spostare o cancellare la cartella agent: contiene il server MCP avviato dall'app.
"@
Set-Content -Path (Join-Path $desktopOut "LEGGIMI.txt") -Value $readme -Encoding UTF8

$zipPath = Join-Path $artifacts "InfinallWindowsAgent-$Runtime.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path (Join-Path $desktopOut "*") -DestinationPath $zipPath

Write-Host ""
Write-Host "Build completata:" -ForegroundColor Green
Write-Host "  EXE : $exePath"
Write-Host "  ZIP : $zipPath"
