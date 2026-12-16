# Manual de despliegue

Guía para publicar **Ibr.Management** en Azure App Service con SQL Server y Azure Key Vault. Aplica a cualquier entorno (QA, producción) cambiando nombres y suscripción.

> **Regla de oro:** la aplicación no crea ni migra el esquema. Los scripts de `db/migrations/` se ejecutan **a mano** y antes de desplegar la versión que los necesita.

## 1. Qué se despliega

Un único artefacto, `Ibr.Web`, que contiene:

| Pieza | Dónde vive |
|---|---|
| UI Blazor Server, controladores REST, autenticación por cookie | mismo proceso |
| `IntegrationSchedulerService` (cada minuto) y `StaleIntegrationRunsCleanup` (al arrancar) | mismo proceso |
| Acceso a SQL Server, integraciones HTTP y resolución de secretos | mismo proceso |

No hay servicio aparte para la API ni workers independientes: **escalar la app escala todo junto**.

## 2. Requisitos previos

| Requisito | Detalle |
|---|---|
| .NET SDK 10 | Para publicar desde la máquina de build; no hace falta en el servidor si publicas self-contained |
| SQL Server | Instancia accesible desde App Service (Azure SQL o SQL Server con firewall abierto a las salidas de la app) |
| App Service | Plan con .NET 10 disponible; si no lo está, publica self-contained o usa contenedor |
| Azure Key Vault | Vault con los secretos; Managed Identity de la app con rol **Key Vault Secrets User** |
| Certificado TLS | Certificado administrado de App Service o uno propio para el dominio corporativo |

## 3. Configuración no secreta

Se define en **App Service → Configuración → Variables de entorno**. En .NET, `:` se escribe `__`.

| Variable | Obligatoria | Ejemplo | Para qué |
|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | Sí | `Production` | Activa HSTS, la página de error genérica y la cookie `__Host-` |
| `KeyVault__Uri` | Sí | `https://ibr-prod.vault.azure.net/` | Habilita la carga de secretos al arrancar |
| `Auth__CookieName` | No | `__Host-ibr.auth` | Por defecto ya es ese valor |
| `Auth__IdleMinutes` / `Auth__AbsoluteHours` | No | `30` / `8` | Caducidad de sesión |
| `Auth__RevalidationMinutes` | No | `5` | Cada cuánto se revalida la cuenta contra la BD |
| `Auth__EntraId__TenantId` | Sí | `00000000-0000-…` | Directory (tenant) ID principal de Microsoft Entra ID |
| `Auth__EntraId__AdditionalTenants__0` | No | `00000000-0000-…` | Segundo directorio (y siguientes) del mismo App registration multinquilino. Con más de un inquilino la autoridad pasa a `organizations`; `__1`, `__2`… para los demás |
| `Auth__EntraId__ClientId` | Sí | `00000000-0000-…` | Application (client) ID |
| `Auth__EntraId__CallbackPath` | No | `/signin-microsoft` | Debe coincidir con el Redirect URI registrado |
| `Auth__EntraId__PublicOrigin` | No | `https://portal.ibr.com.pe` | Origen de respaldo para el Redirect URI si el proxy no reenvía `X-Forwarded-Host` |
| `Database__MaxPoolSize` | No | `200` | Tope del pool de conexiones |
| `Database__MultipleActiveResultSets` | No | `true` | MARS sobre cada conexión |
| `Database__CommandTimeoutSeconds` | No | `60` | Timeout por comando (red de seguridad) |
| `Buk__CompanyId` | No | `2` | Filtro de empresa (IBR Perú) en `employees` |
| `Buk__ExcludedAreaMarker` | No | `ELIMINAR` | Marca de áreas que no se sincronizan |
| `Buk__EmployeeDetailDelayMilliseconds` | No | `200` | Pausa entre llamadas de detalle (evita 429 de Buk) |
| `Buk__EmployeeDetailMaxRetries` | No | `3` | Reintentos del detalle de empleado |
| `Vacations__EnableRegularizacion` | No | `true` | Si es `0`/`false`, el colaborador con días vencidos y sin nada por vencer se muestra «Normal» en vez de «Regularización» |

**Nunca** pongas aquí la cadena de conexión ni tokens.

## 4. Secretos en Azure Key Vault

Los nombres usan `--` en lugar de `:`.

| Secreto en el vault | Clave que resuelve la app |
|---|---|
| `ConnectionStrings--Default` | `ConnectionStrings:Default` |
| `Auth--EntraId--ClientSecret` | `Auth:EntraId:ClientSecret` (secreto del App registration) |
| `Integrations--Buk--Main--Token` | `Integrations:Buk:Main:Token` (una por conexión, con el nombre de su `SecretKey`) |

Si una conexión usa OAuth 2.0, añade también `Integrations--Gmail--Soporte--ClientId`, `--ClientSecret` y `--RefreshToken`.

