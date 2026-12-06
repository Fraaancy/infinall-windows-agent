<#
.SYNOPSIS
  Compila Infinall Windows Agent in un pacchetto Windows 11 avviabile da .exe.
#>
[CmdletBinding()]
param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",
    [bool]$SelfContained = $true,
    [string]$Version = "0.1.0"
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
    -c Release -r $Runtime --self-contained $selfContainedValue -o $agentStage -p:PublishSingleFile=false -p:Version=$Version
if ($LASTEXITCODE -ne 0) { throw "Compilazione del server MCP non riuscita (codice $LASTEXITCODE)." }

Write-Host "Compilo l'app WinUI 3..." -ForegroundColor Cyan
dotnet publish (Join-Path $root "src\Infinall.WindowsAgent.Desktop\Infinall.WindowsAgent.Desktop.csproj") `
    -c Release -r $Runtime --self-contained $selfContainedValue -o $desktopOut `
    -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:PublishSingleFile=false -p:Version=$Version
if ($LASTEXITCODE -ne 0) { throw "Compilazione dell'app WinUI 3 non riuscita (codice $LASTEXITCODE)." }

# L'agente va copiato DOPO la pubblicazione dell'app, cosi' nessun passaggio lo sovrascrive.
$agentOut = Join-Path $desktopOut "agent"
New-Item -ItemType Directory -Path $agentOut -Force | Out-Null
Copy-Item -Path (Join-Path $agentStage "*") -Destination $agentOut -Recurse -Force
Remove-Item $agentStage -Recurse -Force

# Include una versione corrente e controllata di ngrok. L'app le da' precedenza rispetto
# alle vecchie copie installate da winget/Store, risolvendo l'errore --url/--domain.
if ($Runtime -eq "win-x64") {
    $ngrokZip = Join-Path $artifacts "ngrok-v3.zip"
    $ngrokStage = Join-Path $artifacts "ngrok-stage"
    if (Test-Path $ngrokStage) { Remove-Item $ngrokStage -Recurse -Force }
    New-Item -ItemType Directory -Path $ngrokStage -Force | Out-Null
    Write-Host "Scarico ngrok v3 per Windows x64..." -ForegroundColor Cyan
    Invoke-WebRequest -Uri "https://bin.equinox.io/c/bNyj1mQVY4c/ngrok-v3-stable-windows-amd64.zip" -OutFile $ngrokZip
    Expand-Archive -Path $ngrokZip -DestinationPath $ngrokStage -Force
    $ngrokExe = Get-ChildItem $ngrokStage -Filter ngrok.exe -Recurse | Select-Object -First 1
    if (-not $ngrokExe) { throw "ngrok.exe non trovato nel pacchetto ufficiale." }
    Copy-Item $ngrokExe.FullName (Join-Path $desktopOut "ngrok.exe") -Force
    Remove-Item $ngrokZip -Force
    Remove-Item $ngrokStage -Recurse -Force
}

$exePath = Join-Path $desktopOut "Infinall.WindowsAgent.Desktop.exe"
$agentExe = Join-Path $agentOut "Infinall.WindowsAgent.exe"
$bundledNgrok = Join-Path $desktopOut "ngrok.exe"
if (-not (Test-Path $exePath)) { throw "EXE dell'app non trovato dopo la compilazione: $exePath" }
if (-not (Test-Path $agentExe)) { throw "EXE dell'agente MCP non trovato nel pacchetto: $agentExe" }
if (-not (Test-Path (Join-Path $agentOut "appsettings.json"))) { throw "appsettings.json dell'agente mancante nel pacchetto." }
if ($Runtime -eq "win-x64" -and -not (Test-Path $bundledNgrok)) { throw "ngrok.exe mancante nel pacchetto." }

$readme = @"
INFINALL WINDOWS AGENT $Version

Installa il programma usando InfinallWindowsAgent-Setup-x64.exe dalla sezione Releases di GitHub.
Il programma compare nel menu Start e in App installate di Windows.
Agente MCP e tunnel ngrok si avviano automaticamente quando apri l'app.
URL MCP e chiave restano fissi e sono salvati in %LOCALAPPDATA%\InfinallWindowsAgent.
"@
Set-Content -Path (Join-Path $desktopOut "LEGGIMI.txt") -Value $readme -Encoding UTF8

$zipPath = Join-Path $artifacts "InfinallWindowsAgent-$Runtime.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path (Join-Path $desktopOut "*") -DestinationPath $zipPath

Write-Host ""
Write-Host "Build completata:" -ForegroundColor Green
Write-Host "  EXE    : $exePath"
Write-Host "  Agente : $agentExe"
Write-Host "  ngrok  : $bundledNgrok"
Write-Host "  ZIP    : $zipPath"
