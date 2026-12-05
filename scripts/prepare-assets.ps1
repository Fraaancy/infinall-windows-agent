[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$assets = Join-Path $root "src\Infinall.WindowsAgent.Desktop\Assets"
New-Item -ItemType Directory -Path $assets -Force | Out-Null
Add-Type -AssemblyName System.Drawing

$png = Join-Path $assets "infinall-mark.png"
$ico = Join-Path $assets "infinall-mark.ico"

$logoCandidates = @(
    "https://app.infinall.ai/icon.png",
    "https://app.infinall.ai/apple-touch-icon.png",
    "https://app.infinall.ai/favicon.png",
    "https://infinall.ai/icon.png",
    "https://infinall.ai/apple-touch-icon.png",
    "https://infinall.ai/favicon.png"
)

function Save-Normalized([System.Drawing.Image]$source, [string]$target) {
    $bitmap = New-Object System.Drawing.Bitmap 256, 256
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.Clear([System.Drawing.Color]::Transparent)
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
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

# Genera un vero ICO Windows multi-risoluzione (16..256 px) in PowerShell puro.
# Niente Add-Type: compilare C# a runtime su PowerShell 7 richiede di referenziare
# a mano assembly interni di System.Drawing che cambiano a ogni versione di .NET.
function New-MultiSizeIcon([string]$sourcePath, [string]$targetPath) {
    $sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
    $frames = New-Object 'System.Object[]' $sizes.Count

    $source = [System.Drawing.Image]::FromFile($sourcePath)
    try {
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $size = $sizes[$i]
            $bitmap = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
            $stream = New-Object System.IO.MemoryStream
            try {
                $graphics.Clear([System.Drawing.Color]::Transparent)
                $graphics.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
                $graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
                $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
                $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                $graphics.DrawImage($source, 0, 0, $size, $size)
                $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
                $frames[$i] = [byte[]]$stream.ToArray()
            } finally {
                $stream.Dispose()
                $graphics.Dispose()
                $bitmap.Dispose()
            }
        }
    } finally {
        $source.Dispose()
    }

    $file = [System.IO.File]::Create($targetPath)
    $writer = New-Object System.IO.BinaryWriter($file)
    try {
        # ICONDIR
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]$sizes.Count)

        # ICONDIRENTRY per ogni frame
        $offset = 6 + (16 * $sizes.Count)
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
            $length = ([byte[]]$frames[$i]).Length
            $writer.Write([byte]$dimension)
            $writer.Write([byte]$dimension)
            $writer.Write([byte]0)
            $writer.Write([byte]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([uint32]$length)
            $writer.Write([uint32]$offset)
            $offset += $length
        }

        # Dati PNG dei frame
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $writer.Write([byte[]]$frames[$i])
        }
    } finally {
        $writer.Dispose()
        $file.Dispose()
    }
}

# Se nel repo c'e' gia' infinall-mark.png (il logo ufficiale), viene usato cosi' com'e'.
# Altrimenti si prova a scaricarlo; se non e' disponibile si genera il marchio di riserva.
if (-not (Test-Path $png)) {
    $downloaded = $false
    foreach ($logoUrl in $logoCandidates) {
        $temporary = Join-Path $assets "infinall-download.tmp"
        try {
            Write-Host "Provo a scaricare il logo da $logoUrl" -ForegroundColor Cyan
            Invoke-WebRequest -Uri $logoUrl -OutFile $temporary -UseBasicParsing -TimeoutSec 20
            if ((Get-Item $temporary).Length -lt 500) { throw "File troppo piccolo." }
            $source = [System.Drawing.Image]::FromFile($temporary)
            try {
                # Scarta immagini troppo piccole: nella barra delle applicazioni verrebbero sgranate.
                if ($source.Width -lt 64 -or $source.Height -lt 64) { throw "Immagine troppo piccola ($($source.Width)x$($source.Height))." }
                Save-Normalized $source $png
            } finally { $source.Dispose() }
            $downloaded = $true
            Write-Host "Logo scaricato da $logoUrl" -ForegroundColor Green
            break
        } catch {
            Write-Host "Non disponibile: $($_.Exception.Message)" -ForegroundColor Yellow
        } finally {
            if (Test-Path $temporary) { Remove-Item $temporary -Force -ErrorAction SilentlyContinue }
        }
    }

    if (-not $downloaded) { New-FallbackLogo $png }
} else {
    Write-Host "Uso il logo presente nel repository: $png" -ForegroundColor Green
}

Write-Host "Creo l'icona Windows multi-risoluzione..." -ForegroundColor Cyan
New-MultiSizeIcon $png $ico

if (-not (Test-Path $ico) -or (Get-Item $ico).Length -lt 1000) {
    throw "Creazione dell'icona fallita: $ico"
}

Write-Host "Asset pronti: $assets" -ForegroundColor Green
