/*
  Migración 91 — seguimiento y evidencia inmutable de consolidación vacacional.
  Dependencia: migración 90 (precisión vacacional DECIMAL(12,4)).
  No crea registros de seguimiento ni altera cierres/movimientos existentes.
  Idempotente y transaccional; preparar/aplicar únicamente en entornos autorizados.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID(N'dbo.Vacaciones_Cierres', N'U') IS NULL
    THROW 51910, 'La migración 91 requiere Vacaciones_Cierres.', 1;
IF COL_LENGTH(N'dbo.Vacaciones_ApiBuk', N'EarnedDays') IS NULL
    THROW 51911, 'La migración 91 requiere Vacaciones_ApiBuk (migraciones base y 90).', 1;
IF NOT EXISTS
(
    SELECT 1
    FROM sys.columns c
    JOIN sys.types ty ON ty.user_type_id=c.user_type_id
    WHERE c.object_id=OBJECT_ID(N'dbo.Vacaciones_ApiBuk')
      AND c.name=N'EarnedDays' AND ty.name=N'decimal' AND c.precision=12 AND c.scale=4
)
    THROW 51912, 'La migración 91 requiere la precisión decimal 12,4 de la migración 90.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'dbo.Vacaciones_Consolidacion_Seguimiento', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.Vacaciones_Consolidacion_Seguimiento
        (
            SeguimientoID bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Vacaciones_Consolidacion_Seguimiento PRIMARY KEY,
            EmployeeID int NOT NULL,
            VinculoLaboralId nvarchar(80) NOT NULL,
            EarningPeriodId nvarchar(40) NOT NULL,
            FechaAniversario date NOT NULL,
            Estado nvarchar(30) NOT NULL,
            UltimoIntentoEl datetime2 NULL,
            ProximaConsultaEl datetime2 NULL,
            NumeroIntentos int NOT NULL CONSTRAINT DF_VacConsolidacionSeguimiento_Intentos DEFAULT (0),
            CierreID int NULL,
            ConsolidadoEl date NULL,
            ConvalidacionPrevistaEl date NULL,
            ConvalidadoEl date NULL,
            EvidenciaAceptadaID bigint NULL,
            UltimaEvidenciaEvaluadaID bigint NULL,
            CreadoEl datetime2 NOT NULL CONSTRAINT DF_VacConsolidacionSeguimiento_Creado DEFAULT (sysutcdatetime()),
            ActualizadoEl datetime2 NOT NULL CONSTRAINT DF_VacConsolidacionSeguimiento_Actualizado DEFAULT (sysutcdatetime()),
            VersionFila rowversion NOT NULL,
            CONSTRAINT FK_VacConsolidacionSeguimiento_Empleado FOREIGN KEY (EmployeeID)
                REFERENCES dbo.Empleados(EmployeeID),
            CONSTRAINT FK_VacConsolidacionSeguimiento_Cierre FOREIGN KEY (CierreID)
                REFERENCES dbo.Vacaciones_Cierres(CierreID),
            CONSTRAINT CK_VacConsolidacionSeguimiento_Estado CHECK
                (Estado IN (N'PendingEvidence',N'PendingConvalidation',N'Validated',N'EvidenceConflict',N'ReviewRequired')),
            CONSTRAINT CK_VacConsolidacionSeguimiento_Intentos CHECK (NumeroIntentos >= 0),
            CONSTRAINT CK_VacConsolidacionSeguimiento_Identidad CHECK
                (LEN(LTRIM(RTRIM(VinculoLaboralId))) > 0 AND LEN(LTRIM(RTRIM(EarningPeriodId))) > 0)
        );
        CREATE UNIQUE INDEX UX_VacConsolidacionSeguimiento_Identidad
            ON dbo.Vacaciones_Consolidacion_Seguimiento(EmployeeID,VinculoLaboralId,EarningPeriodId);
        CREATE INDEX IX_VacConsolidacionSeguimiento_ProximaConsulta
            ON dbo.Vacaciones_Consolidacion_Seguimiento(Estado,ProximaConsultaEl)
            INCLUDE(EmployeeID,VinculoLaboralId,EarningPeriodId);
    END;

    IF OBJECT_ID(N'dbo.Vacaciones_Consolidacion_Evidencia', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.Vacaciones_Consolidacion_Evidencia
        (
            EvidenciaID bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Vacaciones_Consolidacion_Evidencia PRIMARY KEY,
            EmployeeID int NOT NULL,
            VinculoLaboralId nvarchar(80) NOT NULL,
            EarningPeriodId nvarchar(40) NOT NULL,
            IntegrationRunID int NULL,
            ConsultadoEl datetime2 NOT NULL,
            ResultadoConsulta nvarchar(30) NOT NULL,
            RespuestaCompleta bit NOT NULL,
            EvidenciaNormalizadaJson nvarchar(max) NULL,
            DiasEfectivosObservados decimal(12,4) NULL,
            HuellaSha256 char(64) NULL,
            Evaluacion nvarchar(20) NOT NULL,
            Detalle nvarchar(1000) NULL,
            SeguimientoID bigint NULL,
            CONSTRAINT FK_VacConsolidacionEvidencia_Empleado FOREIGN KEY (EmployeeID)
                REFERENCES dbo.Empleados(EmployeeID),
            CONSTRAINT FK_VacConsolidacionEvidencia_IntegrationRun FOREIGN KEY (IntegrationRunID)
                REFERENCES dbo.IntegrationRuns(RunID),
            CONSTRAINT FK_VacConsolidacionEvidencia_Seguimiento FOREIGN KEY (SeguimientoID)
                REFERENCES dbo.Vacaciones_Consolidacion_Seguimiento(SeguimientoID),
            CONSTRAINT CK_VacConsolidacionEvidencia_Resultado CHECK
                (ResultadoConsulta IN (N'CompleteValid',N'CompleteNotApplicable',N'Empty',N'Incomplete',N'Ambiguous',N'QueryError')),
            CONSTRAINT CK_VacConsolidacionEvidencia_Evaluacion CHECK
                (Evaluacion IN (N'Accepted',N'NoEvidence',N'Conflict',N'Changed',N'Error')),
            CONSTRAINT CK_VacConsolidacionEvidencia_Json CHECK
                (EvidenciaNormalizadaJson IS NULL OR ISJSON(EvidenciaNormalizadaJson)=1)
        );
        CREATE INDEX IX_VacConsolidacionEvidencia_Periodo_Consultado
            ON dbo.Vacaciones_Consolidacion_Evidencia(EmployeeID,VinculoLaboralId,EarningPeriodId,ConsultadoEl);
        CREATE INDEX IX_VacConsolidacionEvidencia_IntegrationRun
            ON dbo.Vacaciones_Consolidacion_Evidencia(IntegrationRunID) WHERE IntegrationRunID IS NOT NULL;
    END;

    /* Admite instalaciones donde una tabla existía previamente sin los dos vínculos circulares. */
    IF COL_LENGTH(N'dbo.Vacaciones_Consolidacion_Seguimiento', N'EvidenciaAceptadaID') IS NOT NULL
       AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_VacConsolidacionSeguimiento_EvidenciaAceptada')
        ALTER TABLE dbo.Vacaciones_Consolidacion_Seguimiento ADD CONSTRAINT FK_VacConsolidacionSeguimiento_EvidenciaAceptada
            FOREIGN KEY(EvidenciaAceptadaID) REFERENCES dbo.Vacaciones_Consolidacion_Evidencia(EvidenciaID);
    IF COL_LENGTH(N'dbo.Vacaciones_Consolidacion_Seguimiento', N'UltimaEvidenciaEvaluadaID') IS NOT NULL
       AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_VacConsolidacionSeguimiento_UltimaEvidencia')
        ALTER TABLE dbo.Vacaciones_Consolidacion_Seguimiento ADD CONSTRAINT FK_VacConsolidacionSeguimiento_UltimaEvidencia
            FOREIGN KEY(UltimaEvidenciaEvaluadaID) REFERENCES dbo.Vacaciones_Consolidacion_Evidencia(EvidenciaID);

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
