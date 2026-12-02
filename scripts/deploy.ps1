<#
.SYNOPSIS
    Despliega el paquete de produccion de Ibr.Management en Azure App Service.

.DESCRIPTION
    Solo despliega: no crea ni modifica infraestructura, no ejecuta migraciones SQL,
    no lanza sincronizaciones ni envia correos. Antes de desplegar ejecuta un preflight
    completo (Azure CLI, sesion, App Service, runtime .NET 10, Managed Identity,
    configuracion, Key Vault, hash del ZIP, scripts SQL pendientes y servicios automaticos).
    Si hay bloqueadores cancela. Solicita confirmacion explicita antes de az webapp deploy.

.PARAMETER ZipPath
    Ruta al ZIP a desplegar. Por defecto toma el ZIP fechado mas reciente de ArchiveDirectory.

.PARAMETER ArchiveDirectory
    Carpeta con los ZIP fechados. Por defecto %USERPROFILE%\Desktop\ibr-deploy.

.PARAMETER ResourceGroup
    Resource Group de produccion. Por defecto rg-ibrmanagement-prod.

.PARAMETER AppName
    App Service de produccion. Por defecto app-ibrmanagement-prod.

.PARAMETER SqlServer
    Nombre del SQL Server de produccion. Por defecto sql-ibrmanagement-prod.

.PARAMETER Database
    Nombre de la base de datos de produccion. Por defecto sqldb-ibrmanagement.

.PARAMETER KeyVault
    Nombre del Key Vault de produccion. Por defecto kv-ibrmanagement-prod.

.PARAMETER SubscriptionId
    Suscripcion esperada. Si se indica y no coincide con la sesion, se bloquea.

.PARAMETER PreflightOnly
    Ejecuta todas las verificaciones y muestra el resumen, sin desplegar.

.PARAMETER SkipConfirmation
    Omite la confirmacion interactiva. Usar solo en automatizacion controlada.

.EXAMPLE
    pwsh -File .\scripts\deploy.ps1 -PreflightOnly

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\scripts\deploy.ps1
#>
[CmdletBinding()]
param(
    [string]$ZipPath,
    [string]$ArchiveDirectory,
    [string]$ResourceGroup = 'rg-ibrmanagement-prod',
    [string]$AppName = 'app-ibrmanagement-prod',
    [string]$SqlServer = 'sql-ibrmanagement-prod',
    [string]$Database = 'sqldb-ibrmanagement',
    [string]$KeyVault = 'kv-ibrmanagement-prod',
    [string]$SubscriptionId,
    [switch]$PreflightOnly,
    [switch]$SkipConfirmation,
    [switch]$SkipSchemaCheck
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
        Write-Host 'Advertencias a revisar antes de continuar:' -ForegroundColor Yellow
        foreach ($w in $warnings) { Write-Host ("  - {0}: {1}" -f $w.Area, $w.Message) -ForegroundColor Yellow }
    }
    $blocks = @($script:Checks | Where-Object { $_.Level -eq 'BLOCK' })
    if ($blocks.Count -gt 0) {
        Write-Host 'Bloqueadores:' -ForegroundColor Red
        foreach ($b in $blocks) { Write-Host ("  - {0}: {1}" -f $b.Area, $b.Message) -ForegroundColor Red }
    }
    Write-Host '===========================================================' -ForegroundColor Cyan
}

