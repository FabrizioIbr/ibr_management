# Verificador de integridad del manifiesto de release Database v2.0.
# Solo lectura local: no conecta a bases de datos, no ejecuta migraciones, no modifica archivos.
[CmdletBinding()]
param(
    [string]$ManifestPath,
    [string]$RepoRoot
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($ManifestPath)) { $ManifestPath = Join-Path $scriptDir 'release-manifest.json' }
if ([string]::IsNullOrWhiteSpace($RepoRoot)) { $RepoRoot = (Resolve-Path (Join-Path $scriptDir '..\..\..')).Path }
if (-not (Test-Path -LiteralPath $ManifestPath)) { throw "No existe el manifiesto: $ManifestPath" }
$manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$errors = New-Object System.Collections.Generic.List[string]
$checked = 0

function Test-ReleaseFile {
    param($Item, [string]$Section)
    $relative = [string]$Item.path
    if ([string]::IsNullOrWhiteSpace($relative)) { $errors.Add("${Section}: item sin path"); return }
    $full = Join-Path $RepoRoot ($relative -replace '/', '\')
    if (-not (Test-Path -LiteralPath $full)) { $errors.Add("${Section}: FALTA $relative"); return }
    $script:checked++
    $actualHash = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($Item.sha256 -and ($actualHash -ne ([string]$Item.sha256).ToLowerInvariant())) {
        $errors.Add("${Section}: HASH MISMATCH $relative (esperado $($Item.sha256), actual $actualHash)")
    }
    if ($Item.bytes -and ((Get-Item -LiteralPath $full).Length -ne [int]$Item.bytes)) {
        $errors.Add("${Section}: SIZE MISMATCH $relative (esperado $($Item.bytes), actual $((Get-Item -LiteralPath $full).Length))")
    }
}

foreach ($f in @($manifest.baseline101.files)) { Test-ReleaseFile $f 'baseline101' }
Test-ReleaseFile $manifest.historical101 'historical101'
Test-ReleaseFile $manifest.protectedExecutor101 'protectedExecutor101'
foreach ($f in @($manifest.protectedExecutor101.companionScripts)) { Test-ReleaseFile $f 'protectedExecutor101.companion' }
foreach ($f in @($manifest.operationalScripts)) { Test-ReleaseFile $f 'operationalScripts' }

if ($errors.Count -gt 0) {
    Write-Host "RELEASE HASHES: NO OK ($($errors.Count) errores, $checked archivos revisados)" -ForegroundColor Red
    $errors | ForEach-Object { Write-Host " - $_" }
    exit 1
}
Write-Host "RELEASE HASHES: OK ($checked archivos verificados contra $ManifestPath)" -ForegroundColor Green
exit 0
