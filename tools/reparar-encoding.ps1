#Requires -Version 5.1
<#
.SYNOPSIS
    Repara texto doblemente codificado (mojibake) en archivos UTF-8.

.DESCRIPTION
    Sintoma tipico: donde deberia decir "sesion" con acento aparece una "A" con virgulilla
    seguida de otros simbolos raros. Ocurre cuando Windows PowerShell 5.1 lee un archivo
    UTF-8 sin BOM como si fuera ANSI y luego lo vuelve a guardar.

    El script recorre el repositorio, detecta los archivos afectados, revierte el problema
    (bytes -> Windows-1252 -> bytes -> UTF-8) y guarda una copia de cada archivo antes de
    escribirlo, siempre en UTF-8 sin BOM.

    Uso, desde la raiz del repositorio:

        powershell -ExecutionPolicy Bypass -File .\tools\reparar-encoding.ps1 -WhatIf
        powershell -ExecutionPolicy Bypass -File .\tools\reparar-encoding.ps1

    Despues:

        git diff --stat
        dotnet build

.NOTES
    Es reversible: cada archivo modificado deja copia en la carpeta que imprime al final.
    Este archivo es ASCII puro a proposito: PowerShell 5.1 no interpreta bien los .ps1
    sin BOM que contienen caracteres especiales.
#>
[CmdletBinding(SupportsShouldProcess)]
param()

$ErrorActionPreference = 'Stop'

$root   = Split-Path -Parent $PSScriptRoot
$stamp  = Get-Date -Format 'yyyyMMdd-HHmmss'
$backup = Join-Path $env:TEMP "ibr-encoding-backup-$stamp"
$latin1 = [Text.Encoding]::GetEncoding(1252)
$utf8   = New-Object System.Text.UTF8Encoding($false)

# Marcas de mojibake, construidas por codigo para no meter caracteres no ASCII en el script.
$markA = [string][char]0x00C3              # A mayuscula con tilde
$markB = ([string][char]0x00E2) + [string][char]0x20AC   # a con circunflejo + simbolo euro
$markC = [string][char]0x00C2              # A mayuscula con circunflejo
$markers = @($markA, $markB, $markC)

function Test-Mojibake([string]$Text) {
    foreach ($marker in $markers) {
        if ($Text.Contains($marker)) { return $true }
    }
    return $false
}

Set-Location $root
Write-Host "Repositorio: $root" -ForegroundColor Cyan
if ($WhatIfPreference) { Write-Host "Modo -WhatIf: no se modifica nada." -ForegroundColor Yellow }

$extensions = @('.razor', '.cs', '.md', '.json', '.css', '.js', '.sql', '.csproj', '.slnx', '.ps1')
$skip = '\\(bin|obj|\.git|node_modules)\\'

$files = Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object {
    ($extensions -contains $_.Extension.ToLowerInvariant()) -and ($_.FullName -notmatch $skip)
}

$repaired = 0
$skipped  = 0

foreach ($file in $files) {
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    if ($bytes.Length -eq 0) { continue }

    $text = [Text.Encoding]::UTF8.GetString($bytes)
    if ($text.Length -gt 0 -and $text[0] -eq [char]0xFEFF) { $text = $text.Substring(1) }

    if (-not (Test-Mojibake $text)) { continue }

    # Revertir: cada caracter del texto actual era un byte original leido como 1252.
    $fixed = [Text.Encoding]::UTF8.GetString($latin1.GetBytes($text))

    # Si sigue habiendo marcas, la reversion no es fiable en este archivo: no se toca.
    if (Test-Mojibake $fixed) {
        Write-Warning "No se pudo reparar con seguridad: $($file.Name)"
        $skipped++
        continue
    }

    $relative = $file.FullName.Substring($root.Length).TrimStart('\')
    $target   = Join-Path $backup $relative

    if ($PSCmdlet.ShouldProcess($relative, 'Reparar encoding')) {
        $dir = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        Copy-Item -LiteralPath $file.FullName -Destination $target -Force
        [IO.File]::WriteAllText($file.FullName, $fixed, $utf8)
        Write-Host "  reparado  $relative" -ForegroundColor Green
        $repaired++
    }
}

Write-Host ""
Write-Host "Archivos reparados: $repaired" -ForegroundColor Cyan
if ($skipped -gt 0) { Write-Host "Omitidos por seguridad: $skipped" -ForegroundColor Yellow }
if ($repaired -gt 0) {
    Write-Host "Copias originales en: $backup" -ForegroundColor DarkGray
    Write-Host "Revisa los cambios con: git diff --stat" -ForegroundColor Gray
}
else {
    Write-Host "No se encontro texto danado." -ForegroundColor Green
}
