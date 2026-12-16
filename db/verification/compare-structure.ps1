<#
.SYNOPSIS
    Compara la estructura canonica de dos bases de datos SQL Server (solo lectura).

.DESCRIPTION
    Ejecuta db/verification/01_estructura_canonica.sql en origen y destino y
    compara las huellas (tablas, columnas, tipos, defaults, indices, PK/UQ, FK,
    CHECK, periodos temporales y modulos SQL vistas/SP/funciones/triggers).
    No compara datos ni permisos. Devuelve codigo 0 si no hay diferencias.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File db\verification\compare-structure.ps1 `
      -SourceDatabase ibr_baseline_routeA -TargetDatabase ibr_management_fase2

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File db\verification\compare-structure.ps1 `
      -SourceServer sql-ibrmanagement-prod.database.windows.net -SourceDatabase sqldb-ibrmanagement `
      -TargetServer localhost -TargetDatabase ibr_baseline_routeA -AzureAd
#>
[CmdletBinding()]
param(
    [string]$SourceServer = 'localhost',
    [Parameter(Mandatory = $true)][string]$SourceDatabase,
    [string]$TargetServer = $SourceServer,
    [Parameter(Mandatory = $true)][string]$TargetDatabase,
    [switch]$AzureAd,
    [string]$SourceUser,
    [string]$TargetUser,
    [string]$SourcePassword,
    [string]$TargetPassword,
    [string]$SqlcmdPath = 'sqlcmd',
    [string]$QueryPath
)

$ErrorActionPreference = 'Stop'

function Resolve-QueryPath {
    param([string]$Explicit)
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) { return (Resolve-Path -LiteralPath $Explicit).Path }
    $candidate = Join-Path $PSScriptRoot '01_estructura_canonica.sql'
    if (Test-Path -LiteralPath $candidate) { return (Resolve-Path -LiteralPath $candidate).Path }
    throw "No se encontro 01_estructura_canonica.sql en $PSScriptRoot."
}

function Export-Structure {
    param(
        [string]$Server,
        [string]$Database,
        [string]$User,
        [string]$Password,
        [string]$QueryFile
    )
    $tempOut = Join-Path ([System.IO.Path]::GetTempPath()) ("ibr-struct-{0}.txt" -f [Guid]::NewGuid().ToString('N'))
    $tempErr = $tempOut + '.err'
    try {
        $argsList = @('-S', $Server, '-d', $Database, '-b', '-y', '0', '-f', '65001', '-i', $QueryFile, '-o', $tempOut)
        if ($AzureAd) {
            $argsList += @('-G', '-C')
            if (-not [string]::IsNullOrWhiteSpace($User)) { $argsList += @('-U', $User) }
        }
        elseif (-not [string]::IsNullOrWhiteSpace($User)) {
            $argsList += @('-U', $User)
            if (-not [string]::IsNullOrWhiteSpace($Password)) { $argsList += @('-P', $Password) }
        }
        else {
            $argsList += @('-E', '-C')
        }

        $process = Start-Process -FilePath $SqlcmdPath -ArgumentList $argsList -NoNewWindow -Wait -PassThru -RedirectStandardError $tempErr
        if ($process.ExitCode -ne 0) {
            $err = if (Test-Path -LiteralPath $tempErr) { Get-Content -LiteralPath $tempErr -Raw } else { '' }
            throw "sqlcmd fallo para $Server/$Database (exit $($process.ExitCode)): $err"
        }

        $lines = [System.IO.File]::ReadAllLines($tempOut, [System.Text.Encoding]::UTF8) |
            ForEach-Object { ($_.Trim() -replace '\s+', ' ') } |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
        return @($lines | Sort-Object -CaseSensitive)
    }
    finally {
        if (Test-Path -LiteralPath $tempOut) { Remove-Item -LiteralPath $tempOut -Force -ErrorAction SilentlyContinue }
        if (Test-Path -LiteralPath $tempErr) { Remove-Item -LiteralPath $tempErr -Force -ErrorAction SilentlyContinue }
    }
}

$query = Resolve-QueryPath -Explicit $QueryPath
$source = Export-Structure -Server $SourceServer -Database $SourceDatabase -User $SourceUser -Password $SourcePassword -QueryFile $query
$target = Export-Structure -Server $TargetServer -Database $TargetDatabase -User $TargetUser -Password $TargetPassword -QueryFile $query

$diff = @(Compare-Object -ReferenceObject $source -DifferenceObject $target -CaseSensitive)
if ($diff.Count -eq 0) {
    Write-Host ("ESTRUCTURA EQUIVALENTE: origen={0}/{1} destino={2}/{3} ({4} lineas comparadas)." -f $SourceServer, $SourceDatabase, $TargetServer, $TargetDatabase, $source.Count)
    exit 0
}

Write-Host ("DIFERENCIAS ESTRUCTURALES: {0}" -f $diff.Count) -ForegroundColor Yellow
foreach ($item in $diff) {
    $side = if ($item.SideIndicator -eq '<=') { 'SOLO_ORIGEN' } else { 'SOLO_DESTINO' }
    Write-Host ("[{0}] {1}" -f $side, $item.InputObject)
}
exit 1
