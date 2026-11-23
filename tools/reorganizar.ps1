#Requires -Version 5.1
<#
.SYNOPSIS
    Deja el repositorio ordenado por carpetas: assets, portales y limpieza del soporte .env.

.DESCRIPTION
    Compatible con Windows PowerShell 5.1 (no necesita pwsh ni instalar nada).

    Hace cuatro cosas, en este orden:

      1. Limpieza      elimina .env, src/Ibr.Web/DotEnv.cs y la copia suelta de ibr_logo.png.
      2. Assets        mueve logo, favicon y app.css a wwwroot/img/brand y wwwroot/css,
                       y reescribe las referencias en los .razor.
      3. Portales      mueve las páginas de cada portal a Components/Portals/<Portal>/.
      4. Documentación actualiza las rutas citadas en AGENTS.md y docs/ui-standards.md.

    Uso, desde la raíz del repositorio:

        powershell -ExecutionPolicy Bypass -File .\tools\reorganizar.ps1 -WhatIf   # previsualizar
        powershell -ExecutionPolicy Bypass -File .\tools\reorganizar.ps1           # aplicar

    Luego:

        dotnet build
        dotnet test

.NOTES
    Idempotente: si un archivo ya está en su destino, se omite.
    Escribe siempre UTF-8 sin BOM, para no ensuciar los .razor ni los .md.
#>
[CmdletBinding(SupportsShouldProcess)]
param()

$ErrorActionPreference = 'Stop'

$root       = Split-Path -Parent $PSScriptRoot
$web        = Join-Path $root 'src/Ibr.Web'
$components = Join-Path $web 'Components'
$wwwroot    = Join-Path $web 'wwwroot'
$pages      = Join-Path $components 'Pages'
$portals    = Join-Path $components 'Portals'

Set-Location $root
Write-Host "Repositorio: $root" -ForegroundColor Cyan
Write-Host "PowerShell:  $($PSVersionTable.PSVersion)" -ForegroundColor DarkGray
if ($WhatIfPreference) { Write-Host "Modo -WhatIf: no se modifica nada." -ForegroundColor Yellow }

# ── Utilidades ────────────────────────────────────────────────────────────────

function Get-RepoRelativePath([string]$Path) {
    $base = [IO.Path]::GetFullPath($root)
    if (-not $base.EndsWith([IO.Path]::DirectorySeparatorChar)) { $base = $base + [IO.Path]::DirectorySeparatorChar }
    $full = [IO.Path]::GetFullPath($Path)
    if ($full.StartsWith($base, [StringComparison]::OrdinalIgnoreCase)) { return $full.Substring($base.Length) }
    return $full
}