# Localiza Azure CLI: primero PATH, luego la ruta de instalacion del SDK de Azure.
function Resolve-AzCli {
    $cmd = Get-Command az -ErrorAction SilentlyContinue
    if ($null -ne $cmd -and -not [string]::IsNullOrWhiteSpace($cmd.Source)) { return $cmd.Source }
    $roots = @($env:ProgramFiles, ${env:ProgramFiles(x86)}) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    foreach ($root in $roots) {
        $candidate = Join-Path $root 'Microsoft SDKs\Azure\CLI2\wbin\az.cmd'
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    return $null
}

# Ejecuta az y devuelve exit code + salida de texto (sin volcar stderr a consola).
function Invoke-Az {
    param([string[]]$Arguments)
    $raw = & $script:AzCliPath @Arguments '--only-show-errors' 2>$null
    return [pscustomobject]@{
        ExitCode = $LASTEXITCODE
        Output   = (@($raw) -join "`n")
    }
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$script:AzCliPath = Resolve-AzCli
if ([string]::IsNullOrWhiteSpace($ArchiveDirectory)) {
    $ArchiveDirectory = Join-Path (Join-Path $env:USERPROFILE 'Desktop') 'ibr-deploy'
}

Write-Host ''
Write-Host 'iBr Management - Despliegue a produccion' -ForegroundColor Cyan
Write-Host ("Resource Group : {0}" -f $ResourceGroup)
Write-Host ("App Service    : {0}" -f $AppName)
Write-Host ("SQL Server     : {0}" -f $SqlServer)
Write-Host ("Base de datos  : {0}" -f $Database)
Write-Host ("Key Vault      : {0}" -f $KeyVault)
Write-Host ''

# ---------------------------------------------------------------------------
# 1. Resolver y validar el ZIP
# ---------------------------------------------------------------------------
if ([string]::IsNullOrWhiteSpace($ZipPath)) {
    if (Test-Path -LiteralPath $ArchiveDirectory) {
        $candidate = Get-ChildItem -Path $ArchiveDirectory -Filter 'ibr_management_deploy_*.zip' -File -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($null -ne $candidate) { $ZipPath = $candidate.FullName }
    }
}
if ([string]::IsNullOrWhiteSpace($ZipPath) -or -not (Test-Path -LiteralPath $ZipPath)) {
    Add-Check 'BLOCK' 'ZIP' ("No se encontro el paquete. Ejecuta publish.ps1 o indica -ZipPath. Carpeta: {0}" -f $ArchiveDirectory)
}
else {
    $zipItem = Get-Item -LiteralPath $ZipPath
    Add-Check 'OK' 'ZIP' ("Paquete: {0} ({1:N2} MB, {2})" -f $zipItem.Name, ($zipItem.Length / 1MB), $zipItem.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss'))
}

# ---------------------------------------------------------------------------
# 2. Azure CLI instalado
# ---------------------------------------------------------------------------
$azAvailable = -not [string]::IsNullOrWhiteSpace($script:AzCliPath)
if (-not $azAvailable) {
    Add-Check 'BLOCK' 'Azure CLI' 'az no esta en PATH ni en C:\Program Files\Microsoft SDKs\Azure\CLI2\wbin\. Instala Azure CLI y ejecuta az login.'
}
else {
    Add-Check 'INFO' 'Azure CLI' ("Ruta detectada: {0}" -f $script:AzCliPath)
    $ver = Invoke-Az @('version')
    if ($ver.ExitCode -eq 0) {
        $verText = ($ver.Output -split "`n" | Where-Object { $_ -match 'azure-cli' } | Select-Object -First 1)
        Add-Check 'OK' 'Azure CLI' ("Instalado. {0}" -f $verText.Trim())
    }
    else {
        Add-Check 'WARN' 'Azure CLI' 'Se encontro az pero no respondio a az version.'
    }
}

# ---------------------------------------------------------------------------
# 3. Sesion y suscripcion
# ---------------------------------------------------------------------------
$account = $null
if ($azAvailable) {
    $acc = Invoke-Az @('account', 'show', '-o', 'json')
    if ($acc.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($acc.Output)) {
        Add-Check 'BLOCK' 'Sesion' 'No hay sesion activa en Azure. Ejecuta az login.'
    }
    else {
        try { $account = $acc.Output | ConvertFrom-Json } catch { $account = $null }
        if ($null -eq $account) {
            Add-Check 'BLOCK' 'Sesion' 'No se pudo interpretar az account show.'
        }
        else {
            Add-Check 'OK' 'Sesion' ("Autenticado como {0}" -f $account.user.name)
            if (-not [string]::IsNullOrWhiteSpace($SubscriptionId)) {
                if ($account.id -eq $SubscriptionId) {
                    Add-Check 'OK' 'Suscripcion' ("Suscripcion esperada: {0}" -f $account.id)
                }
                else {
                    Add-Check 'BLOCK' 'Suscripcion' ("Suscripcion actual {0} distinta de la esperada {1}." -f $account.id, $SubscriptionId)
                }
            }
            else {
                Add-Check 'WARN' 'Suscripcion' ("Verifica que sea la correcta: {0} ({1}). Usa -SubscriptionId para fijarla." -f $account.name, $account.id)
            }
        }
    }
}

# ---------------------------------------------------------------------------
# 4. App Service existente y su estado
# ---------------------------------------------------------------------------
$app = $null
$siteConfig = $null
if ($azAvailable -and $null -ne $account) {
    $appResult = Invoke-Az @('webapp', 'show', '--resource-group', $ResourceGroup, '--name', $AppName, '-o', 'json')
    if ($appResult.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($appResult.Output)) {
        Add-Check 'BLOCK' 'App Service' ("No se encontro el App Service {0} en {1}." -f $AppName, $ResourceGroup)
    }
    else {
        try { $app = $appResult.Output | ConvertFrom-Json } catch { $app = $null }
        if ($null -eq $app) {
            Add-Check 'BLOCK' 'App Service' 'No se pudo interpretar la respuesta de az webapp show.'
        }
        else {
            Add-Check 'OK' 'App Service' ("Existe. Estado: {0} | Host: {1} | Kind: {2}" -f $app.state, $app.defaultHostName, $app.kind)
            if ($app.state -ne 'Running') {
                Add-Check 'WARN' 'App Service' 'El App Service no esta en estado Running; el despliegue podria no activarse.'
            }
            $configResult = Invoke-Az @('webapp', 'config', 'show', '--resource-group', $ResourceGroup, '--name', $AppName, '-o', 'json')
            if ($configResult.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($configResult.Output)) {
                try { $siteConfig = $configResult.Output | ConvertFrom-Json } catch { $siteConfig = $null }
            }
        }
    }
}

# ---------------------------------------------------------------------------
# 5. Compatibilidad del runtime con .NET 10
# ---------------------------------------------------------------------------
if ($null -ne $app -and $null -ne $siteConfig) {
    $kind = [string]$app.kind
    $isLinux = $kind -match '(?i)linux'
    $fx = ''
    if ($isLinux) { $fx = [string]$siteConfig.linuxFxVersion }
    else { $fx = [string]$siteConfig.netFrameworkVersion }
    $zipSelfContained = $false
    if (-not [string]::IsNullOrWhiteSpace($ZipPath) -and (Test-Path -LiteralPath $ZipPath)) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $z = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
        try {
            $rc = $z.Entries | Where-Object { $_.FullName.Replace('\', '/') -eq 'Ibr.Web.runtimeconfig.json' } | Select-Object -First 1
            if ($null -ne $rc) {
                $r = New-Object System.IO.StreamReader($rc.Open())
                try { $txt = $r.ReadToEnd() } finally { $r.Dispose() }
                $json = $txt | ConvertFrom-Json
                $zipSelfContained = ($null -ne $json.runtimeOptions.includedFrameworks)
            }
        }
        finally { $z.Dispose() }
    }
    if ($zipSelfContained) {
        Add-Check 'OK' 'Runtime' 'El paquete es self-contained; no depende del runtime instalado en el App Service.'
    }
    elseif ([string]::IsNullOrWhiteSpace($fx)) {
        Add-Check 'WARN' 'Runtime' 'No se pudo determinar el runtime (linuxFxVersion/netFrameworkVersion vacio). Verifica .NET 10 en el App Service.'
    }
    elseif ($fx -match '(?i)(DOTNETCORE\|10|v10\.0|\b10\.0\b)') {
        Add-Check 'OK' 'Runtime' ("Runtime .NET 10 detectado ({0})." -f $fx)
    }
    else {
        Add-Check 'BLOCK' 'Runtime' ("El App Service no esta en .NET 10 ({0}) y el paquete es framework-dependent." -f $fx)
    }
}
elseif ($azAvailable -and $null -ne $account) {
    Add-Check 'WARN' 'Runtime' 'No se pudo leer la configuracion del App Service para verificar .NET 10.'
}

# ---------------------------------------------------------------------------
# 6. Managed Identity habilitada
# ---------------------------------------------------------------------------
if ($azAvailable -and $null -ne $app) {
    $idResult = Invoke-Az @('webapp', 'identity', 'show', '--resource-group', $ResourceGroup, '--name', $AppName, '-o', 'json')
    $principalId = $null
    if ($idResult.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($idResult.Output)) {
        try { $identity = $idResult.Output | ConvertFrom-Json; $principalId = $identity.principalId } catch { $principalId = $null }
    }
    if ([string]::IsNullOrWhiteSpace([string]$principalId)) {
        Add-Check 'BLOCK' 'Managed Identity' 'El App Service no tiene Managed Identity asignada.'
    }
    else {
        Add-Check 'OK' 'Managed Identity' ("Habilitada (principalId: {0})." -f $principalId)
    }
}

# ---------------------------------------------------------------------------
# 7. Configuracion de produccion y estado de servicios automaticos
# ---------------------------------------------------------------------------
$settings = @{}
if ($azAvailable -and $null -ne $app) {
    $settingsResult = Invoke-Az @('webapp', 'config', 'appsettings', 'list', '--resource-group', $ResourceGroup, '--name', $AppName, '-o', 'json')
    if ($settingsResult.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($settingsResult.Output)) {
        try {
            $parsed = $settingsResult.Output | ConvertFrom-Json
            foreach ($s in @($parsed)) {
                if (-not [string]::IsNullOrWhiteSpace($s.name)) { $settings[$s.name] = $s.value }
            }
        }
        catch { Add-Check 'WARN' 'Configuracion' 'No se pudo interpretar la lista de app settings.' }
    }
    else {
        Add-Check 'WARN' 'Configuracion' 'No se pudieron leer los app settings del App Service.'
    }

    $requiredSettings = @(
        @{ Key = 'ASPNETCORE_ENVIRONMENT'; Expect = 'Production' },
        @{ Key = 'KeyVault__Uri'; Expect = $null },
        @{ Key = 'Auth__EntraId__TenantId'; Expect = $null },
        @{ Key = 'Auth__EntraId__ClientId'; Expect = $null }
    )
    foreach ($rs in $requiredSettings) {
        if (-not $settings.ContainsKey($rs.Key) -or [string]::IsNullOrWhiteSpace([string]$settings[$rs.Key])) {
            Add-Check 'BLOCK' 'Configuracion' ("Falta la app setting requerida: {0}" -f $rs.Key)
        }
        elseif ($null -ne $rs.Expect -and [string]$settings[$rs.Key] -ne $rs.Expect) {
            Add-Check 'BLOCK' 'Configuracion' ("{0} debe ser '{1}' (actual: '{2}')." -f $rs.Key, $rs.Expect, $settings[$rs.Key])
        }
        else {
            Add-Check 'OK' 'Configuracion' ("{0} configurado." -f $rs.Key)
        }
    }
    if (-not $settings.ContainsKey('Auth__EntraId__CallbackPath')) {
        Add-Check 'WARN' 'Configuracion' 'Auth__EntraId__CallbackPath no esta definido; se usara el valor por defecto /signin-microsoft.'
    }
    if ($settings.ContainsKey('Database__UseAzureCliAccessToken') -and [string]$settings['Database__UseAzureCliAccessToken'] -eq 'true') {
        Add-Check 'BLOCK' 'Configuracion' 'Database__UseAzureCliAccessToken esta activo en produccion; debe estar ausente o false.'
    }
    if ($settings.ContainsKey('ConnectionStrings__Default')) {
        Add-Check 'WARN' 'Configuracion' 'Existe ConnectionStrings__Default como app setting; la cadena deberia venir de Key Vault.'
    }

    $autoSettings = @(
        @{ Key = 'BackgroundServices__IntegrationScheduler__Enabled'; Default = 'true' },
        @{ Key = 'BackgroundServices__IntegrationScheduler__RevalidationMinutes'; Default = '0' },
        @{ Key = 'BackgroundServices__StaleIntegrationRunsCleanup__Enabled'; Default = 'true' },
        @{ Key = 'CesesAutoSync__Enabled'; Default = 'false' },
        @{ Key = 'CesesNotificaciones__EnvioAutomaticoHabilitado'; Default = 'false' },
        @{ Key = 'VacationAlerts__EnvioHabilitado'; Default = 'false' }
    )
    foreach ($a in $autoSettings) {
        $val = if ($settings.ContainsKey($a.Key)) { [string]$settings[$a.Key] } else { $a.Default }
        if ($a.Key -eq 'BackgroundServices__IntegrationScheduler__Enabled' -and $val -ne 'true') {
            Add-Check 'WARN' 'Servicios' ("{0} = {1}: el planificador esta detenido globalmente." -f $a.Key, $val)
        }
        else {
            Add-Check 'INFO' 'Servicios' ("{0} = {1} (por defecto {2})" -f $a.Key, $val, $a.Default)
        }
    }

    # El cron vive en el proceso web: sin Always On, Azure descarga la app por inactividad
    # y las ejecuciones nocturnas se pierden. Con más de una instancia, el claim atomico y el
    # indice unico evitan duplicados, pero se recomienda una sola instancia o lock distribuido.
    if ($null -ne $siteConfig) {
        if ($null -eq $siteConfig.alwaysOn) {
            Add-Check 'WARN' 'Planificador' 'No se pudo leer Always On en la configuracion del App Service; verificalo en el portal.'
        }
        elseif ($siteConfig.alwaysOn -ne $true) {
            Add-Check 'BLOCK' 'Planificador' 'Always On esta desactivado: el planificador puede no ejecutar los cron nocturnos.'
        }
        else {
            Add-Check 'OK' 'Planificador' 'Always On activo.'
        }

        $workers = 0
        if (-not [int]::TryParse([string]$siteConfig.numberOfWorkers, [ref]$workers)) { $workers = 0 }
        if ($workers -gt 1) {
            Add-Check 'WARN' 'Planificador' ("Hay {0} instancias. El claim atomico evita duplicados, pero se recomienda una sola o revisar el lock." -f $workers)
        }
        elseif ($workers -eq 1) {
            Add-Check 'OK' 'Planificador' 'Una instancia configurada.'
        }

        if (-not [string]::IsNullOrWhiteSpace([string]$siteConfig.healthCheckPath)) {
            Add-Check 'WARN' 'SQL Serverless' ("Health Check configurado en {0}. Si la ruta consulta SQL, puede impedir la pausa automatica." -f $siteConfig.healthCheckPath)
        }
    }

    $minPool = 5
    if ($settings.ContainsKey('Database__MinPoolSize') -and [int]::TryParse([string]$settings['Database__MinPoolSize'], [ref]$minPool) -and $minPool -gt 0) {
        Add-Check 'WARN' 'SQL Serverless' ("Database__MinPoolSize = {0}. Las conexiones inactivas del pool pueden retrasar o impedir la pausa automatica; evalua 0." -f $minPool)
    }
}

# ---------------------------------------------------------------------------
# 8. Secretos necesarios en Key Vault (sin imprimir valores)
# ---------------------------------------------------------------------------
$connectionStringSecret = $null
if ($azAvailable -and $null -ne $account) {
    $kvExists = Invoke-Az @('keyvault', 'show', '--name', $KeyVault, '-o', 'json')
    if ($kvExists.ExitCode -ne 0) {
        Add-Check 'BLOCK' 'Key Vault' ("No se encontro el Key Vault {0} o no hay permisos." -f $KeyVault)
    }
    else {
        Add-Check 'OK' 'Key Vault' ("Key Vault accesible: {0}" -f $KeyVault)

        $secretNames = @('ConnectionStrings--Default', 'Auth--EntraId--ClientSecret')
        foreach ($name in $secretNames) {
            $secretResult = Invoke-Az @('keyvault', 'secret', 'show', '--vault-name', $KeyVault, '--name', $name, '--query', 'id', '-o', 'tsv')
            if ($secretResult.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($secretResult.Output)) {
                Add-Check 'OK' 'Key Vault' ("Secreto presente: {0}" -f $name)
            }
            else {
                Add-Check 'BLOCK' 'Key Vault' ("No se pudo confirmar el secreto {0} (revisa existencia o permisos)." -f $name)
            }
        }

        $csValue = Invoke-Az @('keyvault', 'secret', 'show', '--vault-name', $KeyVault, '--name', 'ConnectionStrings--Default', '--query', 'value', '-o', 'tsv')
        if ($csValue.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($csValue.Output)) {
            $connectionStringSecret = $csValue.Output.Trim()
            # Solo se extrae el modo de autenticacion; el valor completo nunca se imprime.
            $authMatch = [regex]::Match($connectionStringSecret, '(?i)Authentication\s*=\s*([^;]+)')
            $authMode = if ($authMatch.Success) { $authMatch.Groups[1].Value.Trim() } else { '' }
            $hasPassword = $connectionStringSecret -match '(?i)(Password|Pwd)\s*='
            $hasUser = $connectionStringSecret -match '(?i)(User ID|Uid)\s*='
            if ($authMode -match '(?i)^Active Directory (Default|Managed Identity|MSI)$') {
                Add-Check 'OK' 'Conexion SQL' ("Autenticacion efectiva: Authentication={0}. Con Managed Identity habilitada no usa contrasena." -f $authMode)
            }
            elseif (-not [string]::IsNullOrWhiteSpace($authMode)) {
                Add-Check 'BLOCK' 'Conexion SQL' ("La cadena usa Authentication={0}; se esperaba Active Directory Default o Managed Identity." -f $authMode)
            }
            elseif ($hasPassword -or $hasUser) {
                Add-Check 'BLOCK' 'Conexion SQL' 'La cadena de conexion incluye credenciales explicitas; no usa Managed Identity.'
            }
            else {
                Add-Check 'WARN' 'Conexion SQL' 'No se pudo confirmar el modo Authentication en la cadena de conexion de Key Vault.'
            }
        }
        else {
            Add-Check 'WARN' 'Conexion SQL' 'No se pudo leer la cadena de conexion para validar Managed Identity.'
        }
    }
}

# ---------------------------------------------------------------------------
# 8b. Esquema requerido por funcionalidades vigentes (solo lectura)
# ---------------------------------------------------------------------------
# Lista curada segun los portales/secciones activos. Se excluyen las tablas
# retiradas intencionalmente en la simplificacion de Vacaciones (ReporteExcel,
# Conciliacion, AsignacionBorrador, Periodos, Cierres, Movimientos_Auditoria,
# MasterSnapshot, MasterState, Auditoria_Discrepancias) y tablas legacy de
# identidad (UserRoles). No se valida indiscriminadamente todo el DbContext.
if (-not $SkipSchemaCheck -and $azAvailable -and $null -ne $account) {
    $requiredTables = @(
        'Usuarios','Usuarios_Roles','Roles','Permissions','Portals','PortalSections','UserPortals',
        'Empleados','EmpleadoPeriodos','Companies','Areas','Cargos','Cargos_Areas',
        'IntegrationConnections','IntegrationEndpoints','IntegrationRuns','Log_Impersonation',
        'Convenios_Acumulacion','Acuerdos_Compra','SyncBukLog',
        'Vacaciones_Definitions','Vacaciones_ApiBuk','Vacaciones_LedgerFinal','Vacaciones_Movimientos',
        'Solicitudes_Vacaciones','Solicitud_Asignaciones','Planificacion_Vacaciones',
        'Planificacion_Envios','Planificacion_Envios_Detalle','Planificacion_Conciliacion_Log',
        'Vacaciones_Alertas','Vacaciones_Alertas_Detalle','Vacaciones_Notificaciones',
        'Indicadores_Snapshot_Mensual','Indicadores_PoliticaVencidos','MPAV_Periodos','MPAV_Bloques','MPAV_Config','MPAV_Auditoria',
        'CesadoProceso','CesadoProcesoActivos','CesadoProcesoHistorial','TrasladoActivos','TrasladoActivosHistorial',
        'ZohoKardex','ZohoKardexDetalle','ZohoKardexHistorial','ZohoSyncEstado','ZohoSyncLog',
        'PortalExternoAcceso','PortalExternoConsultaLog'
    )
    try {
        try { Add-Type -AssemblyName System.Data -ErrorAction Stop }
        catch { Add-Type -AssemblyName System.Data.SqlClient -ErrorAction Stop }
        $sqlToken = (& $script:AzCliPath account get-access-token --resource https://database.windows.net --query accessToken -o tsv --only-show-errors 2>$null) -join ''
        if ([string]::IsNullOrWhiteSpace($sqlToken)) { throw 'Azure CLI no devolvio token para Azure SQL.' }
        $sqlConnection = New-Object System.Data.SqlClient.SqlConnection
        $sqlConnection.ConnectionString = ("Server={0}.database.windows.net;Database={1};Encrypt=True;TrustServerCertificate=False;Connect Timeout=60" -f $SqlServer, $Database)
        $sqlConnection.AccessToken = $sqlToken.Trim()
        $sqlConnection.Open()
        try {
            $missingTables = @()
            foreach ($table in $requiredTables) {
                $cmd = $sqlConnection.CreateCommand()
                $cmd.CommandText = 'SELECT COUNT(*) FROM sys.tables WHERE name = @name;'
                $cmd.Parameters.Add('@name', [System.Data.SqlDbType]::NVarChar, 128) | Out-Null
                $cmd.Parameters['@name'].Value = $table
                $exists = [int]$cmd.ExecuteScalar()
                $cmd.Dispose()
                if ($exists -eq 0) { $missingTables += $table }
            }
            if ($missingTables.Count -gt 0) {
                Add-Check 'BLOCK' 'Esquema' ("Faltan tablas requeridas por funcionalidades vigentes: {0}" -f ($missingTables -join ', '))
            }
            else {
                Add-Check 'OK' 'Esquema' ("{0} tablas requeridas por los flujos vigentes estan presentes." -f $requiredTables.Count)
            }

            $requiredColumns = @{
                'Indicadores_Snapshot_Mensual' = @('PoliticaVencidos', 'DiasExcluidosPolitica', 'DiasTruncosExcluidos')
            }
            $missingColumns = @()
            foreach ($table in $requiredColumns.Keys) {
                foreach ($column in $requiredColumns[$table]) {
                    $cmd = $sqlConnection.CreateCommand()
                    $cmd.CommandText = 'SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(@table) AND name = @column;'
                    $cmd.Parameters.Add('@table', [System.Data.SqlDbType]::NVarChar, 128) | Out-Null
                    $cmd.Parameters['@table'].Value = $table
                    $cmd.Parameters.Add('@column', [System.Data.SqlDbType]::NVarChar, 128) | Out-Null
                    $cmd.Parameters['@column'].Value = $column
                    $exists = [int]$cmd.ExecuteScalar()
                    $cmd.Dispose()
                    if ($exists -eq 0) { $missingColumns += "$table.$column" }
                }
            }
            if ($missingColumns.Count -gt 0) {
                Add-Check 'BLOCK' 'Esquema' ("Faltan columnas requeridas por Indicadores: {0}" -f ($missingColumns -join ', '))
            }
            else {
                Add-Check 'OK' 'Esquema' 'Columnas de política mensual de Indicadores presentes.'
            }
        }
        finally {
            $sqlConnection.Close()
            $sqlConnection.Dispose()
        }
    }
    catch {
        Add-Check 'WARN' 'Esquema' ("No se pudo validar el esquema en Azure SQL: {0}" -f $_.Exception.Message)
    }
}
elseif ($SkipSchemaCheck) {
    Add-Check 'INFO' 'Esquema' 'Validacion de esquema omitida por -SkipSchemaCheck.'
}

# ---------------------------------------------------------------------------
# 9. Integridad del ZIP (SHA256 + contenido basico)
# ---------------------------------------------------------------------------
if (-not [string]::IsNullOrWhiteSpace($ZipPath) -and (Test-Path -LiteralPath $ZipPath)) {
    $actualHash = (Get-FileHash -LiteralPath $ZipPath -Algorithm SHA256).Hash
    $sidecar = "$ZipPath.sha256.txt"
    if (Test-Path -LiteralPath $sidecar) {
        $expectedHash = ((Get-Content -LiteralPath $sidecar -Raw) -split '\s+')[0].Trim().ToUpperInvariant()
        if ($expectedHash -eq $actualHash) {
            Add-Check 'OK' 'Integridad' ("SHA256 coincide con el sidecar: {0}" -f $actualHash)
        }
        else {
            Add-Check 'BLOCK' 'Integridad' ("SHA256 no coincide. Esperado {0}, actual {1}." -f $expectedHash, $actualHash)
        }
    }
    else {
        Add-Check 'WARN' 'Integridad' ("Sin sidecar .sha256.txt; hash calculado: {0}" -f $actualHash)
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        $entries = @($z.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
        $backslashEntries = @($z.Entries | Where-Object { $_.FullName.Contains('\') })
        if ($backslashEntries.Count -gt 0) {
            Add-Check 'BLOCK' 'Integridad' ("El ZIP contiene {0} entrada(s) con backslash; App Service Linux las rechaza. Ejemplo: {1}" -f $backslashEntries.Count, $backslashEntries[0].FullName)
        }
        else {
            Add-Check 'OK' 'Integridad' 'Rutas internas del ZIP usan / y no contienen backslash (compatibles con Linux).'
        }
        $bad = @($entries | Where-Object { $_ -match '(^|/)App_Data/|(?i)\.(log|tmp|trx)$|(?i)(msal_token_cache|msal_http_cache|azureProfile|ibr-azure-cli|token_cache)|(?i)(^|/)secrets\.json$|(?i)(data_cese|data_master|employees\.json)' })
        if ($bad.Count -gt 0) {
            Add-Check 'BLOCK' 'Integridad' ("El ZIP contiene entradas prohibidas: {0}" -f (($bad | Select-Object -First 5) -join '; '))
        }
        else {
            Add-Check 'OK' 'Integridad' 'El ZIP no contiene App_Data, logs, caches de Azure CLI ni datos de prueba.'
        }
        $missing = @()
        foreach ($req in @('Ibr.Web.dll', 'Ibr.Web.runtimeconfig.json', 'appsettings.json')) {
            if ($entries -notcontains $req) { $missing += $req }
        }
        if (@($entries | Where-Object { $_ -match '^wwwroot/' }).Count -eq 0) { $missing += 'wwwroot/' }
        if ($missing.Count -gt 0) {
            Add-Check 'BLOCK' 'Integridad' ("Faltan archivos requeridos en el ZIP: {0}" -f ($missing -join ', '))
        }
        else {
            Add-Check 'OK' 'Integridad' 'El ZIP contiene DLL principal, runtimeconfig, appsettings y wwwroot.'
        }
    }
    finally { $z.Dispose() }
}

# ---------------------------------------------------------------------------
# 10. Migraciones SQL pendientes (advertencia, no se aplican automaticamente)
# ---------------------------------------------------------------------------
$migrationsDir = Join-Path $repoRoot 'db\migrations'
if (Test-Path -LiteralPath $migrationsDir) {
    $sqlFiles = @(Get-ChildItem -Path $migrationsDir -Filter '*.sql' -File | Sort-Object Name)
    $latest = if ($sqlFiles.Count -gt 0) { $sqlFiles[-1].Name } else { '(ninguno)' }
    Add-Check 'WARN' 'SQL' ("Revisa si hay migraciones pendientes ({0} scripts; ultimo: {1}). NO se aplican automaticamente; ejecutalas manualmente antes del despliegue." -f $sqlFiles.Count, $latest)
    $gitCmd = Get-Command git -ErrorAction SilentlyContinue
    if ($gitCmd) {
        $sqlChanges = @(& git -C $repoRoot status --porcelain -- db/migrations 2>$null | Where-Object { $_ -match '(?i)\.sql\s*$' })
        if ($sqlChanges.Count -gt 0) {
            Add-Check 'WARN' 'SQL' ("Hay {0} archivo(s) SQL nuevos o modificados en el repositorio." -f $sqlChanges.Count)
        }
    }
}
else {
    Add-Check 'WARN' 'SQL' 'No se encontro db\migrations; confirma manualmente el estado del esquema en Azure SQL.'
}

# ---------------------------------------------------------------------------
# Resumen y decision
# ---------------------------------------------------------------------------
Show-Summary
$blockCount = Get-LevelCount 'BLOCK'
if ($blockCount -gt 0) {
    Write-Host 'Despliegue CANCELADO por bloqueadores. Corrige y vuelve a ejecutar el preflight.' -ForegroundColor Red
    exit 1
}
if (Get-LevelCount 'WARN' -gt 0) {
    Write-Host 'Hay advertencias. Revisa cada punto anterior antes de confirmar.' -ForegroundColor Yellow
}
if ($PreflightOnly) {
    Write-Host 'Preflight completado (PreflightOnly): no se desplego nada.' -ForegroundColor Cyan
    exit 0
}

# ---------------------------------------------------------------------------
# Confirmacion explicita
# ---------------------------------------------------------------------------
if (-not $SkipConfirmation) {
    Write-Host ''
    Write-Host ("Vas a desplegar {0} en {1} ({2})." -f $zipItem.Name, $AppName, $ResourceGroup) -ForegroundColor Yellow
    Write-Host 'No se ejecutaran migraciones SQL ni se modificara infraestructura.' -ForegroundColor Yellow
    $answer = Read-Host "Escribe DEPLOY para confirmar"
    if ($answer -ne 'DEPLOY') {
        Write-Host 'Despliegue cancelado por el usuario.' -ForegroundColor Yellow
        exit 1
    }
}

# ---------------------------------------------------------------------------
# Despliegue
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host 'Ejecutando az webapp deploy ...' -ForegroundColor Cyan
& $script:AzCliPath webapp deploy --resource-group $ResourceGroup --name $AppName --src-path $ZipPath --type zip --only-show-errors
$deployCode = $LASTEXITCODE
if ($deployCode -ne 0) {
    Add-Check 'BLOCK' 'Despliegue' ("az webapp deploy fallo con codigo {0}." -f $deployCode)
    Show-Summary
    Write-Host 'Revisa los logs: az webapp log tail --resource-group <rg> --name <app>' -ForegroundColor Red
    exit 1
}
Add-Check 'OK' 'Despliegue' 'az webapp deploy finalizo correctamente.'

# ---------------------------------------------------------------------------
# Verificacion posterior
# ---------------------------------------------------------------------------
$hostName = $null
if ($null -ne $app -and -not [string]::IsNullOrWhiteSpace([string]$app.defaultHostName)) {
    $hostName = [string]$app.defaultHostName
}
if ([string]::IsNullOrWhiteSpace($hostName) -and $azAvailable) {
    $h = Invoke-Az @('webapp', 'show', '--resource-group', $ResourceGroup, '--name', $AppName, '--query', 'defaultHostName', '-o', 'tsv')
    if ($h.ExitCode -eq 0) { $hostName = $h.Output.Trim() }
}

if (-not [string]::IsNullOrWhiteSpace($hostName)) {
    $healthUrl = "https://$hostName/health/live"
    Write-Host ("Consultando {0} ..." -f $healthUrl) -ForegroundColor Cyan
    $liveOk = $false
    for ($i = 1; $i -le 6; $i++) {
        try {
            $response = Invoke-WebRequest -Uri $healthUrl -UseBasicParsing -TimeoutSec 30
            if ($response.StatusCode -eq 200) { $liveOk = $true; break }
        }
        catch {
            Start-Sleep -Seconds 10
        }
    }
    if ($liveOk) {
        Add-Check 'OK' 'Health' ("{0} respondio 200." -f $healthUrl)
    }
    else {
        Add-Check 'WARN' 'Health' ("{0} no respondio 200 tras varios intentos. Revisa errores de arranque." -f $healthUrl)
    }
}
else {
    Add-Check 'WARN' 'Health' 'No se pudo obtener el host publico del App Service.'
}

Show-Summary

Write-Host ''
Write-Host '================ DESPLIEGUE FINALIZADO ================' -ForegroundColor Cyan
if (-not [string]::IsNullOrWhiteSpace($hostName)) {
    Write-Host ("URL publica : https://{0}" -f $hostName)
    Write-Host ("Health live : https://{0}/health/live" -f $hostName)
}
Write-Host ("Paquete     : {0}" -f $ZipPath)
Write-Host '=====================================================' -ForegroundColor Cyan

Write-Host ''
Write-Host 'Verificaciones funcionales manuales:' -ForegroundColor Cyan
Write-Host '  1. Abrir /login y autenticarse (redirige a /dashboard).'
Write-Host '  2. Confirmar cookie __Host-ibr.auth (Secure, HttpOnly, SameSite=Lax).'
Write-Host '  3. Con sesion, GET /health/ready debe responder 200.'
Write-Host '  4. Revisar /admin/conexiones sin insignias de "Secreto no configurado".'
Write-Host '  5. Revisar logs del planificador y ausencia de errores de arranque.'
Write-Host '  6. Validar una operacion de solo lectura clave del portal.'
Write-Host ''
Write-Host 'Si hay errores de arranque: az webapp log tail --resource-group <rg> --name <app>' -ForegroundColor Yellow
Write-Host 'Diagnostico completo: az webapp log download --resource-group <rg> --name <app> --log-file app.zip' -ForegroundColor Yellow

if (Get-LevelCount 'BLOCK' -gt 0) {
    Write-Host 'El despliegue termino con bloqueadores posteriores. Revisa el resumen.' -ForegroundColor Red
    exit 1
}
exit 0
