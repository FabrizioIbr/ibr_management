# Análisis de esquema — objetos aparentemente sin uso

> Solo análisis. **No se eliminó ni se modificó ningún script ni tabla.**
> Método: cruce de `IbrDbContext` (DbSets), configuraciones EF (`ToTable`/`HasColumnName`),
> referencias en el código (`src/**/*.cs|*.razor`) y DDL/DML de `db/migrations/01–52`.
> No se consultó la base de datos: las conclusiones son por código y scripts y deben validarse
> contra la BD real antes de cualquier limpieza.

## 1. Tablas creadas por scripts sin referencias en el código (confianza alta)

> ⚠️ **`Remapeo_Lotes` y todas las tablas `*_Temp` están EN ESPERA con uso planificado. NO ELIMINAR.**
> No son candidatas a borrado ni deben recibir `DROP` en ninguna fase futura sin aprobación explícita.
> Que no tengan referencias en el código hoy no significa que sean descartables.

| Tabla | Evidencia | Script que la toca | Confianza | Estado |
|---|---|---|---|---|
| `Vacaciones_EstadoEmpleado` | 0 referencias en `src/`; sin entidad ni `DbSet` | creada en `38`, eliminada en `40` | Alta | Eliminada por script 40; validar contra BD real |
| `Remapeo_Lotes` | 0 referencias en `src/`; sin entidad | creada en `47` (no se elimina) | Alta | **En espera, uso planificado. NO ELIMINAR** |
| `Vacaciones_Movimientos_Temp` | 0 referencias; sin entidad | creada en `47` (no se elimina) | Alta | **En espera, uso planificado. NO ELIMINAR** |
| `Solicitud_Asignaciones_Temp` | 0 referencias; sin entidad | creada en `47` (no se elimina) | Alta | **En espera, uso planificado. NO ELIMINAR** |
| `Convenios_Acumulacion_Temp` | 0 referencias; sin entidad | creada en `49` (no se elimina) | Alta | **En espera, uso planificado. NO ELIMINAR** |
| `Acuerdos_Compra_Temp` | 0 referencias; sin entidad | creada en `49` (no se elimina) | Alta | **En espera, uso planificado. NO ELIMINAR** |
| `Vacaciones_LedgerFinal_Temp` | 0 referencias; sin entidad | creada en `49` (no se elimina) | Alta | **En espera, uso planificado. NO ELIMINAR** |

Interpretación: las tablas `*_Temp` y `Remapeo_Lotes` son el staging del remapeo y **se conservan a
propósito** para un uso futuro planificado. La app no las usa todavía, pero **no deben eliminarse**.
`Vacaciones_EstadoEmpleado` quedó eliminada por el script 40 y debe validarse contra la BD real.

## 2. Objetos mapeados por EF pero inconsistentes en la cadena 01–52 (drift, confianza alta)

Estos **sí se usan en el código**, pero la cadena de migraciones los crea y luego los elimina sin
recrearlos. Si todos los scripts se hubieran aplicado en orden sobre una BD limpia, la app fallaría.
Es la evidencia principal de que la cadena **no refleja el esquema vivo**.

| Tabla / objeto | Estado en la cadena | Mapeo EF / uso en código |
|---|---|---|
| `Vacaciones_MasterSnapshot` | creada en `16`, eliminada en `19` | entidad `VacationMasterSnapshot` (`VacationMasterSnapshotConfiguration`); 4 referencias |
| `Vacaciones_MasterState` | creada en `16`, eliminada en `19` | entidad `VacationMasterState`; 10 referencias |
| `Auditoria_Discrepancias` | creada en `17`, eliminada en `19` | entidad `AuditDiscrepancy`; 9 referencias |
| `Vacaciones_Periodos` | eliminada en `19`, **no recreada** | entidad `VacationPeriod`; uso intensivo en servicios de vacaciones |
| `vw_Solicitudes_Vacaciones_Limpio` (vista) | **ningún script la crea** | referenciada en `VacationLedgerConsolidatorService.cs` (`FROM dbo.vw_...`) |

Acción recomendada: incluir estos objetos en el baseline generado desde la BD real y documentar
si la vista y las tablas son de creación externa (DBA) o de scripts que faltan.

## 3. Modelo de identidad legacy (uso parcial, confianza media)

| Objeto | Evidencia | Conclusión |
|---|---|---|
| `Users` (entidad `User`) | `IbrDbContext.Users`; `UserService.GetActiveAsync` lo lee; catálogo Maestros `usuarios`; **no** participa en autenticación | Se usa solo como catálogo/consulta; la identidad real es `Usuarios` (`AppUser`) |
| `UserRoles` | tabla puente de `User.Roles`; sin uso en autorización (la autorización usa `Usuarios_Roles` y `UserPortals`) | Legacy parcial |
| `Positions` | `MaestrosCatalogRegistry.cs:143` dice literalmente: «Catálogo legacy no publicado: la instalación actual no tiene la tabla Positions» | Probablemente ausente/no usada en la instalación actual |
| `Permissions` | catálogo Maestros `permisos`; **ninguna** lógica de autorización lo consulta (RBAC = roles + portales) | Se usa como maestro, no como control de acceso |

> No confundir con `Usuarios` (`AppUser`), que es la tabla de identidad vigente (Entra ID).

## 4. Columnas candidatas sin uso (confianza)

| Columna | Evidencia | Confianza |
|---|---|---|
| `Users.PasswordHash` | mapeada en `UserConfiguration.cs:19`, pero el login es solo Entra ID; ningún flujo lee/escribe el hash; el catálogo `usuarios` no expone campo de contraseña; `db/migrations/24` retiró `Usuarios.PasswordHash` (la tabla nueva), no `Users.PasswordHash` | Alta |
| `Solicitud_Asignaciones.EsReconstruccion` | retirada por el script `43`; no existe en la entidad/configuración EF | Consistente (ya eliminada) |
| `Solicitudes_Vacaciones.TIPO` | retirada por el script `44`; no mapeada en EF | Consistente (ya eliminada) |
| `Empleados.BukEmployeeID`, `Empleados.SourceHash` | retiradas por el script `24`; no existen en la entidad `Employee` | Consistente (ya eliminadas) |

## 5. Notas para la validación contra la BD real

1. Confirmar existencia real de `Vacaciones_Periodos`, `Vacaciones_MasterSnapshot`,
   `Vacaciones_MasterState`, `Auditoria_Discrepancias` y de la vista `vw_Solicitudes_Vacaciones_Limpio`.
2. Confirmar si `Positions` existe. Si no, el baseline no la incluirá y la entidad/catálogo quedan huérfanos.
3. Confirmar si las tablas `*_Temp` y `Remapeo_Lotes` siguen en la BD (si los scripts 47/49 se aplicaron).
   **Deben conservarse**: están en espera para uso planificado (no son candidatas a eliminación).
4. No eliminar nada hasta tener el baseline validado y aprobado, y nunca `Remapeo_Lotes`/`*_Temp` sin aprobación explícita.
