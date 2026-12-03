<#
.SYNOPSIS
    Prepara el paquete de produccion de Ibr.Management (dotnet publish + ZIP validado).

.DESCRIPTION
    Ejecuta verificaciones previas (SDK, proyecto, Git, scripts SQL, configuracion,
    secretos hardcodeados y exclusiones del .csproj), publica Ibr.Web en Release
    (framework-dependent) en un directorio temporal limpio y genera un ZIP con
    nombre fechado. Valida el contenido del ZIP y escribe un hash SHA256.

    No despliega en Azure ni modifica la aplicacion.

.PARAMETER ProjectPath
    Ruta a Ibr.Web.csproj. Por defecto src/Ibr.Web/Ibr.Web.csproj del repositorio.

.PARAMETER ArchiveDirectory
    Carpeta donde se guardan los ZIP fechados. Por defecto %USERPROFILE%\Desktop\ibr-deploy.

.PARAMETER ZipName
    Nombre opcional del ZIP. Por defecto ibr_management_deploy_yyyyMMdd_HHmmss.zip.

.PARAMETER ChecksOnly
    Solo ejecuta las verificaciones previas; no publica ni empaqueta.

.PARAMETER KeepPublishDirectory
    Conserva el directorio temporal de publicacion (por defecto se elimina).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1

.EXAMPLE
    pwsh -File .\scripts\publish.ps1 -ChecksOnly
#>
[CmdletBinding()]
param(
    [string]$ProjectPath,
    [string]$ArchiveDirectory,
    [string]$ZipName,
    [switch]$ChecksOnly,
    [switch]$KeepPublishDirectory,
    [Alias('Branch','Ref')]
    [string]$Commit,
    [switch]$WorkingTree,
    [switch]$KeepReleaseWorktree
)

$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------------------
# Infraestructura de verificaciones
# ---------------------------------------------------------------------------
$script:Checks = New-Object System.Collections.Generic.List[object]

function Add-Check {
    param(
        [ValidateSet('OK', 'WARN', 'BLOCK', 'INFO')][string]$Level,
        [string]$Area,
        [string]$Message
    )
    [void]$script:Checks.Add([pscustomobject]@{ Level = $Level; Area = $Area; Message = $Message })
    $color = switch ($Level) {
        'OK'    { 'Green' }
        'WARN'  { 'Yellow' }
        'BLOCK' { 'Red' }
        default { 'Gray' }
    }
    Write-Host ("[{0}] {1}: {2}" -f $Level, $Area, $Message) -ForegroundColor $color
}

function Get-LevelCount {
    param([string]$Level)
    return @($script:Checks | Where-Object { $_.Level -eq $Level }).Count
}

function Show-Summary {
    Write-Host ''
    Write-Host '================ RESUMEN DE VERIFICACIONES ================' -ForegroundColor Cyan
    $ok = Get-LevelCount 'OK'
    $warn = Get-LevelCount 'WARN'
    $block = Get-LevelCount 'BLOCK'
    Write-Host ("Correcto: {0}   Advertencia: {1}   Bloqueador: {2}" -f $ok, $warn, $block)
    $warnings = @($script:Checks | Where-Object { $_.Level -eq 'WARN' })
    if ($warnings.Count -gt 0) {
        Write-Host 'Advertencias a revisar:' -ForegroundColor Yellow
        foreach ($w in $warnings) { Write-Host ("  - {0}: {1}" -f $w.Area, $w.Message) -ForegroundColor Yellow }
    }
    $blocks = @($script:Checks | Where-Object { $_.Level -eq 'BLOCK' })
    if ($blocks.Count -gt 0) {
        Write-Host 'Bloqueadores:' -ForegroundColor Red
        foreach ($b in $blocks) { Write-Host ("  - {0}: {1}" -f $b.Area, $b.Message) -ForegroundColor Red }
    }
    Write-Host '===========================================================' -ForegroundColor Cyan
}

