[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$assets = Join-Path $root "src\Infinall.WindowsAgent.Desktop\Assets"
New-Item -ItemType Directory -Path $assets -Force | Out-Null

$png = Join-Path $assets "infinall-mark.png"
$ico = Join-Path $assets "infinall-mark.ico"

# L'asset allegato dall'utente corrisponde al marchio ufficiale esposto dall'app Infinall.
# La build lo recupera dal dominio dell'app per evitare di conservare dati binari nel repository.
$logoCandidates = @(
    "https://app.infinall.ai/icon.png",
    "https://app.infinall.ai/favicon.ico",
    "https://infinall.ai/icon.png"
)

if (-not (Test-Path $png)) {
    Write-Host "Scarico il logo Infinall..." -ForegroundColor Cyan
    Add-Type -AssemblyName System.Drawing
    $downloaded = $false

    foreach ($logoUrl in $logoCandidates) {
        $temporary = Join-Path $assets "infinall-download.tmp"
        try {
            Invoke-WebRequest -Uri $logoUrl -OutFile $temporary -UseBasicParsing
            $source = [System.Drawing.Image]::FromFile($temporary)
            try {
                $bitmap = New-Object System.Drawing.Bitmap 256, 256
                $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
                try {
                    $graphics.Clear([System.Drawing.Color]::Transparent)
                    $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                    $graphics.DrawImage($source, 0, 0, 256, 256)
                    $bitmap.Save($png, [System.Drawing.Imaging.ImageFormat]::Png)
                } finally {
                    $graphics.Dispose()
                    $bitmap.Dispose()
                }
            } finally {
                $source.Dispose()
            }
            $downloaded = $true
            break
        } catch {
            Write-Host "Asset non disponibile da $logoUrl, provo il successivo..." -ForegroundColor Yellow
        } finally {
            if (Test-Path $temporary) { Remove-Item $temporary -Force }
        }
    }

    if (-not $downloaded) {
        throw "Impossibile scaricare il logo Infinall. Aggiungi Assets\infinall-mark.png prima della build."
    }
}

if (-not (Test-Path $ico)) {
    Write-Host "Creo l'icona Windows..." -ForegroundColor Cyan
    Add-Type -AssemblyName System.Drawing
    $source = [System.Drawing.Image]::FromFile($png)
    try {
        $bitmap = New-Object System.Drawing.Bitmap 256, 256
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.Clear([System.Drawing.Color]::Transparent)
            $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $graphics.DrawImage($source, 0, 0, 256, 256)
            $icon = [System.Drawing.Icon]::FromHandle($bitmap.GetHicon())
            try {
                $stream = [System.IO.File]::Create($ico)
                try { $icon.Save($stream) } finally { $stream.Dispose() }
            } finally { $icon.Dispose() }
        } finally {
            $graphics.Dispose()
            $bitmap.Dispose()
        }
    } finally {
        $source.Dispose()
    }
}

Write-Host "Asset pronti: $assets" -ForegroundColor Green
