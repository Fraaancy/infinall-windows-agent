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
$agentStage = Join-Path $artifacts "agent-stage"

& (Join-Path $PSScriptRoot "prepare-assets.ps1")

foreach ($dir in @($desktopOut, $agentStage)) {
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
}
New-Item -ItemType Directory -Path $agentStage -Force | Out-Null
$selfContainedValue = if ($SelfContained) { "true" } else { "false" }

Write-Host "Compilo il server MCP..." -ForegroundColor Cyan
dotnet publish (Join-Path $root "src\Infinall.WindowsAgent\Infinall.WindowsAgent.csproj") `
    -c Release -r $Runtime --self-contained $selfContainedValue -o $agentStage -p:PublishSingleFile=false
if ($LASTEXITCODE -ne 0) { throw "Compilazione del server MCP non riuscita (codice $LASTEXITCODE)." }

Write-Host "Compilo l'app WinUI 3..." -ForegroundColor Cyan
dotnet publish (Join-Path $root "src\Infinall.WindowsAgent.Desktop\Infinall.WindowsAgent.Desktop.csproj") `
    -c Release -r $Runtime --self-contained $selfContainedValue -o $desktopOut `
    -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:PublishSingleFile=false
if ($LASTEXITCODE -ne 0) { throw "Compilazione dell'app WinUI 3 non riuscita (codice $LASTEXITCODE)." }

# L'agente va copiato DOPO la pubblicazione dell'app, cosi' nessun passaggio lo sovrascrive o lo cancella.
$agentOut = Join-Path $desktopOut "agent"
New-Item -ItemType Directory -Path $agentOut -Force | Out-Null
Copy-Item -Path (Join-Path $agentStage "*") -Destination $agentOut -Recurse -Force
Remove-Item $agentStage -Recurse -Force

$exePath = Join-Path $desktopOut "Infinall.WindowsAgent.Desktop.exe"
$agentExe = Join-Path $agentOut "Infinall.WindowsAgent.exe"
if (-not (Test-Path $exePath)) { throw "EXE dell'app non trovato dopo la compilazione: $exePath" }
if (-not (Test-Path $agentExe)) { throw "EXE dell'agente MCP non trovato nel pacchetto: $agentExe" }
if (-not (Test-Path (Join-Path $agentOut "appsettings.json"))) { throw "appsettings.json dell'agente mancante nel pacchetto." }

$readme = @"
INFINALL WINDOWS AGENT

1. Estrai TUTTO lo ZIP in una cartella fissa, per esempio C:\InfinallWindowsAgent.
   Non avviare l'exe da dentro lo ZIP e non separarlo dalla cartella 'agent'.
2. Apri Infinall.WindowsAgent.Desktop.exe.
3. Agente MCP e tunnel ngrok si avviano da soli. La prima volta l'app chiede
   l'authtoken ngrok e il tuo dominio statico (dashboard.ngrok.com/domains).
4. URL MCP e chiave sono fissi: li trovi nel pulsante 'Connessione MCP' in basso a sinistra.

Se qualcosa non parte: Connessione MCP -> Apri registro.
Il registro si trova in %LOCALAPPDATA%\InfinallWindowsAgent\desktop.log
"@
Set-Content -Path (Join-Path $desktopOut "LEGGIMI.txt") -Value $readme -Encoding UTF8

$zipPath = Join-Path $artifacts "InfinallWindowsAgent-$Runtime.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path (Join-Path $desktopOut "*") -DestinationPath $zipPath

Write-Host ""
Write-Host "Build completata:" -ForegroundColor Green
Write-Host "  EXE    : $exePath"
Write-Host "  Agente : $agentExe"
Write-Host "  ZIP    : $zipPath"