# Crea un ZIP con nombres de entrada normalizados a '/' (compatible con Linux).
function New-LinuxCompatibleZip {
    param([string]$SourceDirectory, [string]$DestinationPath)
    Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction SilentlyContinue
    Add-Type -AssemblyName System.IO.Compression -ErrorAction SilentlyContinue
    $root = (Get-Item -LiteralPath $SourceDirectory).FullName.TrimEnd([char[]]@('\', '/'))
    if (Test-Path -LiteralPath $DestinationPath) { Remove-Item -LiteralPath $DestinationPath -Force }
    $fileStream = [System.IO.File]::Open($DestinationPath, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
    try {
        $archive = New-Object System.IO.Compression.ZipArchive($fileStream, [System.IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            foreach ($file in (Get-ChildItem -LiteralPath $root -Recurse -File -Force)) {
                $relative = $file.FullName.Substring($root.Length).TrimStart([char[]]@('\', '/'))
                $entryName = $relative.Replace('\', '/')
                if ([string]::IsNullOrWhiteSpace($entryName) -or $entryName.Contains('\') -or $entryName.StartsWith('/')) {
                    throw ("Nombre de entrada ZIP no valido: {0}" -f $file.FullName)
                }
                $entry = $archive.CreateEntry($entryName, [System.IO.Compression.CompressionLevel]::Optimal)
                $entryStream = $entry.Open()
                try {
                    $inputStream = [System.IO.File]::OpenRead($file.FullName)
                    try { $inputStream.CopyTo($entryStream) } finally { $inputStream.Dispose() }
                }
                finally { $entryStream.Dispose() }
            }
        }
        finally { $archive.Dispose() }
    }
    finally { $fileStream.Dispose() }
}

# ---------------------------------------------------------------------------
# Rutas base y seleccion del arbol a publicar
# ---------------------------------------------------------------------------
$repoRoot = Split-Path -Parent $PSScriptRoot
$sourceRepoRoot = $repoRoot
$script:ReleaseWorktreePath = $null
$script:ReleaseCommitFull = $null
$script:ReleaseCommitShort = $null

function Invoke-GitQuiet {
    param([string[]]$Arguments)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $raw = & git @Arguments 2>&1
        return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = (@($raw) -join "`n") }
    }
    finally { $ErrorActionPreference = $previous }
}

function Remove-ReleaseWorktree {
    if ([string]::IsNullOrWhiteSpace($script:ReleaseWorktreePath)) { return }
    if ($KeepReleaseWorktree) {
        Write-Host ("[INFO] Worktree temporal conservado: {0}" -f $script:ReleaseWorktreePath) -ForegroundColor Gray
        return
    }
    $removed = $false
    $removeCode = -1
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $result = Invoke-GitQuiet -Arguments @('-C', $sourceRepoRoot, 'worktree', 'remove', '--force', $script:ReleaseWorktreePath)
        $removeCode = $result.ExitCode
        if ($removeCode -eq 0) { $removed = $true; break }
        Start-Sleep -Seconds 1
    }
    if (-not $removed) {
        Write-Host ("[WARN] git worktree remove fallo (exit {0}); worktree conservado en {1}. Limpieza manual: git -C `"{2}`" worktree remove --force `"{1}`"" -f $removeCode, $script:ReleaseWorktreePath, $sourceRepoRoot) -ForegroundColor Yellow
        return
    }
    Write-Host ("[OK] Worktree temporal eliminado: {0}" -f $script:ReleaseWorktreePath) -ForegroundColor Green
    $script:ReleaseWorktreePath = $null
}

try {
    # Resolver el commit/rama (por defecto main) en un worktree temporal limpio.
    $gitTool = Get-Command git -ErrorAction SilentlyContinue
    if ($WorkingTree -and -not [string]::IsNullOrWhiteSpace($Commit)) {
        Add-Check 'BLOCK' 'Commit' 'No se pueden combinar -WorkingTree con -Commit.'
    }
    elseif (-not $WorkingTree) {
        if ([string]::IsNullOrWhiteSpace($Commit)) { $Commit = 'main' }
        if (-not $gitTool) {
            Add-Check 'BLOCK' 'Commit' 'git no esta en PATH; no se puede preparar el worktree del commit.'
        }
        else {
            $revResult = Invoke-GitQuiet -Arguments @('-C', $sourceRepoRoot, 'rev-parse', '--verify', ("{0}^{{commit}}" -f $Commit))
            $resolved = ([string]$revResult.Output).Trim()
            $revParseCode = $revResult.ExitCode
            if ($revParseCode -ne 0 -or [string]::IsNullOrWhiteSpace($resolved)) {
                Add-Check 'BLOCK' 'Commit' ("No se pudo resolver el commit/rama '{0}' (exit {1})." -f $Commit, $revParseCode)
            }
            else {
                $short = $resolved.Substring(0, 7)
                $unique = [Guid]::NewGuid().ToString('N').Substring(0, 8)
                $wt = Join-Path $env:TEMP ("ibr_release_{0}_{1}_{2}" -f $short, (Get-Date -Format 'yyyyMMddHHmmss'), $unique)
                $addResult = Invoke-GitQuiet -Arguments @('-C', $sourceRepoRoot, 'worktree', 'add', '--detach', $wt, $resolved)
                $addCode = $addResult.ExitCode
                if ($addCode -ne 0 -or -not (Test-Path -LiteralPath $wt)) {
                    Add-Check 'BLOCK' 'Commit' ("No se pudo crear el worktree temporal para {0} (exit {1})." -f $resolved, $addCode)
                    if (Test-Path -LiteralPath $wt) { Remove-Item -LiteralPath $wt -Recurse -Force -ErrorAction SilentlyContinue }
                }
                else {
                    $script:ReleaseWorktreePath = $wt
                    $script:ReleaseCommitFull = $resolved
                    $script:ReleaseCommitShort = $short
                    $repoRoot = $wt
                    Add-Check 'INFO' 'Commit' ("Commit completo: {0}" -f $resolved)
                    Add-Check 'INFO' 'Commit' ("Worktree temporal limpio: {0}" -f $wt)
                }
            }
        }
    }
    else {
        if ($gitTool) {
            $headResult = Invoke-GitQuiet -Arguments @('-C', $sourceRepoRoot, 'rev-parse', 'HEAD')
            $head = ([string]$headResult.Output).Trim()
            if ($headResult.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($head)) {
                $script:ReleaseCommitFull = $head
                $script:ReleaseCommitShort = $head.Substring(0, 7)
            }
        }
        Add-Check 'WARN' 'Commit' 'Publicando el arbol de trabajo local (-WorkingTree); puede incluir cambios sin confirmar.'
    }

    if ((Get-LevelCount 'BLOCK') -gt 0) { Show-Summary; exit 1 }

    if ([string]::IsNullOrWhiteSpace($ProjectPath)) {
        $ProjectPath = Join-Path $repoRoot 'src\Ibr.Web\Ibr.Web.csproj'
    }
    if ([string]::IsNullOrWhiteSpace($ArchiveDirectory)) {
        $ArchiveDirectory = Join-Path (Join-Path $env:USERPROFILE 'Desktop') 'ibr-deploy'
    }

    # El proyecto debe pertenecer al arbol seleccionado (worktree o repo local).
    $rootFull = [System.IO.Path]::GetFullPath($repoRoot).TrimEnd([char[]]@('\', '/'))
    $projectFull = [System.IO.Path]::GetFullPath($ProjectPath)
    $sep = [System.IO.Path]::DirectorySeparatorChar
    if (-not ($projectFull.Equals($rootFull, [System.StringComparison]::OrdinalIgnoreCase) -or
              $projectFull.StartsWith($rootFull + $sep, [System.StringComparison]::OrdinalIgnoreCase))) {
        Add-Check 'BLOCK' 'Proyecto' ("ProjectPath no pertenece al arbol seleccionado ({0}): {1}" -f $repoRoot, $ProjectPath)
    }

Write-Host ''
Write-Host 'iBr Management - Publicacion de produccion' -ForegroundColor Cyan
Write-Host ("Repositorio : {0}" -f $repoRoot)
Write-Host ("Proyecto    : {0}" -f $ProjectPath)
Write-Host ("Archivos    : {0}" -f $ArchiveDirectory)
Write-Host ''

# ---------------------------------------------------------------------------
# 1. SDK .NET requerido (>= 10)
# ---------------------------------------------------------------------------
$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
$dotnetOk = $false
if (-not $dotnetCmd) {
    Add-Check 'BLOCK' 'SDK .NET' 'dotnet no esta en PATH. Instala el SDK de .NET 10.'
}
else {
    $sdkLines = @(& dotnet --list-sdks 2>$null)
    $sdkMajor = @()
    foreach ($line in $sdkLines) {
        if ($line -match '^\s*(\d+)\.') { $sdkMajor += [int]$Matches[1] }
    }
    if ($sdkMajor.Count -eq 0) {
        Add-Check 'BLOCK' 'SDK .NET' 'No se detectaron SDK instalados (dotnet --list-sdks vacio).'
    }
    elseif (($sdkMajor | Measure-Object -Maximum).Maximum -ge 10) {
        $dotnetOk = $true
        Add-Check 'OK' 'SDK .NET' ("SDK compatible detectado (mayor: {0})." -f (($sdkMajor | Measure-Object -Maximum).Maximum))
    }
    else {
        Add-Check 'BLOCK' 'SDK .NET' ("Se requiere SDK .NET 10; detectado: {0}." -f (($sdkMajor | Sort-Object -Descending | Select-Object -First 1)))
    }
}

# ---------------------------------------------------------------------------
# 2. Proyecto Ibr.Web
# ---------------------------------------------------------------------------
if (Test-Path -LiteralPath $ProjectPath) {
    Add-Check 'OK' 'Proyecto' 'Ibr.Web.csproj encontrado.'
}
else {
    Add-Check 'BLOCK' 'Proyecto' ("No existe el proyecto: {0}" -f $ProjectPath)
}

# ---------------------------------------------------------------------------
# 3. Estado de Git (informativo, no bloquea)
# ---------------------------------------------------------------------------
$gitCmd = Get-Command git -ErrorAction SilentlyContinue
if (-not $gitCmd) {
    Add-Check 'WARN' 'Git' 'git no esta en PATH; no se puede revisar el estado del repositorio.'
}
else {
    $branch = (& git -C $repoRoot rev-parse --abbrev-ref HEAD 2>$null) -join ''
    $lastCommit = (& git -C $repoRoot log -1 --pretty=format:'%h %ad %s' --date=short 2>$null) -join ''
    $changes = @(& git -C $repoRoot status --porcelain 2>$null)
    Add-Check 'INFO' 'Git' ("Rama: {0} | Ultimo commit: {1}" -f $branch, $lastCommit)
    if ($changes.Count -gt 0) {
        Add-Check 'WARN' 'Git' ("Hay {0} ruta(s) con cambios locales sin confirmar. Verifica que el paquete corresponda a la version deseada." -f $changes.Count)
    }
    else {
        Add-Check 'OK' 'Git' 'Arbol de trabajo limpio.'
    }
}

# ---------------------------------------------------------------------------
# 4. Scripts SQL nuevos o modificados (informativo, revision manual en Azure SQL)
# ---------------------------------------------------------------------------
$migrationsDir = Join-Path $repoRoot 'db\migrations'
if (-not (Test-Path -LiteralPath $migrationsDir)) {
    Add-Check 'WARN' 'SQL' 'No existe db\migrations; revisa si hay cambios de esquema fuera del repositorio.'
}
else {
    $sqlFiles = @(Get-ChildItem -Path $migrationsDir -Filter '*.sql' -File | Sort-Object Name)
    $latest = if ($sqlFiles.Count -gt 0) { $sqlFiles[-1].Name } else { '(ninguno)' }
    Add-Check 'INFO' 'SQL' ("{0} script(s) en db\migrations. Ultimo: {1}" -f $sqlFiles.Count, $latest)
    if ($gitCmd) {
        $sqlChanges = @(& git -C $repoRoot status --porcelain -- db/migrations 2>$null | Where-Object { $_ -match '(?i)\.sql\s*$' })
        if ($sqlChanges.Count -gt 0) {
            $names = ($sqlChanges | ForEach-Object { ($_ -replace '^\s*\S+\s+', '').Trim() } | Select-Object -First 10) -join ', '
            Add-Check 'WARN' 'SQL' ("Hay {0} script(s) SQL nuevos o modificados: {1}. Aplicarlos MANUALMENTE en Azure SQL antes de desplegar." -f $sqlChanges.Count, $names)
        }
        else {
            Add-Check 'OK' 'SQL' 'Sin cambios locales en db\migrations.'
        }
    }
    Add-Check 'INFO' 'SQL' 'Los scripts SQL NO se aplican automaticamente. Revisa el procedimiento en scripts\README.md.'
}

# ---------------------------------------------------------------------------
# 5. Configuracion de produccion requerida por el codigo
# ---------------------------------------------------------------------------
function Get-ConfigValue {
    param($Object, [string]$Path)
    $current = $Object
    foreach ($segment in $Path.Split('.')) {
        if ($null -eq $current) { return $null }
        $prop = $current.PSObject.Properties[$segment]
        if ($null -eq $prop) { return $null }
        $current = $prop.Value
    }
    return $current
}

$appsettingsPath = Join-Path (Split-Path -Parent $ProjectPath) 'appsettings.json'
if (-not (Test-Path -LiteralPath $appsettingsPath)) {
    Add-Check 'BLOCK' 'Config' 'Falta src\Ibr.Web\appsettings.json.'
}
else {
    try {
        $appsettings = Get-Content -LiteralPath $appsettingsPath -Raw | ConvertFrom-Json
        $required = @(
            'Auth.EntraId.Instance',
            'Database.MaxPoolSize',
            'ExternalCeses.SessionMinutes',
            'CesesAutoSync.Cron',
            'BackgroundServices.IntegrationScheduler.Enabled'
        )
        $missing = @()
        foreach ($key in $required) {
            if ($null -eq (Get-ConfigValue -Object $appsettings -Path $key)) { $missing += $key }
        }
        if ($missing.Count -gt 0) {
            Add-Check 'WARN' 'Config' ("Faltan claves no secretas en appsettings.json: {0}" -f ($missing -join ', '))
        }
        else {
            Add-Check 'OK' 'Config' 'appsettings.json contiene las secciones no secretas esperadas.'
        }

        if ($null -ne (Get-ConfigValue -Object $appsettings -Path 'ConnectionStrings.Default')) {
            Add-Check 'WARN' 'Config' 'appsettings.json define ConnectionStrings:Default; en produccion debe venir de Key Vault, no del repositorio.'
        }
        if ((Get-ConfigValue -Object $appsettings -Path 'Database.UseAzureCliAccessToken') -eq $true) {
            Add-Check 'WARN' 'Config' 'appsettings.json activa Database:UseAzureCliAccessToken; esto es solo para desarrollo local.'
        }
    }
    catch {
        Add-Check 'BLOCK' 'Config' ("No se pudo leer appsettings.json: {0}" -f $_.Exception.Message)
    }
    Add-Check 'INFO' 'Config' 'En App Service deben existir: ASPNETCORE_ENVIRONMENT=Production, KeyVault__Uri, Auth__EntraId__TenantId y Auth__EntraId__ClientId (los valida deploy.ps1).'
}

# ---------------------------------------------------------------------------
# 6. Ausencia de secretos hardcodeados
# ---------------------------------------------------------------------------
$secretPatterns = @(
    @{ Name = 'Clave privada'; Regex = '-----BEGIN [A-Z ]*PRIVATE KEY-----' },
    @{ Name = 'ClientSecret literal'; Regex = '(?i)ClientSecret["'']?\s*[:=]\s*["''][A-Za-z0-9._~+/=-]{12,}["'']' },
    @{ Name = 'client_secret literal'; Regex = '(?i)["'']?client_secret["'']?\s*[:=]\s*["''][A-Za-z0-9._~+/=-]{12,}["'']' },
    @{ Name = 'Password en texto'; Regex = '(?i)(Password|Pwd)\s*=\s*[^;"''\s]{6,}' },
    @{ Name = 'AccountKey'; Regex = '(?i)AccountKey\s*=\s*[A-Za-z0-9+/=]{20,}' },
    @{ Name = 'Token SAS'; Regex = '(?i)(SharedAccessSignature|sig)\s*=\s*[A-Za-z0-9%+/=_\-]{20,}' },
    @{ Name = 'Bearer token'; Regex = '(?i)Bearer\s+[A-Za-z0-9\-._~+/]{20,}' },
    @{ Name = 'Variable CLIENT_SECRET'; Regex = '(?i)(AZURE_CLIENT_SECRET|CLIENT_SECRET)\s*=\s*["'']?[A-Za-z0-9._~+/=-]{8,}' }
)
$scanExtensions = @('.cs', '.razor', '.cshtml', '.json', '.config', '.xml', '.props', '.targets')
$skipSegments = @('\bin\', '\obj\', '\App_Data\', '\.git\', '\node_modules\', '\scripts\', '\docs\', '\db\')
$scanRoot = Join-Path $repoRoot 'src'
$filesToScan = @()
if (Test-Path -LiteralPath $scanRoot) {
    $filesToScan += @(Get-ChildItem -Path $scanRoot -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $scanExtensions -contains $_.Extension })
}
foreach ($rootFile in @('appsettings.json', 'appsettings.Development.json', 'Directory.Build.props')) {
    $candidate = Join-Path $repoRoot $rootFile
    if (Test-Path -LiteralPath $candidate) { $filesToScan += (Get-Item -LiteralPath $candidate) }
}
$secretHits = @()
foreach ($file in $filesToScan) {
    $skip = $false
    foreach ($seg in $skipSegments) { if ($file.FullName -like ('*' + $seg + '*')) { $skip = $true; break } }
    if ($skip) { continue }
    $content = Get-Content -LiteralPath $file.FullName -Raw -ErrorAction SilentlyContinue
    if ($null -eq $content) { continue }
    foreach ($pattern in $secretPatterns) {
        if ($content -match $pattern.Regex) {
            $secretHits += [pscustomobject]@{ File = $file.FullName; Kind = $pattern.Name }
        }
    }
}
if ($secretHits.Count -gt 0) {
    $summaryHits = ($secretHits | ForEach-Object { "{0} ({1})" -f (Split-Path -Leaf $_.File), $_.Kind } | Select-Object -Unique | Select-Object -First 10) -join '; '
    Add-Check 'BLOCK' 'Secretos' ("Posibles secretos hardcodeados: {0}. Revisa y mueve a Key Vault." -f $summaryHits)
}
else {
    Add-Check 'OK' 'Secretos' 'Sin secretos hardcodeados detectados en el codigo y configuracion.'
}

# ---------------------------------------------------------------------------
# 7. Exclusiones de archivos sensibles en Ibr.Web.csproj
# ---------------------------------------------------------------------------
if (Test-Path -LiteralPath $ProjectPath) {
    $csprojText = Get-Content -LiteralPath $ProjectPath -Raw
    $hasAppDataExclusion = $csprojText -match 'App_Data'
    $hasPublishTarget = $csprojText -match 'RemoveLocalRuntimeDataFromPublish'
    if ($hasAppDataExclusion -and $hasPublishTarget) {
        Add-Check 'OK' 'Empaquetado' 'Ibr.Web.csproj excluye App_Data y limpia archivos sensibles de la publicacion.'
    }
    elseif ($hasAppDataExclusion) {
        Add-Check 'WARN' 'Empaquetado' 'Ibr.Web.csproj excluye App_Data pero falta el target RemoveLocalRuntimeDataFromPublish de salvaguarda.'
    }
    else {
        Add-Check 'BLOCK' 'Empaquetado' 'Ibr.Web.csproj no excluye App_Data de la publicacion.'
    }
}

# ---------------------------------------------------------------------------
# Resumen previo
# ---------------------------------------------------------------------------
Show-Summary
$blockCount = Get-LevelCount 'BLOCK'
if ($blockCount -gt 0) {
    Write-Host 'Publicacion cancelada por bloqueadores.' -ForegroundColor Red
    exit 1
}
if ($ChecksOnly) {
    Write-Host 'Solo verificaciones (ChecksOnly): no se publico ni se empaqueto.' -ForegroundColor Cyan
    exit 0
}

# ---------------------------------------------------------------------------
# 8. dotnet publish (Release, framework-dependent, temp limpio)
# ---------------------------------------------------------------------------
$timestamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$publishDir = Join-Path $env:TEMP ("ibr_publish_" + $timestamp)
if (Test-Path -LiteralPath $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
[void](New-Item -ItemType Directory -Path $publishDir -Force)

if ($publishDir -like ($repoRoot + '*')) {
    Add-Check 'BLOCK' 'Publicacion' 'El directorio temporal de publicacion esta dentro del repositorio.'
    Show-Summary
    exit 1
}

Write-Host ''
Write-Host ("Publicando en {0} ..." -f $publishDir) -ForegroundColor Cyan
& dotnet publish $ProjectPath -c Release --no-self-contained -o $publishDir -v minimal
if ($LASTEXITCODE -ne 0) {
    Add-Check 'BLOCK' 'Publicacion' ("dotnet publish fallo con codigo {0}." -f $LASTEXITCODE)
    if (-not $KeepPublishDirectory) { Remove-Item -LiteralPath $publishDir -Recurse -Force -ErrorAction SilentlyContinue }
    Show-Summary
    exit 1
}
Add-Check 'OK' 'Publicacion' 'dotnet publish (Release, framework-dependent) completo.'

# ---------------------------------------------------------------------------
# 9. Empaquetado ZIP y hash
# ---------------------------------------------------------------------------
[void](New-Item -ItemType Directory -Path $ArchiveDirectory -Force)
if ([string]::IsNullOrWhiteSpace($ZipName)) {
    $shaSuffix = if ($script:ReleaseCommitShort) { "_$($script:ReleaseCommitShort)" } else { '' }
    $ZipName = "ibr_management_deploy$shaSuffix`_$timestamp.zip"
}
$zipPath = Join-Path $ArchiveDirectory $ZipName
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }

Write-Host ("Comprimiendo en {0} ..." -f $zipPath) -ForegroundColor Cyan
New-LinuxCompatibleZip -SourceDirectory $publishDir -DestinationPath $zipPath
if (-not (Test-Path -LiteralPath $zipPath)) {
    Add-Check 'BLOCK' 'Empaquetado' 'No se pudo crear el ZIP.'
    Show-Summary
    exit 1
}

$zipItem = Get-Item -LiteralPath $zipPath
$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
$sidecar = "$zipPath.sha256.txt"
Set-Content -LiteralPath $sidecar -Value ("{0}  {1}" -f $hash, $zipItem.Name) -Encoding ASCII

if (-not [string]::IsNullOrWhiteSpace($script:ReleaseCommitFull)) {
    $commitInfoPath = "$zipPath.commit.txt"
    $sourceKind = if ($WorkingTree) { 'working-tree' } else { 'commit' }
    Set-Content -LiteralPath $commitInfoPath -Value ("commit={0}`nsource={1}`nzip={2}" -f $script:ReleaseCommitFull, $sourceKind, $zipItem.Name) -Encoding ASCII
}

# ---------------------------------------------------------------------------
# 10. Verificacion del contenido del ZIP
# ---------------------------------------------------------------------------
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $entries = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
    $backslashEntries = @($zip.Entries | Where-Object { $_.FullName.Contains('\') })
    $forbiddenPatterns = @(
        @{ Name = 'App_Data'; Regex = '(^|/)App_Data/' },
        @{ Name = 'Log'; Regex = '(?i)\.log$' },
        @{ Name = 'Temporal'; Regex = '(?i)\.tmp$' },
        @{ Name = 'Resultado de pruebas'; Regex = '(?i)\.trx$' },
        @{ Name = 'Cache de Azure CLI'; Regex = '(?i)(msal_token_cache|msal_http_cache|azureProfile|ibr-azure-cli|token_cache)' },
        @{ Name = 'Directorio .azure'; Regex = '(^|/)\.azure/' },
        @{ Name = 'secrets.json'; Regex = '(?i)(^|/)secrets\.json$' },
        @{ Name = '.env'; Regex = '(^|/)\.env$' },
        @{ Name = 'Datos de prueba'; Regex = '(?i)(data_cese|employees\.json|data_master)' },
        @{ Name = 'Certificado/clave'; Regex = '(?i)\.(pfx|pem|key|publishsettings)$' },
        @{ Name = 'Datos/BD local'; Regex = '(?i)\.(xlsx|xls|csv|db|sqlite|sqlite3|mdf|ldf)$' }
    )
    $forbiddenHits = @()
    foreach ($pattern in $forbiddenPatterns) {
        foreach ($entry in $entries) {
            if ($entry -match $pattern.Regex) { $forbiddenHits += ("{0} -> {1}" -f $pattern.Name, $entry) }
        }
    }

    $requiredEntries = @('Ibr.Web.dll', 'Ibr.Web.runtimeconfig.json', 'Ibr.Web.deps.json', 'appsettings.json')
    $missingEntries = @($requiredEntries | Where-Object { $entries -notcontains $_ })
    $wwwrootCount = @($entries | Where-Object { $_ -match '^wwwroot/' }).Count
    $dllCount = @($entries | Where-Object { $_ -match '(?i)\.dll$' }).Count
    $hasExecutable = ($entries -contains 'Ibr.Web.exe') -or ($entries -contains 'Ibr.Web')

    $runtimeConfig = $zip.Entries | Where-Object { $_.FullName.Replace('\', '/') -eq 'Ibr.Web.runtimeconfig.json' } | Select-Object -First 1
    $selfContained = $false
    $frameworkDependent = $false
    if ($null -ne $runtimeConfig) {
        $reader = New-Object System.IO.StreamReader($runtimeConfig.Open())
        try { $runtimeText = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $runtimeJson = $runtimeText | ConvertFrom-Json
        $selfContained = ($null -ne $runtimeJson.runtimeOptions.includedFrameworks)
        $frameworkDependent = -not $selfContained
    }

    if ($forbiddenHits.Count -gt 0) {
        Add-Check 'BLOCK' 'Contenido ZIP' ("El ZIP contiene archivos prohibidos: {0}" -f (($forbiddenHits | Select-Object -First 10) -join '; '))
    }
    else {
        Add-Check 'OK' 'Contenido ZIP' 'Sin App_Data, logs, temporales, caches de Azure CLI, secretos ni datos de prueba.'
    }
    if ($backslashEntries.Count -gt 0) {
        Add-Check 'BLOCK' 'Contenido ZIP' ("{0} entrada(s) usan backslash y no son compatibles con App Service Linux. Ejemplo: {1}" -f $backslashEntries.Count, $backslashEntries[0].FullName)
    }
    else {
        Add-Check 'OK' 'Contenido ZIP' 'Rutas internas con separador / (compatibles con Linux), sin backslash.'
    }
    if ($missingEntries.Count -gt 0) {
        Add-Check 'BLOCK' 'Contenido ZIP' ("Faltan archivos requeridos: {0}" -f ($missingEntries -join ', '))
    }
    else {
        Add-Check 'OK' 'Contenido ZIP' ('Presentes: DLL principal, runtimeconfig, deps.json y appsettings.json.')
    }
    if ($wwwrootCount -gt 0) {
        Add-Check 'OK' 'Contenido ZIP' ("wwwroot incluido ({0} archivos)." -f $wwwrootCount)
    }
    else {
        Add-Check 'BLOCK' 'Contenido ZIP' 'wwwroot no esta presente en el ZIP.'
    }
    if ($hasExecutable) {
        Add-Check 'OK' 'Contenido ZIP' ("Archivo de ejecucion presente; {0} DLL en total." -f $dllCount)
    }
    else {
        Add-Check 'WARN' 'Contenido ZIP' 'No se encontro Ibr.Web.exe/Ibr.Web; el host podria requerir el entrypoint de dotnet.'
    }
    if ($frameworkDependent) {
        Add-Check 'OK' 'Contenido ZIP' 'runtimeconfig framework-dependent (Microsoft.NETCore.App + Microsoft.AspNetCore.App).'
    }
    else {
        Add-Check 'WARN' 'Contenido ZIP' 'El paquete parece self-contained; verifica el runtime del App Service.'
    }

    if ($forbiddenHits.Count -gt 0 -or $missingEntries.Count -gt 0 -or $wwwrootCount -eq 0 -or $backslashEntries.Count -gt 0) {
        Remove-Item -LiteralPath $zipPath -Force
        Remove-Item -LiteralPath $sidecar -Force -ErrorAction SilentlyContinue
        Add-Check 'BLOCK' 'Empaquetado' 'ZIP eliminado por no superar la inspeccion.'
    }
}
finally {
    $zip.Dispose()
}

if (-not $KeepPublishDirectory) {
    Remove-Item -LiteralPath $publishDir -Recurse -Force -ErrorAction SilentlyContinue
}

# ---------------------------------------------------------------------------
# Resumen final
# ---------------------------------------------------------------------------
Show-Summary
$finalBlocks = Get-LevelCount 'BLOCK'
Write-Host ''
Write-Host '================ PAQUETE DE PRODUCCION ================' -ForegroundColor Cyan
Write-Host ("Ruta      : {0}" -f $zipPath)
Write-Host ("Tamano    : {0:N2} MB ({1:N0} bytes)" -f ($zipItem.Length / 1MB), $zipItem.Length)
Write-Host ("Fecha     : {0}" -f $zipItem.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss'))
if (-not [string]::IsNullOrWhiteSpace($script:ReleaseCommitFull)) {
    Write-Host ("Commit    : {0} ({1})" -f $script:ReleaseCommitFull, $script:ReleaseCommitShort)
}
Write-Host ("SHA256    : {0}" -f $hash)
Write-Host ("Hash file : {0}" -f $sidecar)
Write-Host '======================================================' -ForegroundColor Cyan

if ($finalBlocks -gt 0) {
    Write-Host 'El paquete NO es apto para despliegue.' -ForegroundColor Red
    exit 1
}
Write-Host 'Paquete listo para despliegue (revisar advertencias, si las hay).' -ForegroundColor Green
exit 0
}
finally {
    Remove-ReleaseWorktree
}
