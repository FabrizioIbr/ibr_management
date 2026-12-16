# Scripts de publicación y despliegue — Ibr.Management

Automatizan la preparación del paquete de producción y el despliegue en Azure App Service,
sin ejecutar migraciones SQL ni modificar infraestructura. Compatibles con **Windows
PowerShell 5.1** y **PowerShell 7** (`pwsh`). No contienen credenciales ni imprimen secretos.

```
scripts/
├── publish.ps1   # Verifica, publica y empaqueta (no despliega)
├── deploy.ps1    # Preflight y despliegue en Azure (no migra BD)
└── README.md     # Este documento
```

## Requisitos

| Herramienta | Uso | Verificación |
|---|---|---|
| .NET SDK 10 | `publish.ps1` | `dotnet --list-sdks` |
| Git | Estado del repositorio y scripts SQL | `git --version` |
| Azure CLI | `deploy.ps1` | `az version` (se detecta en PATH o en `C:\Program Files\Microsoft SDKs\Azure\CLI2\wbin\`) |
| Sesión Azure | `deploy.ps1` | `az login` |

Infraestructura de producción esperada (valores por defecto de `deploy.ps1`):

| Recurso | Nombre |
|---|---|
| Resource Group | `rg-ibrmanagement-prod` |
| App Service | `app-ibrmanagement-prod` |
| SQL Server | `sql-ibrmanagement-prod` |
| Base de datos | `sqldb-ibrmanagement` |
| Key Vault | `kv-ibrmanagement-prod` |

---

## 1. Publicación (`publish.ps1`)

### Qué hace

1. Verifica SDK .NET 10, existencia de `src/Ibr.Web/Ibr.Web.csproj`.
2. Informa rama, último commit y cambios pendientes de Git (**no bloquea**).
3. Detecta scripts SQL nuevos o modificados en `db/migrations` (solo advierte).
4. Revisa configuraciones no secretas de `appsettings.json`.
5. Escanea el código en busca de secretos hardcodeados (**bloquea** si encuentra).
6. Confirma que `Ibr.Web.csproj` excluye `App_Data` y archivos sensibles.
7. Ejecuta `dotnet publish` en **Release**, **framework-dependent**, en un directorio
   temporal limpio **fuera del repositorio** (`%TEMP%\ibr_publish_<fecha>`).
8. Comprime únicamente el resultado del publish en
   `%USERPROFILE%\Desktop\ibr-deploy\ibr_management_deploy_yyyyMMdd_HHmmss.zip` usando
   `System.IO.Compression.ZipArchive` (no `Compress-Archive`), con nombres de entrada
   normalizados a `/` para compatibilidad con App Service Linux.
9. Inspecciona el ZIP: bloquea si contiene `App_Data`, logs, temporales, cachés de
   Azure CLI, `secrets.json`, certificados, datos de prueba **o cualquier entrada con
   backslash** (`\`), que rompería el despliegue en Linux.
10. Confirma presencia de DLL, `wwwroot`, `appsettings.json` y archivos de ejecución.
11. Genera `SHA256` y un sidecar `<zip>.sha256.txt`.
12. Conserva todas las versiones anteriores con nombre fechado.

### Uso

```powershell
# Publicación estándar (Windows PowerShell 5.1)
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1

# PowerShell 7
pwsh -File .\scripts\publish.ps1

# Solo verificaciones, sin publicar ni empaquetar
pwsh -File .\scripts\publish.ps1 -ChecksOnly

# Carpeta de archivos personalizada
pwsh -File .\scripts\publish.ps1 -ArchiveDirectory D:\deploy\ibr
```

### Resultado esperado

- Código de salida `0` y mensaje *Paquete listo para despliegue*.
- Código de salida `1` si existe cualquier bloqueador; en ese caso **no se genera** el ZIP
  (o se elimina si no supera la inspección).
- Las advertencias (Git sucio, scripts SQL pendientes, etc.) no impiden publicar, pero deben
  revisarse antes de desplegar.

### Verificación de secretos

El script revisa `src/**` y los `appsettings*.json` buscando claves privadas, `ClientSecret`
o `client_secret` literales, `Password=`/`Pwd=` con valor, `AccountKey`, tokens SAS, bearer
tokens y `CLIENT_SECRET=` con valor. Si aparece algo, **bloquea** la publicación: mueve el
valor a Key Vault o User Secrets y vuelve a ejecutar.

---

## 2. Despliegue (`deploy.ps1`)

### Qué hace (preflight, sin desplegar)

1. Resuelve el ZIP: `-ZipPath` o el más reciente de `Desktop\ibr-deploy`.
2. Comprueba Azure CLI instalado y sesión activa (`az account show`).
3. Verifica la suscripción (usa `-SubscriptionId` para fijarla).
4. Confirma que el App Service existe y su estado.
5. Comprueba el runtime .NET 10 (o que el ZIP sea self-contained).
6. Verifica Managed Identity habilitada.
7. Revisa app settings requeridas: `ASPNETCORE_ENVIRONMENT=Production`, `KeyVault__Uri`,
   `Auth__EntraId__TenantId`, `Auth__EntraId__ClientId`, y que no esté activo
   `Database__UseAzureCliAccessToken`.
8. Verifica la existencia de los secretos `ConnectionStrings--Default` y
   `Auth--EntraId--ClientSecret` en Key Vault **sin imprimir sus valores**.
9. Comprueba que la cadena de conexión use **Active Directory Managed Identity** (solo
   reporta el modo `Authentication`, nunca el valor).
10. Valida en solo lectura el esquema de las **tablas requeridas por las funcionalidades
    vigentes** (lista curada). Excluye las tablas retiradas intencionalmente en la
    simplificación de Vacaciones (`ReporteExcel`, `Conciliacion`, `AsignacionBorrador`,
    `Periodos`, `Cierres`, `Movimientos_Auditoria`, `MasterSnapshot`, `MasterState`,
    `Auditoria_Discrepancias`) y tablas legacy de identidad (`UserRoles`).
11. Valida el `SHA256` del ZIP contra el sidecar y su contenido.
12. Advierte sobre migraciones SQL pendientes (no las aplica).
13. Informa el estado de los servicios automáticos (`IntegrationScheduler`,
    `StaleIntegrationRunsCleanup`, `CesesAutoSync`, `CesesNotificaciones`).

### Decisión y confirmación

- **Bloqueador** → cancela el despliegue con código `1`.
- **Advertencia** → explica qué revisar; no cancela.
- Si todo está correcto, pide escribir literalmente `DEPLOY` antes de ejecutar
  `az webapp deploy` (o usa `-SkipConfirmation` en automatización controlada).

### Qué hace (después del despliegue)

- Verifica el código de salida de `az webapp deploy`.
- Consulta `https://<app>.azurewebsites.net/health/live` con reintentos.
- Muestra la URL pública.
- Advierte si no responde y sugiere revisar logs de arranque.
- Lista verificaciones funcionales manuales.

### Uso

```powershell
# Preflight sin desplegar (recomendado primero)
pwsh -File .\scripts\deploy.ps1 -PreflightOnly

# Despliegue interactivo del ZIP más reciente
pwsh -File .\scripts\deploy.ps1 -SubscriptionId <subscription-id>

# Despliegue de un ZIP concreto
pwsh -File .\scripts\deploy.ps1 -ZipPath "C:\Users\<usuario>\Desktop\ibr-deploy\ibr_management_deploy_20261201_101500.zip"

# Windows PowerShell 5.1
powershell -ExecutionPolicy Bypass -File .\scripts\deploy.ps1

# Omitir la validación de esquema (solo si no hay acceso de lectura a Azure SQL)
pwsh -File .\scripts\deploy.ps1 -PreflightOnly -SkipSchemaCheck
```

Los nombres de recursos se pueden sobrescribir con `-ResourceGroup`, `-AppName`, `-SqlServer`,
`-Database` y `-KeyVault`.

---

## 3. Checklist previo

**Antes de publicar**

- [ ] Rama y commit correctos (`git log -1`).
- [ ] Sin secretos en el código; `.env` real no versionado.
- [ ] `Ibr.Web.csproj` mantiene la exclusión de `App_Data` y del target de limpieza.
- [ ] Cambios de esquema identificados en `db/migrations`.

**Antes de desplegar**

- [ ] `publish.ps1` terminó sin bloqueadores.
- [ ] Revisadas las advertencias (Git, SQL, integridad).
- [ ] Scripts SQL nuevos aplicados **manualmente** en Azure SQL (ver sección 4).
- [ ] App settings de producción presentes y correctas.
- [ ] Secretos `ConnectionStrings--Default` y `Auth--EntraId--ClientSecret` en Key Vault.
- [ ] Managed Identity con rol **Key Vault Secrets User** sobre el vault.
- [ ] `ASPNETCORE_ENVIRONMENT=Production` y HTTPS/certificado válidos.
- [ ] Hash SHA256 del ZIP verificado.

## 4. Checklist posterior

- [ ] `az webapp deploy` finalizó con código `0`.
- [ ] `GET /health/live` responde `200`.
- [ ] Login funciona y redirige a `/dashboard`.
- [ ] Cookie `__Host-ibr.auth` con `Secure`, `HttpOnly`, `SameSite=Lax`.
- [ ] `GET /health/ready` con sesión responde `200` (BD accesible).
- [ ] `/admin/conexiones` sin “Secreto no configurado”.
- [ ] Logs del planificador sin errores de arranque.
- [ ] Operación de solo lectura clave validada.

---

## 5. Cambios estructurales de base de datos

La aplicación **no migra el esquema**. Los scripts se ejecutan a mano con respaldo y validación previa. Desde el baseline v2.0 (corte 101):

- Base nueva: `00_baseline_schema_101.sql` (con `-v BaselineChecksumSha256=<hash>`) -> `01_datos_referencia.sql` -> incrementales `102+`.
- Base existente: diagnóstico con `db/verification/00_version_y_estado.sql` (READ COMMITTED); ejecutor protegido `db/operaciones/101_..._protegida.sql` en `APLICAR` con huella/hash SHA-256 y lock comun; luego `02_registrar_version_101_existente.sql` con `-v AdoptionChecksumSha256=<hash>`; luego incrementales.
- Las migraciones históricas `001-101` están en `db/migrations/historical/` y **no se reejecutan** en una base creada por el baseline. El histórico 101 original se conserva; producción usa el ejecutor protegido. Guía completa: `docs/database/LEEME.md` y `22-auditoria-independiente-y-hardening.md`.

1. Publica primero el código solo si el cambio es **retrocompatible**; si la versión nueva
   requiere columnas/tablas nuevas, aplica el SQL **antes** de desplegar.
2. Identifica scripts incrementales nuevos (solo la raíz de `db/migrations/`):
   ```powershell
   Get-ChildItem db\migrations\*.sql | Sort-Object Name
   git status --porcelain -- db/migrations
   ```
3. Ejecútalos **en orden numérico/fecha** con un usuario con permisos DDL, por ejemplo:
   ```powershell
   $hash = (Get-FileHash .\db\migrations\102_YYYY-MM-DD_tema.sql -Algorithm SHA256).Hash.ToLower()
   sqlcmd -S sql-ibrmanagement-prod.database.windows.net -d sqldb-ibrmanagement -G -C -I -b -v ChecksumSha256=$hash -i db\migrations\102_YYYY-MM-DD_tema.sql
   ```
4. Los scripts validan versión/nombre/checksum bajo lock, exigen secuencia estricta e inicialización de referencia completa, y registran su versión en `dbo.SchemaMigrations`; repetir el mismo script+checksum es no-op, distinto script/checksum con el mismo número se rechaza (`51405`). `sp_getapplock` no bloquea escritores de aplicación: exigir ventana sin escrituras.
5. Verifica versión y objetos:
   ```sql
   SELECT Version, ScriptName, Kind, ChecksumSha256, AppliedAtUtc FROM dbo.SchemaMigrations ORDER BY Version;
   SELECT name FROM sys.tables ORDER BY name;
   ```
6. Solo entonces ejecuta `deploy.ps1`.

> Los scripts SQL **no** se revierten automáticamente. Mantén los cambios aditivos y
> documenta cualquier excepción.

---

## 6. Rollback

Usa un ZIP anterior cuyo **esquema sea compatible con la base actual** (los cambios son
aditivos; un ZIP antiguo funciona si el SQL nuevo solo añadió columnas/tablas).

1. Localiza la versión anterior:
   ```powershell
   Get-ChildItem "$env:USERPROFILE\Desktop\ibr-deploy" -Filter 'ibr_management_deploy_*.zip' |
     Sort-Object LastWriteTime -Descending | Select-Object Name, Length, LastWriteTime
   ```
2. Identifica el ZIP a restaurar (fecha/hora del despliegue estable que quieres recuperar).
3. Verifica su integridad:
   ```powershell
   Get-FileHash .\ibr-deploy\<archivo>.zip -Algorithm SHA256
   Get-Content .\ibr-deploy\<archivo>.zip.sha256.txt
   ```
4. Despliega esa versión:
   ```powershell
   pwsh -File .\scripts\deploy.ps1 -ZipPath (Resolve-Path .\ibr-deploy\<archivo>.zip)
   ```
5. Repite el checklist posterior (sección 4).

**Si usas deployment slots:** `az webapp deployment slot swap` revierte sin redeploy.

**Advertencia:** si el esquema avanzó con cambios no retrocompatibles, restaurar un ZIP
antiguo puede fallar. En ese caso, la reversión requiere también un plan de base de datos.

---

## 7. Notas de seguridad

- Los scripts no almacenan credenciales ni tokens.
- `deploy.ps1` nunca imprime valores de secretos; solo confirma existencia.
- La cadena de conexión se inspecciona en memoria para detectar Managed Identity; su valor
  no se muestra.
- Los ZIP se guardan fuera del repositorio (`Desktop\ibr-deploy`) y cada uno tiene su hash.
- No se ejecutan migraciones, sincronizaciones ni envíos de correo automáticamente.