function Assert-InRepo([string]$Path) {
    $full = [IO.Path]::GetFullPath($Path)
    $base = [IO.Path]::GetFullPath($root)
    if (-not $full.StartsWith($base, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Ruta fuera del repositorio: $full"
    }
    return $full
}

function Move-RepoItem([string]$From, [string]$To) {
    if (-not (Test-Path -LiteralPath $From)) { return }
    $target = Assert-InRepo $To
    $dir = Split-Path -Parent $target
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    if (Test-Path -LiteralPath $target) { Write-Warning "Ya existe, se omite: $To"; return }
    Move-Item -LiteralPath $From -Destination $target -WhatIf:$WhatIfPreference
    if (-not $WhatIfPreference) { Write-Host ("  movido   {0}  ->  {1}" -f (Split-Path -Leaf $From), (Get-RepoRelativePath $target)) }
}

function Remove-RepoItem([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $target = Assert-InRepo $Path
    Remove-Item -LiteralPath $target -Force -Recurse -WhatIf:$WhatIfPreference
    if (-not $WhatIfPreference) { Write-Host ("  borrado  {0}" -f (Get-RepoRelativePath $target)) }
}

function Write-TextFile([string]$Path, [string]$Text) {
    $encoding = New-Object System.Text.UTF8Encoding($false)
    [IO.File]::WriteAllText($Path, $Text, $encoding)
}

# ── 1. Limpieza de restos ─────────────────────────────────────────────────────

Write-Host "`n[1/4] Limpieza" -ForegroundColor Cyan
Remove-RepoItem (Join-Path $root '.env')
Remove-RepoItem (Join-Path $web 'DotEnv.cs')

# El logo de la raíz es una copia del que sirve wwwroot. Si son idénticos se borra;
# si difieren, se conserva como fuente de marca en docs/assets.
$rootLogo = Join-Path $root 'ibr_logo.png'
$webLogo  = Join-Path $wwwroot 'ibr_logo.png'
if ((Test-Path -LiteralPath $rootLogo) -and (Test-Path -LiteralPath $webLogo)) {
    $hashRoot = (Get-FileHash -LiteralPath $rootLogo -Algorithm SHA256).Hash
    $hashWeb  = (Get-FileHash -LiteralPath $webLogo  -Algorithm SHA256).Hash
    if ($hashRoot -eq $hashWeb) {
        Remove-RepoItem $rootLogo
    }
    else {
        Write-Warning "ibr_logo.png de la raíz difiere del de wwwroot: se conserva en docs/assets."
        Move-RepoItem $rootLogo (Join-Path $root 'docs/assets/ibr-logo.png')
    }
}
elseif (Test-Path -LiteralPath $rootLogo) {
    Move-RepoItem $rootLogo (Join-Path $wwwroot 'img/brand/ibr-logo.png')
}

# ── 2. Assets ─────────────────────────────────────────────────────────────────

Write-Host "`n[2/4] Assets" -ForegroundColor Cyan
$brand = Join-Path $wwwroot 'img/brand'
$css   = Join-Path $wwwroot 'css'
New-Item -ItemType Directory -Path $brand -Force | Out-Null

Move-RepoItem (Join-Path $wwwroot 'ibr_logo.png') (Join-Path $brand 'ibr-logo.png')
Move-RepoItem (Join-Path $wwwroot 'favicon.png')  (Join-Path $brand 'favicon.png')
Move-RepoItem (Join-Path $wwwroot 'app.css')      (Join-Path $css 'app.css')

$replacements = @(
    @{ Pattern = '/ibr_logo\.png';        Value = '/img/brand/ibr-logo.png' },
    @{ Pattern = 'href="favicon\.png"';   Value = 'href="img/brand/favicon.png"' },
    @{ Pattern = '@Assets\["app\.css"\]'; Value = '@Assets["css/app.css"]' }
)

$razorFiles = Get-ChildItem -LiteralPath $components -Recurse -Filter '*.razor' -File
$touched = 0
foreach ($file in $razorFiles) {
    $text = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8
    if ([string]::IsNullOrEmpty($text)) { continue }
    $updated = $text
    foreach ($rule in $replacements) { $updated = $updated -replace $rule.Pattern, $rule.Value }
    if ($updated -ne $text) {
        if ($WhatIfPreference) {
            Write-Host ("  [whatif] referencia a reescribir en {0}" -f (Get-RepoRelativePath $file.FullName))
        }
        else {
            Write-TextFile $file.FullName $updated
            Write-Host ("  referencia actualizada en {0}" -f (Get-RepoRelativePath $file.FullName))
        }
        $touched++
    }
}
if (-not $WhatIfPreference) { Write-Host "  $touched archivo(s) con referencias reescritas" }

# ── 3. Portales ───────────────────────────────────────────────────────────────

Write-Host "`n[3/4] Portales" -ForegroundColor Cyan

$vacaciones = @(
    'MatrixBlock.razor',
    'VacationPlanDialog.razor',
    'VacationSettings.razor',
    'VacationDashboard.razor',
    'CollaboratorDetailDialog.razor',
    'VacationExceptions.razor',
    'VacationBalances.razor',
    'VacationPeriods.razor',
    'VacationRequests.razor',
    'VacationRequestDetail.razor'
)

$maestros = @(
    'MasterData.razor',
    'PortalSections.razor',
    'IntegrationConnections.razor'
)

foreach ($name in $vacaciones) {
    foreach ($origin in @((Join-Path $pages "Portals/ControlVacaciones/$name"), (Join-Path $pages $name))) {
        if (Test-Path -LiteralPath $origin) {
            Move-RepoItem $origin (Join-Path $portals "ControlVacaciones/$name")
            break
        }
    }
}

foreach ($name in $maestros) {
    Move-RepoItem (Join-Path $pages $name) (Join-Path $portals "GestionMaestros/$name")
}

# CSS con alcance: Blazor exige que "X.razor.css" viva junto a "X.razor".
# Al mover el componente, el CSS se queda atrás y el build falla con BLAZOR102.
$orphanCss = Get-ChildItem -LiteralPath $pages -Recurse -File -Filter '*.razor.css'
foreach ($css in $orphanCss) {
    $component = $css.FullName.Substring(0, $css.FullName.Length - 4)   # X.razor.css -> X.razor
    if (Test-Path -LiteralPath $component) { continue }                  # ya tiene su componente al lado
    $name = [IO.Path]::GetFileName($component)
    $match = Get-ChildItem -LiteralPath $portals -Recurse -File -Filter $name -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($match) {
        Move-RepoItem $css.FullName ($match.FullName + '.css')
    }
    else {
        Write-Warning "CSS sin componente asociado, revisar a mano: $($css.Name)"
    }
}

# Carpetas vacías que quedan tras mover
foreach ($dir in @((Join-Path $pages 'Portals/ControlVacaciones'), (Join-Path $pages 'Portals'))) {
    if (Test-Path -LiteralPath $dir) {
        $content = @(Get-ChildItem -LiteralPath $dir -Recurse -File -Force)
        if ($content.Count -eq 0) { Remove-RepoItem $dir }
        else { Write-Warning "Carpeta con contenido, revisar a mano: $dir" }
    }
}

# ── 4. Documentación ──────────────────────────────────────────────────────────

Write-Host "`n[4/4] Documentación" -ForegroundColor Cyan

$docReplacements = @(
    # Rutas largas primero para que no las pise la regla genérica.
    @{ Pattern = 'src/Ibr\.Web/Components/Pages/MasterData\.razor';        Value = 'src/Ibr.Web/Components/Portals/GestionMaestros/MasterData.razor' },
    @{ Pattern = 'Components/Pages/MasterData\.razor';                     Value = 'Components/Portals/GestionMaestros/MasterData.razor' },
    @{ Pattern = 'Components/Pages/PortalSections\.razor';                 Value = 'Components/Portals/GestionMaestros/PortalSections.razor' },
    @{ Pattern = 'Components/Pages/IntegrationConnections\.razor';         Value = 'Components/Portals/GestionMaestros/IntegrationConnections.razor' },
    @{ Pattern = 'Components/Pages/Portals/';                              Value = 'Components/Portals/' }
)

foreach ($doc in @('AGENTS.md', 'docs/ui-standards.md')) {
    $path = Join-Path $root $doc
    if (-not (Test-Path -LiteralPath $path)) { continue }
    $text = Get-Content -LiteralPath $path -Raw -Encoding UTF8
    $updated = $text
    foreach ($rule in $docReplacements) { $updated = $updated -replace $rule.Pattern, $rule.Value }
    if ($updated -ne $text) {
        if ($WhatIfPreference) {
            Write-Host "  [whatif] rutas a actualizar en $doc"
        }
        else {
            Write-TextFile $path $updated
            Write-Host "  rutas actualizadas en $doc"
        }
    }
}

# ── Resumen ───────────────────────────────────────────────────────────────────

Write-Host "`nListo." -ForegroundColor Green
Write-Host "Siguiente paso obligatorio:"
Write-Host "    dotnet build" -ForegroundColor Gray
Write-Host "    dotnet test"  -ForegroundColor Gray
Write-Host "Si algo falla, busca referencias a las rutas anteriores:" -ForegroundColor Gray
Write-Host "    Select-String -Path src\Ibr.Web\*.razor,AGENTS.md,docs\*.md -Pattern 'Components/Pages/Portals|/ibr_logo.png|favicon.png' -Recurse" -ForegroundColor Gray
