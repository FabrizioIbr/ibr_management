#Requires -Version 5.1
<#
.SYNOPSIS
    Separa el spritesheet oficial de Ibri (4 columnas x 2 filas) en ocho PNG con transparencia.

.DESCRIPTION
    Detecta las columnas y filas por proyeccion de alfa, recorta cada expresion y la centra
    sobre un lienzo uniforme, alineada por la base y sin escalar. No rediseña la mascota.

.EXAMPLE
    ./Split-IbriSpritesheet.ps1 -Source ../../src/Ibr.Web/wwwroot/img/ibri/source/ibri-spritesheet.png `
        -OutputDirectory ../../src/Ibr.Web/wwwroot/img/ibri/states
#>
param(
    [Parameter(Mandatory = $true)][string]$Source,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [int]$AlphaThreshold = 16
)

Add-Type -AssemblyName System.Drawing

$sourcePath = (Resolve-Path -LiteralPath $Source).Path
$bitmap = [System.Drawing.Bitmap]::FromFile($sourcePath)
$width = [int]$bitmap.Width
$height = [int]$bitmap.Height
$rect = [System.Drawing.Rectangle]::new(0, 0, $width, $height)
$data = $bitmap.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$stride = [int]$data.Stride
$bytes = New-Object byte[] ($stride * $height)
[System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $bytes, 0, $bytes.Length)
$bitmap.UnlockBits($data)

function Get-PresenceGroups {
    param([int[]]$Presence)

    $groups = New-Object 'System.Collections.Generic.List[object]'
    $start = -1
    for ($i = 0; $i -lt $Presence.Length; $i++) {
        if ($Presence[$i] -eq 1) {
            if ($start -lt 0) { $start = $i }
        }
        elseif ($start -ge 0) {
            $end = $i - 1
            $groups.Add([int[]]@($start, $end))
            $start = -1
        }
    }
    if ($start -ge 0) {
        $end = $Presence.Length - 1
        $groups.Add([int[]]@($start, $end))
    }
    return $groups
}

$columnPresence = New-Object int[] $width
$rowPresence = New-Object int[] $height

for ($x = 0; $x -lt $width; $x++) {
    for ($y = 0; $y -lt $height; $y++) {
        if ($bytes[$y * $stride + $x * 4 + 3] -gt $AlphaThreshold) {
            $columnPresence[$x] = 1
            $rowPresence[$y] = 1
            break
        }
    }
}
for ($y = 0; $y -lt $height; $y++) {
    if ($rowPresence[$y] -eq 1) { continue }
    for ($x = 0; $x -lt $width; $x++) {
        if ($bytes[$y * $stride + $x * 4 + 3] -gt $AlphaThreshold) {
            $rowPresence[$y] = 1
            break
        }
    }
}

$columnGroups = Get-PresenceGroups -Presence $columnPresence
$rowGroups = Get-PresenceGroups -Presence $rowPresence

if ($columnGroups.Count -ne 4 -or $rowGroups.Count -ne 2) {
    throw "Se esperaban 4 columnas y 2 filas; se detectaron $($columnGroups.Count) columnas y $($rowGroups.Count) filas."
}

$names = @(
    'ibri-idle.png', 'ibri-happy.png', 'ibri-blink.png', 'ibri-speaking.png',
    'ibri-thinking.png', 'ibri-guiding.png', 'ibri-analyzing.png', 'ibri-success.png'
)

$crops = New-Object 'System.Collections.Generic.List[object]'
$maxWidth = 0
$maxHeight = 0
$index = 0

foreach ($rowGroup in $rowGroups) {
    foreach ($columnGroup in $columnGroups) {
        $minX = [int]$columnGroup[1]
        $maxX = [int]$columnGroup[0]
        $minY = [int]$rowGroup[1]
        $maxY = [int]$rowGroup[0]

        for ($y = [int]$rowGroup[0]; $y -le [int]$rowGroup[1]; $y++) {
            for ($x = [int]$columnGroup[0]; $x -le [int]$columnGroup[1]; $x++) {
                if ($bytes[$y * $stride + $x * 4 + 3] -le $AlphaThreshold) { continue }
                if ($x -lt $minX) { $minX = $x }
                if ($x -gt $maxX) { $maxX = $x }
                if ($y -lt $minY) { $minY = $y }
                if ($y -gt $maxY) { $maxY = $y }
            }
        }

        $cropWidth = $maxX - $minX + 1
        $cropHeight = $maxY - $minY + 1
        if ($cropWidth -gt $maxWidth) { $maxWidth = $cropWidth }
        if ($cropHeight -gt $maxHeight) { $maxHeight = $cropHeight }

        $crop = $bitmap.Clone(
            [System.Drawing.Rectangle]::new($minX, $minY, $cropWidth, $cropHeight),
            [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)

        $crops.Add([pscustomobject]@{
            Name   = $names[$index]
            Bitmap = $crop
            Width  = $cropWidth
            Height = $cropHeight
        })
        $index++
    }
}

$padding = [Math]::Max(12, [int]([Math]::Max($maxWidth, $maxHeight) * 0.06))
$canvasWidth = $maxWidth + ($padding * 2)
$canvasHeight = $maxHeight + ($padding * 2)

$outputPath = [System.IO.Path]::GetFullPath($OutputDirectory)
[System.IO.Directory]::CreateDirectory($outputPath) | Out-Null

foreach ($crop in $crops) {
    $canvas = New-Object System.Drawing.Bitmap($canvasWidth, $canvasHeight, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($canvas)
    try {
        $graphics.Clear([System.Drawing.Color]::Transparent)
        $graphics.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
        $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half

        $destX = [int][Math]::Floor(($canvasWidth - $crop.Width) / 2)
        $destY = $canvasHeight - $padding - $crop.Height
        $graphics.DrawImage($crop.Bitmap, $destX, $destY, $crop.Width, $crop.Height)
    }
    finally {
        $graphics.Dispose()
    }

    $target = Join-Path $outputPath $crop.Name
    $canvas.Save($target, [System.Drawing.Imaging.ImageFormat]::Png)
    $canvas.Dispose()
    $crop.Bitmap.Dispose()
}

$bitmap.Dispose()

Write-Output "Generados $($crops.Count) recursos en $outputPath ($canvasWidth x $canvasHeight)."
