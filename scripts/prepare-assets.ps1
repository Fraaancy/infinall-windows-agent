[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$assets = Join-Path $root "src\Infinall.WindowsAgent.Desktop\Assets"
New-Item -ItemType Directory -Path $assets -Force | Out-Null
Add-Type -AssemblyName System.Drawing

$png = Join-Path $assets "infinall-mark.png"
$ico = Join-Path $assets "infinall-mark.ico"

# Se Assets\infinall-mark.png esiste gia' nel repository (il logo ufficiale allegato dall'utente)
# viene usato cosi' com'e'. Altrimenti si prova a scaricarlo dal dominio dell'app e, in ultima
# istanza, si genera un marchio con lo stesso gradiente viola-arancio.
$logoCandidates = @(
    "https://app.infinall.ai/icon.png",
    "https://app.infinall.ai/apple-touch-icon.png",
    "https://app.infinall.ai/favicon.ico",
    "https://infinall.ai/icon.png",
    "https://infinall.ai/favicon.ico"
)

function Save-Normalized([System.Drawing.Image]$source, [string]$target) {
    $bitmap = New-Object System.Drawing.Bitmap 256, 256
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.Clear([System.Drawing.Color]::Transparent)
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.DrawImage($source, 0, 0, 256, 256)
        $bitmap.Save($target, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

function New-FallbackLogo([string]$target) {
    Write-Host "Genero il marchio Infinall di riserva..." -ForegroundColor Yellow
    $bitmap = New-Object System.Drawing.Bitmap 256, 256
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.Clear([System.Drawing.Color]::Transparent)
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $start = [System.Drawing.Color]::FromArgb(255, 91, 75, 255)
        $end = [System.Drawing.Color]::FromArgb(255, 255, 122, 61)
        $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            (New-Object System.Drawing.Point 0, 0), (New-Object System.Drawing.Point 256, 256), $start, $end)
        $pen = New-Object System.Drawing.Pen($brush, 34)
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
        try {
            $graphics.DrawArc($pen, 24, 56, 120, 144, 90, 180)
            $graphics.DrawArc($pen, 112, 56, 120, 144, 270, 180)
            $graphics.DrawLine($pen, 84, 72, 172, 184)
            $graphics.DrawLine($pen, 84, 184, 128, 128)
        } finally {
            $pen.Dispose()
            $brush.Dispose()
        }
        $bitmap.Save($target, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

if (-not (Test-Path $png)) {
    $downloaded = $false
    foreach ($logoUrl in $logoCandidates) {
        $temporary = Join-Path $assets "infinall-download.tmp"
        try {
            Write-Host "Provo a scaricare il logo da $logoUrl" -ForegroundColor Cyan
            Invoke-WebRequest -Uri $logoUrl -OutFile $temporary -UseBasicParsing -TimeoutSec 20
            if ((Get-Item $temporary).Length -lt 500) { throw "File troppo piccolo." }
            $source = [System.Drawing.Image]::FromFile($temporary)
            try { Save-Normalized $source $png } finally { $source.Dispose() }
            $downloaded = $true
            break
        } catch {
            Write-Host "Non disponibile: $($_.Exception.Message)" -ForegroundColor Yellow
        } finally {
            if (Test-Path $temporary) { Remove-Item $temporary -Force }
        }
    }

    if (-not $downloaded) { New-FallbackLogo $png }
}

if (-not (Test-Path $ico)) {
    Write-Host "Creo l'icona Windows..." -ForegroundColor Cyan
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
