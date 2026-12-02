-- 40: eliminación de tablas del flujo anterior que no forman parte del núcleo
--     Solicitudes_Vacaciones -> Vacaciones_Movimientos -> Solicitud_Asignaciones.
--
-- ¡DESTRUCTIVO! Solo ejecutar después de:
--   1. Respaldar Vacaciones_ReporteExcel (tiene 4,271 filas).
--   2. Quitar del código las referencias a estas tablas:
--      - Vacaciones_AsignacionBorrador  (VacationDraftService, paso 3/4)
--      - Vacaciones_EstadoEmpleado      (sin uso en el flujo actual)
--      - Vacaciones_Movimientos_Auditoria (MarcarAcumulada)
--      - Vacaciones_Cierres             (VacationPeriodRollover y ReasignarGoce)
--      - Vacaciones_StgReporteExcel / Vacaciones_StgMapeoSolicitudes /
--        Vacaciones_StgLote / Vacaciones_ReporteExcel (asistente de importación)
--
-- La app NO ejecuta migraciones sola. Este script se corre a mano.
--
-- ============================================================================
-- RETIRADO EL 2026-11-30 — NO EJECUTAR. Ver db/migrations/RETIRADOS.md
-- ----------------------------------------------------------------------------
-- Este script está SUPERSEDIDO por la cadena 36/37/38 (libro de movimientos,
-- borradores de asignación y staging de remapeo). Ejecutarlo hoy eliminaría
-- tablas que la aplicación volvió a adoptar y que están en uso:
--   * Vacaciones_ReporteExcel ........ importación de Base Maestra + consolidación C4
--   * Vacaciones_AsignacionBorrador .. borradores de asignación (VacationDraftService)
-- Además destruiría 4.271 filas de C1 sin crear respaldo (el propio encabezado
-- lo advierte y no lo hace). Evidencia completa en
-- docs/database/13-decisiones-arquitectonicas.md §5.
--
-- El contenido histórico se conserva intacto (git); solo se añade este aborto
-- para que una ejecución manual o automatizada termine sin tocar la base.
-- ============================================================================
;THROW 51140, 'Script 40 RETIRADO y supersedido: elimina tablas en uso (Vacaciones_ReporteExcel, Vacaciones_AsignacionBorrador). Ver db/migrations/RETIRADOS.md y docs/database/13-decisiones-arquitectonicas.md §5. No ejecutar.', 1;

SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

-- Primero las hijas de Vacaciones_StgLote.
IF OBJECT_ID(N'dbo.Vacaciones_StgReporteExcel', N'U') IS NOT NULL
    DROP TABLE dbo.Vacaciones_StgReporteExcel;

IF OBJECT_ID(N'dbo.Vacaciones_StgMapeoSolicitudes', N'U') IS NOT NULL
    DROP TABLE dbo.Vacaciones_StgMapeoSolicitudes;

IF OBJECT_ID(N'dbo.Vacaciones_StgLote', N'U') IS NOT NULL
    DROP TABLE dbo.Vacaciones_StgLote;

-- Auditoría de la etiqueta "Acumulada".
IF OBJECT_ID(N'dbo.Vacaciones_Movimientos_Auditoria', N'U') IS NOT NULL
    DROP TABLE dbo.Vacaciones_Movimientos_Auditoria;

-- Cierres por aniversario.
IF OBJECT_ID(N'dbo.Vacaciones_Cierres', N'U') IS NOT NULL
    DROP TABLE dbo.Vacaciones_Cierres;

-- Borrador intermedio de asignaciones.
IF OBJECT_ID(N'dbo.Vacaciones_AsignacionBorrador', N'U') IS NOT NULL
    DROP TABLE dbo.Vacaciones_AsignacionBorrador;

-- Modo Normal/Reconstrucción por empleado.
IF OBJECT_ID(N'dbo.Vacaciones_EstadoEmpleado', N'U') IS NOT NULL
    DROP TABLE dbo.Vacaciones_EstadoEmpleado;

-- Espejo crudo del Excel (conservar respaldo antes de borrar).
IF OBJECT_ID(N'dbo.Vacaciones_ReporteExcel', N'U') IS NOT NULL
    DROP TABLE dbo.Vacaciones_ReporteExcel;

COMMIT TRANSACTION;

PRINT '40 aplicado: tablas del flujo anterior eliminadas.';