**Entra ID:** en el App registration, agrega el Redirect URI de producción
`https://<dominio>/signin-microsoft` (tipo **Web**). El login no usa Graph: bastan los scopes
`openid profile email` y el consentimiento del tenant.

**Varios inquilinos:** si `Auth__EntraId__AdditionalTenants__0` está definido, el App registration
debe ser **multinquilino** (tipo de cuenta «Accounts in any organizational directory») y estar
aprovisionado en cada directorio, es decir, cada inquilino debe conceder consentimiento
(`https://login.microsoftonline.com/{tenant-id}/adminconsent?client_id={client-id}`). No hace falta
otro ClientId ni otro secreto: la autoridad `organizations` y `EntraIssuerValidator` aceptan
únicamente los `tid` de la lista.

Antes de desplegar la versión con suplantación, ejecuta a mano
`db/migrations/historical/10_2026-11-11_entra_impersonacion.sql` (columna `CanImpersonate` + tabla `Log_Impersonation`).

```powershell
# 1. Identidad administrada de la app
az webapp identity assign --resource-group <rg> --name <app>

# 2. Escribir los secretos (pide el valor por consola, no queda en el historial)
az keyvault secret set --vault-name <vault> --name "ConnectionStrings--Default" --value "<cadena>"
az keyvault secret set --vault-name <vault> --name "Integrations--Buk--Main--Token" --value "<token>"

# 3. Dar lectura de secretos a la identidad de la app
$principal = az webapp identity show --resource-group <rg> --name <app> --query principalId -o tsv
az role assignment create --assignee $principal --role "Key Vault Secrets User" `
  --scope (az keyvault show --name <vault> --query id -o tsv)

# 4. Apuntar la app al vault
az webapp config appsettings set --resource-group <rg> --name <app> --settings KeyVault__Uri="https://<vault>.vault.azure.net/"
```

La app llama `AddAzureKeyVault(new Uri(keyVaultUri), new DefaultAzureCredential())` **antes** de construir los servicios, así que los secretos ya están disponibles cuando se registra `IbrDbContext`.

Si un secreto falta, la app **arranca igual**: la conexión se guarda y `/admin/conexiones` muestra «Secreto no configurado» con el nombre de la clave. El error nunca incluye el valor.

## 5. Base de datos antes de desplegar

Desde el baseline v2.0 (corte 101), el procedimiento vigente está en `docs/database/LEEME.md`:

1. Diagnóstico de estado:

   ```powershell
   sqlcmd -S <servidor> -d sqldb-ibrmanagement -G -C -b -i db\verification\00_version_y_estado.sql -W
   ```

2. Base nueva (Ruta A): `00_baseline_schema_101.sql` con `-v BaselineChecksumSha256=<hash>` -> `01_datos_referencia.sql` (deja automatizaciones/conexion externa deshabilitadas y marca referencia 101).
   Base existente (Ruta B): con respaldo/restauracion verificada y ventana sin escrituras, ejecutar `db/operaciones/101_..._protegida.sql` en `APLICAR` con `@RutaRespaldoExterno`, `@HashRespaldoExterno` (64 hex) y `@HuellaDatosCandidatos` (64 hex; comparar con huella sobre respaldo restaurado); luego `02_registrar_version_101_existente.sql` con `-v AdoptionChecksumSha256=<hash>`.
3. Incrementales nuevas: solo archivos en la raiz `db/migrations/NNN_YYYY-MM-DD_tema.sql` (102+), con checksum externo `-v ChecksumSha256=<hash>`, lock, secuencia estricta, inicializacion de referencia completa y registro en `dbo.SchemaMigrations`. Las migraciones historicas `001-101` estan en `db/migrations/historical/` y **no se reejecutan** en una base creada por el baseline. `sp_getapplock` no bloquea escritores de aplicacion: exigir ventana sin escrituras relevantes.
4. Backfill historico de noviembre (solo si la base existente lo requiere y aun no fue aplicado): `db\migrations\historical\08_2026-11-08_backfill_planes_noviembre.sql`, manual y con respaldo.
5. Verificar version y objetos:

   ```sql
   SELECT Version, ScriptName, Kind, AppliedAtUtc FROM dbo.SchemaMigrations ORDER BY Version;
   SELECT name FROM sys.tables ORDER BY name;
   ```

6. Solo entonces publica la aplicacion que espera esos cambios.

## 6. Publicar

```powershell
dotnet restore
dotnet build -c Release
dotnet test -c Release

dotnet publish src\Ibr.Web\Ibr.Web.csproj -c Release -o .\publish

