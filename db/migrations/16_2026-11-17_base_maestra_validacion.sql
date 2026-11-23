-- 2026-11-17: Base Maestra de vacaciones — cabecera de lote, estado por empleado y origen del periodo.
--   Vacaciones_MasterSnapshot  cabecera de cada importación del Excel maestro (docs/arquitectura/data_master.xlsx).
--                              LoteID es IDENTITY; FechaCorte es la fecha del corte del archivo y
--                              NombreArchivo / ImportadoEl dejan la trazabilidad del lote.
--   Vacaciones_MasterState     estado aplicado a cada empleado: PK = EmployeeID (una fila por empleado),
--                              LoteID apunta al snapshot que lo aplicó y AplicadoEl la marca UTC.
--   Vacaciones_Periodos.Origen distingue los periodos creados por la API de Buk ('api', valor por
--                              defecto y backfill de las filas existentes) de los de la Base Maestra ('excel').
-- Idempotente: se puede volver a ejecutar sin efecto. La app NO aplica este script: se ejecuta a mano.

-- 1. Cabecera de los lotes de la Base Maestra
IF OBJECT_ID(N'Vacaciones_MasterSnapshot', N'U') IS NULL
BEGIN
    CREATE TABLE [Vacaciones_MasterSnapshot] (
        [LoteID]        INT            IDENTITY(1,1) NOT NULL,
        [FechaCorte]    DATETIME2      NOT NULL,
        [NombreArchivo] NVARCHAR(260)  NOT NULL,
        [ImportadoEl]   DATETIME2      NOT NULL CONSTRAINT [DF_Vacaciones_MasterSnapshot_ImportadoEl] DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_Vacaciones_MasterSnapshot] PRIMARY KEY CLUSTERED ([LoteID])
    );
END
GO

-- 2. Estado de la Base Maestra por empleado
IF OBJECT_ID(N'Vacaciones_MasterState', N'U') IS NULL
BEGIN
    CREATE TABLE [Vacaciones_MasterState] (
        [EmployeeID] INT       NOT NULL,
        [LoteID]     INT       NOT NULL,
        [AplicadoEl] DATETIME2 NOT NULL CONSTRAINT [DF_Vacaciones_MasterState_AplicadoEl] DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_Vacaciones_MasterState] PRIMARY KEY CLUSTERED ([EmployeeID]),
        CONSTRAINT [FK_Vacaciones_MasterState_Empleados] FOREIGN KEY ([EmployeeID]) REFERENCES [Empleados] ([EmployeeID]),
        CONSTRAINT [FK_Vacaciones_MasterState_Snapshot] FOREIGN KEY ([LoteID]) REFERENCES [Vacaciones_MasterSnapshot] ([LoteID])
    );
END
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'Vacaciones_MasterState') AND name = N'IX_Vacaciones_MasterState_LoteID'
)
    CREATE NONCLUSTERED INDEX [IX_Vacaciones_MasterState_LoteID] ON [Vacaciones_MasterState] ([LoteID]);
GO

-- 3. Origen del periodo: 'api' (Buk) | 'excel' (Base Maestra). Backfill de las filas existentes.
IF COL_LENGTH('Vacaciones_Periodos', 'Origen') IS NULL
BEGIN
    -- Al ser NOT NULL con DEFAULT, SQL Server rellena las filas existentes con 'api'.
    ALTER TABLE [Vacaciones_Periodos]
        ADD [Origen] VARCHAR(20) NOT NULL
            CONSTRAINT [DF_Vacaciones_Periodos_Origen] DEFAULT ('api');
END
GO

-- 4. Sección temporal en Gestión Maestros para que Fabrizio entre a /admin/base-maestra desde el sidebar.
IF OBJECT_ID(N'PortalSections', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM PortalSections WHERE Route = N'/admin/base-maestra')
BEGIN
    INSERT INTO PortalSections (PortalID, Title, Description, Icon, Route, Status, SectionGroup, DisplayOrder, IsActive)
    SELECT p.PortalID,
           N'Base Maestra',
           N'Valida el Excel maestro contra Empleados: quién falta en cada lista antes de importar.',
           'fact_check',
           N'/admin/base-maestra',
           N'Activo',
           N'Base de datos',
           20,
           1
    FROM Portals p
    WHERE p.Name = N'Gestión Maestros';
END
GO
