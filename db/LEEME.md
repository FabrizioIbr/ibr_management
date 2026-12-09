# db — Estrategia de esquema, baseline y migraciones

Esta carpeta define cómo se crea y evoluciona el esquema de `ibr_management` (SQL Server / Azure SQL
Database). **La aplicación no crea ni migra el esquema**: todo se ejecuta a mano y antes del build que
lo necesita.

## Estructura

```
db/
  baseline/      00_baseline.sql        esquema completo actual (schema-only, generado de una BD real)
                 01_datos_referencia.sql datos de catálogo mínimos (idempotente)
                 IbrManagement.dacpac  (opcional) modelo DACPAC de referencia
  migrations/    NN_<fecha>_<tema>.sql  cambios incrementales posteriores al baseline
  archive/       scripts históricos ya consolidados en el baseline (solo referencia)
  queries/       consultas SQL ad-hoc de análisis (NO son migraciones)
  operaciones/   scripts que modifican datos o esquema temporal (NO son migraciones)
```

## Regla de aplicación

- **Instalación nueva** (BD vacía): `baseline/00_baseline.sql` → `baseline/01_datos_referencia.sql` →
  migraciones pendientes de `migrations/` **posteriores al corte del baseline**.
- **BD existente** (QA/producción): **nunca** se ejecuta el baseline. Solo se aplican las migraciones
  pendientes, tras verificar contra el entorno destino.

El baseline representa el esquema **en el momento de generarlo** (posterior a 52). Por eso los
scripts que ya estén incluidos en él no se vuelven a ejecutar en una instalación nueva; se archivan
gradualmente en `archive/` una vez validados.

## Reglas de los scripts

- Idempotentes (`IF OBJECT_ID`, `IF COL_LENGTH`, `IF NOT EXISTS`) y transaccionales (`SET XACT_ABORT ON`).
- Un archivo por cambio, numerado a continuación del último (`53_…`), con fecha.
- Cabecera con objetivo, autor/fecha y **bloque de rollback** documentado.
- Nunca secrets en scripts: la cadena de conexión y credenciales van por user-secrets / Key Vault.
- No renombrar tablas/columnas de la BD real: el puente es la configuración EF.
- Plantilla: `migrations/_PLANTILLA.sql.template`.

---

# Cómo generar el baseline (lo ejecuta el responsable de BD)

Estas instrucciones generan el esquema desde **tu** SQL Server actual. No las ejecuta la app.

## (a) Esquema schema-only con SSMS

1. SQL Server Management Studio → conéctate a la instancia que tiene `ibr_management`.
2. Clic derecho sobre la base de datos → **Tasks → Generate Scripts…**.
3. **Choose Objects** → *Script entire database and all database objects* (o selecciona las tablas y
   la vista `vw_Solicitudes_Vacaciones_Limpio`).
4. **Set Scripting Options → Advanced**:
   - `Types of data to script` = **Schema only**.
   - `Script CREATE` para tablas, `Script CHECK Constraints`, `Script Foreign Keys`,
     `Script Indexes`, `Script Defaults`, `Script Extended Properties` = **True**.
   - `Script Logins`, `Script Object-Level Permissions`, `Script Role Membership` = **False**
     (los permisos de la app se gestionan aparte).
5. Exportar a **un solo archivo** → `db/baseline/00_baseline.sql`.
6. Verifica que el archivo tenga `CREATE TABLE`, `ALTER TABLE ... ADD CONSTRAINT`, `CREATE INDEX`
   y `CREATE VIEW`, y que **no** contenga `INSERT` de datos transaccionales.

## (b) DACPAC con `sqlpackage`

Extrae el DACPAC como fuente de verdad (sin datos):
```powershell
sqlpackage.exe /Action:Extract `
  /SourceServerName:"<servidor>" `
  /SourceDatabaseName:"ibr_management" `
  /TargetFile:"db\baseline\IbrManagement.dacpac" `
  /p:ExtractAllTableData=false `
  /p:IgnorePermissions=true `
  /p:IgnoreRoleMembership=true `
  /p:VerifyExtraction=true
```
- Autenticación: integrada de Windows, o `/SourceUser`/`/SourcePassword`. **No escribas la contraseña
  en el comando ni en el historial**: usa la variable de entorno `SQLPASSWORD` o una credencial del
  gestor de secretos.
- Opcional: generar el `.sql` desde el DACPAC:
  ```powershell
  sqlpackage.exe /Action:Script /SourceFile:"db\baseline\IbrManagement.dacpac" `
    /TargetDatabaseName:"ibr_management" /OutputPath:"db\baseline\00_baseline.sql" `
    /p:ScriptDatabaseOptions=false
  ```
- Para desplegar el baseline en una BD nueva:
  ```powershell
  sqlpackage.exe /Action:Publish /SourceFile:"db\baseline\IbrManagement.dacpac" `
    /TargetConnectionString:"<cadena-de-destino>"
  ```

## (c) Datos de referencia → `db/baseline/01_datos_referencia.sql`

Genera un script **solo de datos** para las tablas de catálogo:
- SSMS → *Generate Scripts* → selecciona solo las tablas de referencia → *Advanced* →
  `Types of data to script` = **Data only**.
- El script debe quedar **idempotente** (usar `IF NOT EXISTS` o `MERGE`) y **no sobrescribir** filas
  existentes.

### Tablas que SÍ deben ir en `01_datos_referencia.sql`

| Tabla | Motivo | Condición |
|---|---|---|
| `Roles` | Roles base (`System_Admin`, `RRHH`, …) | Sí |
| `Companies` | Empresas de referencia (p. ej. IBR Perú `CompanyID = 2`) | Sí |
| `Portals` | Portales base (código estable `control-vacaciones`, `remuneraciones`, `gestion-maestros`) | Sí |
| `PortalSections` | Secciones base | Solo si son idénticas entre entornos |
| `Permissions` | Catálogo de permisos | Solo si se usa como maestro |

### Tablas que NO deben ir (datos personales o transaccionales / de entorno)

- `Empleados`, `EmpleadoPeriodos` (datos personales; los llena el sync de Buk).
- `Usuarios` (AppUser), `Usuarios_Roles` (identidad/personal; se provisiona por sync o manual).
- `Users`, `UserRoles`, `Positions` (legacy de identidad).
- `Solicitudes_Vacaciones`, `Planificacion_Vacaciones`, `Vacaciones_*` transaccionales.
- `Vacaciones_Definitions` (lo sincroniza Buk).
- `IntegrationConnections` / `IntegrationEndpoints` (URLs, cron y `SecretKey` dependen del entorno;
  configurar por ambiente, sin secretos).
- `Log_Impersonation`, `IntegrationRuns`, `SyncBukLog`, `Vacaciones_Alertas*` (bitácoras/operación).

> Los secretos (cadena de conexión, tokens) **nunca** van en estos scripts: van en user-secrets o
> Azure Key Vault con Managed Identity.

---

# Siguiente paso (cuando entregues el baseline)

1. Validar `00_baseline.sql` contra el modelo EF (tablas y columnas) y contra `db/ANALISIS-ESQUEMA.md`.
2. Mover 01–52 a `db/archive/` (se conservan como historial) y dejar en `migrations/` solo lo posterior.
3. Crear el primer incremental real con `migrations/_PLANTILLA.sql.template` → `53_<fecha>_<tema>.sql`.