# Empaquetar
Compress-Archive -Path .\publish\* -DestinationPath .\publish.zip -Force
```

Si el App Service no tiene la runtime de .NET 10:

```powershell
dotnet publish src\Ibr.Web\Ibr.Web.csproj -c Release -r linux-x64 --self-contained true -o .\publish
```

Despliegue:

```powershell
az webapp deploy --resource-group <rg> --name <app> --src-path .\publish.zip --type zip
```

`Ibr.Web.csproj` es el único proyecto con `UserSecretsId`; en producción ese mecanismo no se usa y todo secreto viene del vault.

## 7. Certificado SSL y HTTPS

1. **Dominio**: en App Service → *Dominios personalizados*, agrega el dominio y crea el registro CNAME/TXT que indique el portal.
2. **Certificado**: *Certificados TLS/SSL* → *Certificado administrado* (gratuito, renovación automática) o sube el corporativo (.pfx).
3. **Enlace**: *Enlaces TLS/SSL* → asocia el certificado al dominio con SNI.
4. **Forzar HTTPS**: *Configuración → General → Solo HTTPS* = Activado.
5. Comprueba la cadena completa:

```powershell
curl.exe -I https://<tu-dominio>
curl.exe -I http://<tu-dominio>   # debe responder 3xx hacia https
```

La aplicación ya hace `UseHttpsRedirection()` siempre y `UseHsts()` fuera de Development. Además, la cookie se llama `__Host-ibr.auth`: el prefijo **obliga** a `Secure`, `Path=/` y sin `Domain`, así que **sin HTTPS válido el login no funciona**. En Development se usa `ibr.auth.dev` justamente por eso.

## 8. Verificación posterior

| Comprobación | Cómo | Esperado |
|---|---|---|
| Proceso vivo y BD accesible | `GET /health` con sesión | `200 {"status":"ok"}`; `503` si no conecta |
| Login | abrir `/login` | redirección a `/dashboard` tras autenticar |
| Cookie endurecida | DevTools → Cookies | `__Host-ibr.auth`, `Secure`, `HttpOnly`, `SameSite=Lax` |
| Planificador | Logs de App Service | mensaje `Integración {Code} ... terminó en ...` cuando toca el cron |
| Secretos | `/admin/conexiones` | sin insignia «Secreto no configurado» |
| Diagnóstico de conexión | `POST /api/integrations/connections/{id}/test` | **404 en producción** (solo existe en Development) |

## 9. Actualizaciones y rollback

**Actualización:** repite el paso 5 (scripts nuevos) y luego el 6. El despliegue zip reinicia el proceso; las corridas que quedaron en `Running` se cierran como `Failed` al arrancar (`StaleIntegrationRunsCleanup`).

**Rollback:**

- Si usas *deployment slots*: `az webapp deployment slot swap` para volver al slot anterior.
- Si no: `az webapp deploy` con el `publish.zip` de la versión previa.
- Los scripts SQL **no** se revierten solos: si la versión nueva añadió columnas, la anterior seguirá funcionando (los cambios son aditivos), pero documenta cualquier excepción.

## 10. Operación: dos cosas que dependen del servidor

1. **Ajustes de vacaciones en un archivo local.** `VacationSettingsService` guarda `App_Data/vacaciones-config.json` bajo el *content root*. En App Service eso es `%HOME%\site\wwwroot`, escribible pero **local a la instancia**: con varias instancias cada una tiene su copia, y un despliegue puede sobrescribirla.
   - Mientras haya **una sola instancia**, funciona.
   - Si vas a escalar horizontalmente, mueve esos ajustes a la base de datos o a App Configuration.
2. **El planificador asume una instancia.** `IntegrationSchedulerService` guarda en memoria la última ejecución de cada endpoint. Con dos instancias, ambas intentarían disparar el cron; el chequeo de corrida `Running` en `IntegrationRunner` evita el duplicado pero hace fallar la segunda corrida. Si necesitas escalar, el planificador debe salir a un job externo (WebJob, Function) o tomar un lock en la BD.

## 11. Problemas frecuentes

| Síntoma | Causa | Acción |
|---|---|---|
| Arranca pero `/health` da `503` | `ConnectionStrings:Default` no resuelve | Revisa el secreto en el vault y el rol de la identidad |
| Login en bucle | Cookie `__Host-` sin HTTPS válido | Certificado y enlace TLS correctos; `ASPNETCORE_ENVIRONMENT=Production` |
| `Key Vault` devuelve 403 | La identidad no tiene *Key Vault Secrets User* | Repite la asignación de rol y espera unos minutos |
| La app no ve el vault | `KeyVault__Uri` mal escrito o con `:` en lugar de `__` | Usa exactamente `KeyVault__Uri` |
| «Secreto no configurado» en una conexión | `SecretKey` apunta a una clave inexistente | Crea el secreto con el nombre exacto que muestra la insignia |
| Un endpoint no corre solo | Sin `CronExpression` | Añádelo en `/admin/endpoints` |
| Cambio de esquema no visible | La app no migra | Ejecuta el script de `db/migrations/` manualmente |
| Error de EventLog en Windows | El host registra el proveedor y no tiene permisos | Ya se silencia en `Program.cs`; si persiste, ejecuta desde consola |
