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

# Genera un vero ICO Windows multi-risoluzione. Icon.FromHandle produceva un solo frame
# e Windows lo ridimensionava male nella barra delle applicazioni.
$icoBuilder = @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class InfinallIconBuilder
{
    public static void Build(string sourcePath, string targetPath)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var frames = new List<byte[]>();

        using (var source = Image.FromFile(sourcePath))
        {
            foreach (int size in sizes)
            {
                using (var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb))
                using (var graphics = Graphics.FromImage(bitmap))
                using (var stream = new MemoryStream())
                {
                    graphics.Clear(Color.Transparent);
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.CompositingQuality = CompositingQuality.HighQuality;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.SmoothingMode = SmoothingMode.HighQuality;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.DrawImage(source, new Rectangle(0, 0, size, size));
                    bitmap.Save(stream, ImageFormat.Png);
                    frames.Add(stream.ToArray());
                }
            }
        }

        using (var file = File.Create(targetPath))
        using (var writer = new BinaryWriter(file))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)sizes.Length);

            int offset = 6 + (16 * sizes.Length);
            for (int i = 0; i < sizes.Length; i++)
            {
                writer.Write((byte)(sizes[i] == 256 ? 0 : sizes[i]));
                writer.Write((byte)(sizes[i] == 256 ? 0 : sizes[i]));
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write((uint)frames[i].Length);
                writer.Write((uint)offset);
                offset += frames[i].Length;
            }

            foreach (byte[] frame in frames)
                writer.Write(frame);
        }
    }
}
'@

Add-Type -TypeDefinition $icoBuilder -ReferencedAssemblies System.Drawing
Write-Host "Creo l'icona Windows multi-risoluzione..." -ForegroundColor Cyan
[InfinallIconBuilder]::Build($png, $ico)

Write-Host "Asset pronti: $assets" -ForegroundColor Green
