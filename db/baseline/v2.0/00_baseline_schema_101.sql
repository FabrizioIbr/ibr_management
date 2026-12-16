-- =============================================================================
-- BASELINE CONSOLIDADO IBR EKOS - CORTE 101
-- =============================================================================
-- Objetivo : crear desde cero el esquema normalizado de 70 tablas de negocio,
--            la vista vw_Solicitudes_Vacaciones_Limpio y el registro de
--            migraciones (Version = 101), consolidando las migraciones 001-101.
-- Fuente   : copia local de produccion normalizada (Fase 2) validada contra EF.
-- Uso      : SOLO base de datos VACIA. Ejecutar con sqlcmd -b -v BaselineChecksumSha256=<SHA-256 de este archivo> -i este archivo.
--            No ejecutar sobre una base existente ni sobre produccion.
-- Proteccion: aborta si existe cualquier tabla de usuario; toda la ejecucion
--            ocurre en una transaccion unica con XACT_ABORT y :on error exit.
--            Adquiere el lock comun IBR.SchemaMigrations dentro de la transaccion.
--            01_datos_referencia.sql solo se permite si Version 101 fue creada
--            por este baseline (Kind = BASELINE).
-- No contiene datos personales, transaccionales, credenciales ni permisos de
-- usuarios de produccion.
-- =============================================================================
:on error exit
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

IF EXISTS (SELECT 1 FROM sys.tables WHERE is_ms_shipped = 0)
    THROW 51300, 'El baseline solo puede ejecutarse sobre una base de datos vacia. Use las migraciones incrementales para bases existentes.', 1;
IF OBJECT_ID(N'dbo.vw_Solicitudes_Vacaciones_Limpio', N'V') IS NOT NULL
    THROW 51301, 'La base destino no esta vacia (vista existente). Baseline abortado.', 1;

BEGIN TRANSACTION;

DECLARE @LockResult int;
EXEC @LockResult = sys.sp_getapplock
    @Resource = N'IBR.SchemaMigrations',
    @LockMode = 'Exclusive',
    @LockOwner = 'Transaction',
    @LockTimeout = 60000;
IF @LockResult < 0
    THROW 51306, 'No se pudo adquirir el lock exclusivo IBR.SchemaMigrations para el baseline.', 1;



GO
CREATE TABLE [dbo].[Acuerdos_Compra] (
    [Id]                   INT             IDENTITY (1, 1) NOT NULL,
    [EmployeeID]           INT             NOT NULL,
    [PeriodoComprado]      VARCHAR (20)    NOT NULL,
    [DiasComprados]        DECIMAL (12, 4) NOT NULL,
    [MontoPagado]          DECIMAL (10, 2) NULL,
    [FechaDocumento]       DATE            NULL,
    [NumeroDocumentoLegal] VARCHAR (50)    NULL,
    [Estado]               VARCHAR (20)    NOT NULL,
    [CreatedAt]            DATETIME2 (7)   NOT NULL,
    [DocumentoSubidoBuk]   BIT             NOT NULL,
    [DocumentoFirmado]     BIT             NOT NULL,
    [MovimientoID]         INT             NULL,
    [EsHistorico]          BIT             NOT NULL,
    [EstadoContable]       VARCHAR (30)    NULL,
    [SourceRecordKey]      NVARCHAR (200)  NULL,
    [VinculoLaboralId]     NVARCHAR (80)   NULL,
    [EarningPeriodId]      NVARCHAR (40)   NULL,
    PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Compras_Empleado_Periodo_Historico]
    ON [dbo].[Acuerdos_Compra]([EmployeeID] ASC, [PeriodoComprado] ASC, [EsHistorico] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Compras_EmployeeID]
    ON [dbo].[Acuerdos_Compra]([EmployeeID] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Compras_SourceRecordKey]
    ON [dbo].[Acuerdos_Compra]([SourceRecordKey] ASC) WHERE ([SourceRecordKey] IS NOT NULL);


GO


GO
CREATE TABLE [dbo].[Areas] (
    [AreaID]         INT            NOT NULL,
    [Name]           NVARCHAR (200) NOT NULL,
    [Status]         VARCHAR (50)   NULL,
    [ParentAreaID]   INT            NULL,
    [DepartmentID]   INT            NULL,
    [DepartmentName] NVARCHAR (200) NULL,
    [DivisionID]     INT            NULL,
    [DivisionName]   NVARCHAR (200) NULL,
    [CostCenter]     VARCHAR (50)   NULL,
    [CreatedAt]      DATETIME       NULL,
    [UpdatedAt]      DATETIME       NULL,
    PRIMARY KEY CLUSTERED ([AreaID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Areas_Status]
    ON [dbo].[Areas]([Status] ASC)
    INCLUDE([Name], [ParentAreaID]);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Areas_ParentAreaID]
    ON [dbo].[Areas]([ParentAreaID] ASC)
    INCLUDE([Name], [Status]);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Areas_CostCenter]
    ON [dbo].[Areas]([CostCenter] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Areas_DivisionID]
    ON [dbo].[Areas]([DivisionID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Areas_DepartmentID]
    ON [dbo].[Areas]([DepartmentID] ASC);


GO


GO
CREATE TABLE [dbo].[Cargos] (
    [CargoID]        INT            NOT NULL,
    [Code]           VARCHAR (100)  NULL,
    [Name]           NVARCHAR (200) NOT NULL,
    [Description]    NVARCHAR (MAX) NULL,
    [Requirements]   NVARCHAR (MAX) NULL,
    [RoleFamilyID]   INT            NULL,
    [RoleFamilyName] NVARCHAR (100) NULL,
    [CreatedAt]      DATETIME       NULL,
    [UpdatedAt]      DATETIME       NULL,
    PRIMARY KEY CLUSTERED ([CargoID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Cargos_Code]
    ON [dbo].[Cargos]([Code] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Cargos_RoleFamilyID]
    ON [dbo].[Cargos]([RoleFamilyID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Cargos_Name]
    ON [dbo].[Cargos]([Name] ASC);


GO


GO
CREATE TABLE [dbo].[Cargos_Areas] (
    [CargoID] INT NOT NULL,
    [AreaID]  INT NOT NULL,
    PRIMARY KEY CLUSTERED ([CargoID] ASC, [AreaID] ASC)
);


GO


GO
CREATE TABLE [dbo].[CesadoProceso] (
    [CesadoProcesoID]           INT             IDENTITY (1, 1) NOT NULL,
    [EmployeeID]                INT             NOT NULL,
    [Periodo]                   NVARCHAR (20)   NULL,
    [NetoLbs]                   DECIMAL (18, 2) NULL,
    [ComentariosRemuneraciones] NVARCHAR (1000) NULL,
    [FechaEnvioListaFinanzas]   DATE            NULL,
    [AdministracionPunto]       NVARCHAR (100)  NULL,
    [FechaLiberacionAdmin]      DATE            NULL,
    [MacrosEnviadasFinanzas]    BIT             NOT NULL,
    [FechaPago]                 DATE            NULL,
    [EnviadoPorPlataforma]      BIT             NOT NULL,
    [TieneActivoEmpresa]        BIT             NOT NULL,
    [TieneDescuentoEquipo]      BIT             NOT NULL,
    [ActualizadoEl]             DATETIME2 (7)   NULL,
    [ActualizadoPor]            NVARCHAR (150)  NULL,
    [Origen]                    NVARCHAR (10)   NOT NULL,
    [SeguimientoActivo]         BIT             NOT NULL,
    [DesactivadoPor]            NVARCHAR (150)  NULL,
    [DesactivadoEl]             DATETIME2 (7)   NULL,
    [MotivoDesactivacion]       NVARCHAR (300)  NULL,
    [Liquidacion]               BIT             NULL,
    [FechaIngreso]              DATE            NULL,
    [FechaCese]                 DATE            NULL,
    [CompanyID]                 INT             NULL,
    [VinculoLaboralId]          NVARCHAR (80)   NULL,
    [MotivoCese]                NVARCHAR (100)  NULL,
    [ExpedienteClave]           CHAR (64)       NULL,
    [DatosOrigenJson]           NVARCHAR (MAX)  NULL,
    [HashOrigen]                CHAR (64)       NULL,
    [EstadoGeneral]             NVARCHAR (30)   NOT NULL,
    [EstadoVerificacionBUK]     NVARCHAR (30)   NOT NULL,
    [EstadoVerificacionActivos] NVARCHAR (30)   NOT NULL,
    [TieneActivoVerificado]     BIT             NULL,
    [FechaVerificacionBUK]      DATETIME2 (7)   NULL,
    [FechaVerificacionActivos]  DATETIME2 (7)   NULL,
    [VerificadoBUKPor]          NVARCHAR (150)  NULL,
    [VerificadoActivosPor]      NVARCHAR (150)  NULL,
    [ObservacionVerificacion]   NVARCHAR (1000) NULL,
    [CreadoEl]                  DATETIME2 (7)   NOT NULL,
    [CreadoPor]                 NVARCHAR (150)  NULL,
    [RowVersion]                ROWVERSION      NOT NULL,
    [FechaEnvioMacrosFinanzas]  DATE            NULL,
    PRIMARY KEY CLUSTERED ([CesadoProcesoID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_CesadoProceso_Company]
    ON [dbo].[CesadoProceso]([CompanyID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_CesadoProceso_Emp]
    ON [dbo].[CesadoProceso]([EmployeeID] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_CesadoProceso_Expediente]
    ON [dbo].[CesadoProceso]([ExpedienteClave] ASC) WHERE ([ExpedienteClave] IS NOT NULL);


GO


GO
CREATE NONCLUSTERED INDEX [IX_CesadoProceso_Empleado_Fechas]
    ON [dbo].[CesadoProceso]([EmployeeID] ASC, [FechaIngreso] ASC, [FechaCese] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_CesadoProceso_Estado]
    ON [dbo].[CesadoProceso]([EstadoGeneral] ASC, [EstadoVerificacionActivos] ASC, [SeguimientoActivo] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_CesadoProceso_Vinculo]
    ON [dbo].[CesadoProceso]([VinculoLaboralId] ASC);


GO


GO
CREATE TABLE [dbo].[CesadoProcesoActivos] (
    [CesadoProcesoActivoID] BIGINT         IDENTITY (1, 1) NOT NULL,
    [CesadoProcesoID]       INT            NOT NULL,
    [ZohoKardexID]          INT            NULL,
    [ZohoKardexDetalleID]   BIGINT         NULL,
    [TrasladoID]            INT            NULL,
    [EvidenciaClave]        CHAR (64)      NOT NULL,
    [TipoActivo]            NVARCHAR (40)  NOT NULL,
    [IdentificadorActivo]   NVARCHAR (100) NULL,
    [NumeroSerie]           NVARCHAR (50)  NULL,
    [EstadoActivo]          NVARCHAR (30)  NOT NULL,
    [FechaAsignacion]       DATE           NULL,
    [FechaDesasignacion]    DATE           NULL,
    [OrigenEvidencia]       NVARCHAR (20)  NOT NULL,
    [EstadoVerificacion]    NVARCHAR (30)  NOT NULL,
    [RequiereDevolucion]    BIT            NULL,
    [ObservacionInterna]    NVARCHAR (500) NULL,
    [MensajePublico]        NVARCHAR (400) NULL,
    [EsPublico]             BIT            NOT NULL,
    [CreadoEl]              DATETIME2 (7)  NOT NULL,
    [CreadoPor]             NVARCHAR (150) NULL,
    [ActualizadoEl]         DATETIME2 (7)  NULL,
    [ActualizadoPor]        NVARCHAR (150) NULL,
    CONSTRAINT [PK_CesadoProcesoActivos] PRIMARY KEY CLUSTERED ([CesadoProcesoActivoID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_CesadoProcesoActivos_Detalle]
    ON [dbo].[CesadoProcesoActivos]([CesadoProcesoID] ASC, [ZohoKardexDetalleID] ASC) WHERE ([ZohoKardexDetalleID] IS NOT NULL);


GO


GO
CREATE NONCLUSTERED INDEX [IX_CesadoProcesoActivos_Identificador]
    ON [dbo].[CesadoProcesoActivos]([IdentificadorActivo] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_CesadoProcesoActivos_Traslado]
    ON [dbo].[CesadoProcesoActivos]([TrasladoID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_CesadoProcesoActivos_Cesado_Estado]
    ON [dbo].[CesadoProcesoActivos]([CesadoProcesoID] ASC, [EstadoVerificacion] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_CesadoProcesoActivos_Evidencia]
    ON [dbo].[CesadoProcesoActivos]([EvidenciaClave] ASC);


GO


GO
CREATE TABLE [dbo].[CesadoProcesoHistorial] (
    [CesadoProcesoHistorialID] BIGINT          IDENTITY (1, 1) NOT NULL,
    [CesadoProcesoID]          INT             NOT NULL,
    [EventoClave]              CHAR (64)       NOT NULL,
    [TipoEvento]               NVARCHAR (30)   NOT NULL,
    [Campo]                    NVARCHAR (80)   NULL,
    [ValorAnterior]            NVARCHAR (1000) NULL,
    [ValorNuevo]               NVARCHAR (1000) NULL,
    [EstadoAnterior]           NVARCHAR (30)   NULL,
    [EstadoNuevo]              NVARCHAR (30)   NULL,
    [Motivo]                   NVARCHAR (300)  NULL,
    [Origen]                   NVARCHAR (20)   NOT NULL,
    [Usuario]                  NVARCHAR (150)  NULL,
    [FechaEvento]              DATETIME2 (7)   NOT NULL,
    [MensajePublico]           NVARCHAR (400)  NULL,
    [EsPublico]                BIT             NOT NULL,
    CONSTRAINT [PK_CesadoProcesoHistorial] PRIMARY KEY CLUSTERED ([CesadoProcesoHistorialID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_CesadoProcesoHistorial_Evento]
    ON [dbo].[CesadoProcesoHistorial]([EventoClave] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_CesadoProcesoHistorial_Cesado_Fecha]
    ON [dbo].[CesadoProcesoHistorial]([CesadoProcesoID] ASC, [FechaEvento] DESC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_CesadoProcesoHistorial_Publico]
    ON [dbo].[CesadoProcesoHistorial]([EsPublico] ASC, [FechaEvento] DESC);


GO


GO
CREATE TABLE [dbo].[Companies] (
    [CompanyID]        INT            NOT NULL,
    [Name]             NVARCHAR (200) NOT NULL,
    [RUC]              VARCHAR (20)   NULL,
    [BusinessActivity] NVARCHAR (MAX) NULL,
    [Email]            NVARCHAR (150) NULL,
    [Address]          NVARCHAR (MAX) NULL,
    [City]             NVARCHAR (100) NULL,
    [IsActive]         BIT            NOT NULL,
    [CreatedAt]        DATETIME       NULL,
    [UpdatedAt]        DATETIME       NULL,
    PRIMARY KEY CLUSTERED ([CompanyID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Companies_Email]
    ON [dbo].[Companies]([Email] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Companies_IsActive]
    ON [dbo].[Companies]([IsActive] ASC)
    INCLUDE([Name], [RUC], [City]);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Companies_RUC]
    ON [dbo].[Companies]([RUC] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Companies_City_IsActive]
    ON [dbo].[Companies]([City] ASC, [IsActive] ASC)
    INCLUDE([Name], [RUC]);


GO


GO
CREATE TABLE [dbo].[Convenios_Acumulacion] (
    [Id]                   INT             IDENTITY (1, 1) NOT NULL,
    [EmployeeID]           INT             NOT NULL,
    [PeriodoAcumulado]     VARCHAR (20)    NOT NULL,
    [DiasAcumulados]       DECIMAL (12, 4) NOT NULL,
    [FechaDocumento]       DATE            NULL,
    [NumeroDocumentoLegal] VARCHAR (50)    NULL,
    [Estado]               VARCHAR (20)    NOT NULL,
    [CreatedAt]            DATETIME2 (7)   NOT NULL,
    [DocumentoSubidoBuk]   BIT             NOT NULL,
    [DocumentoFirmado]     BIT             NOT NULL,
    [MovimientoID]         INT             NULL,
    [EsHistorico]          BIT             NOT NULL,
    [EstadoContable]       VARCHAR (30)    NULL,
    [SourceRecordKey]      NVARCHAR (200)  NULL,
    [VinculoLaboralId]     NVARCHAR (80)   NULL,
    [EarningPeriodId]      NVARCHAR (40)   NULL,
    PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Convenios_EmployeeID]
    ON [dbo].[Convenios_Acumulacion]([EmployeeID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Convenios_Empleado_Periodo_Historico]
    ON [dbo].[Convenios_Acumulacion]([EmployeeID] ASC, [PeriodoAcumulado] ASC, [EsHistorico] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Convenios_SourceRecordKey]
    ON [dbo].[Convenios_Acumulacion]([SourceRecordKey] ASC) WHERE ([SourceRecordKey] IS NOT NULL);


GO


GO
CREATE TABLE [dbo].[EmpleadoPeriodos] (
    [PeriodoID]        INT            IDENTITY (1, 1) NOT NULL,
    [EmployeeID]       INT            NOT NULL,
    [HireDateAnterior] DATE           NULL,
    [FechaCese]        DATE           NULL,
    [CompanyID]        INT            NULL,
    [CesadoProcesoID]  INT            NULL,
    [VinculoLaboralId] NVARCHAR (80)  NULL,
    [MotivoCese]       NVARCHAR (100) NULL,
    [CreadoEl]         DATETIME2 (7)  NOT NULL,
    CONSTRAINT [PK_EmpleadoPeriodos] PRIMARY KEY CLUSTERED ([PeriodoID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_EmpleadoPeriodos_CesadoProceso]
    ON [dbo].[EmpleadoPeriodos]([CesadoProcesoID] ASC) WHERE ([CesadoProcesoID] IS NOT NULL);


GO


GO
CREATE NONCLUSTERED INDEX [IX_EmpleadoPeriodos_Empleado_Fechas]
    ON [dbo].[EmpleadoPeriodos]([EmployeeID] ASC, [FechaCese] ASC);


GO


GO
CREATE TABLE [dbo].[Empleados] (
    [EmployeeID]                 INT             NOT NULL,
    [PersonID]                   INT             NULL,
    [CompanyID]                  INT             NOT NULL,
    [CodeSheet]                  VARCHAR (50)    NULL,
    [FirstName]                  NVARCHAR (100)  NULL,
    [Surname]                    NVARCHAR (100)  NULL,
    [SecondSurname]              NVARCHAR (100)  NULL,
    [FullName]                   NVARCHAR (200)  NOT NULL,
    [Email]                      NVARCHAR (150)  NOT NULL,
    [HireDate]                   DATE            NULL,
    [Status]                     VARCHAR (50)    NULL,
    [AreaID]                     INT             NULL,
    [CargoID]                    INT             NULL,
    [BossID]                     INT             NULL,
    [LastSyncAt]                 DATETIME        NULL,
    [FechaCese]                  DATE            NULL,
    [MotivoCese]                 VARCHAR (100)   NULL,
    [TipoContrato]               VARCHAR (100)   NULL,
    [RegimenLaboral]             VARCHAR (50)    NULL,
    [JornadaHorasSemana]         INT             NULL,
    [DiasLaboralesSemana]        INT             NULL,
    [DiasLaboralesDetalle]       VARCHAR (10)    NULL,
    [DiasVacacionesAnuales]      DECIMAL (12, 4) NULL,
    [VacacionesProgresivasDesde] DATE            NULL,
    [SaldoActualBuk]             DECIMAL (12, 4) NULL,
    [SaldoLegalesBuk]            DECIMAL (12, 4) NULL,
    [SaldoLegalesVencidasBuk]    DECIMAL (12, 4) NULL,
    [TipoDocumento]              VARCHAR (10)    NULL,
    [NumeroDocumento]            VARCHAR (20)    NULL,
    [MissingSyncs]               INT             NOT NULL,
    [DEPARTAMENTO]               VARCHAR (500)   NULL,
    [BossIDMap]                  INT             NULL,
    [SaldosBukSyncAt]            DATETIME2 (7)   NULL,
    PRIMARY KEY CLUSTERED ([EmployeeID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Empleados_PersonID]
    ON [dbo].[Empleados]([PersonID] ASC)
    INCLUDE([CompanyID], [Status]);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Empleados_NumeroDocumento]
    ON [dbo].[Empleados]([NumeroDocumento] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Empleados_BossIDMap]
    ON [dbo].[Empleados]([BossIDMap] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Empleados_CompanyID_FullName]
    ON [dbo].[Empleados]([CompanyID] ASC, [FullName] ASC)
    INCLUDE([Email]);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Empleados_Status_BossID]
    ON [dbo].[Empleados]([Status] ASC, [BossID] ASC)
    INCLUDE([EmployeeID], [FirstName], [Surname]);


GO


GO
CREATE TABLE [dbo].[Indicadores_Ciclo_Captura] (
    [CaptureID]                   INT            IDENTITY (1, 1) NOT NULL,
    [Anio]                        SMALLINT       NOT NULL,
    [Mes]                         TINYINT        NOT NULL,
    [CicloHito]                   VARCHAR (20)   NOT NULL,
    [VersionCalculo]              SMALLINT       NOT NULL,
    [InicioHorizonte]             DATE           NOT NULL,
    [FinHorizonte]                DATE           NOT NULL,
    [FechaProgramada]             DATE           NOT NULL,
    [FechaReferencia]             DATE           NOT NULL,
    [FechaCapturaUtc]             DATETIME2 (7)  NULL,
    [Estado]                      VARCHAR (20)   NOT NULL,
    [UniversoEsperado]            INT            NOT NULL,
    [FilasCapturadas]             INT            NOT NULL,
    [Finalizada]                  BIT            NOT NULL,
    [FechaFotografia]             DATE           NULL,
    [ObjetivoPlanificacion]       DECIMAL (5, 2) NOT NULL,
    [ObjetivoRegistroBuk]         DECIMAL (5, 2) NOT NULL,
    [ObjetivoGoce]                DECIMAL (5, 2) NOT NULL,
    [UniversoEvaluado]            INT            NOT NULL,
    [UniversoIndeterminado]       INT            NOT NULL,
    [UniversoExcluidoJustificado] INT            NOT NULL,
    [CapturaVersion]              SMALLINT       NOT NULL,
    CONSTRAINT [PK_Indicadores_Ciclo_Captura] PRIMARY KEY CLUSTERED ([CaptureID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Indicadores_Captura_Ciclo_Hito_Version]
    ON [dbo].[Indicadores_Ciclo_Captura]([Anio] ASC, [Mes] ASC, [CicloHito] ASC, [VersionCalculo] ASC, [FechaFotografia] ASC, [CapturaVersion] ASC);


GO


GO
CREATE TABLE [dbo].[Indicadores_Ciclo_Excepcion] (
    [ExceptionID]            BIGINT          IDENTITY (1, 1) NOT NULL,
    [CaptureID]              INT             NULL,
    [Anio]                   SMALLINT        NOT NULL,
    [Mes]                    TINYINT         NOT NULL,
    [CicloHito]              VARCHAR (20)    NOT NULL,
    [VersionCalculo]         SMALLINT        NOT NULL,
    [CapturaVersion]         SMALLINT        NOT NULL,
    [FechaFotografia]        DATE            NULL,
    [EmployeeID]             INT             NOT NULL,
    [TipoExcepcion]          VARCHAR (40)    NOT NULL,
    [Estado]                 VARCHAR (30)    NOT NULL,
    [Motivo]                 VARCHAR (500)   NOT NULL,
    [VinculoLaboralId]       NVARCHAR (80)   NULL,
    [EarningPeriodId]        NVARCHAR (40)   NULL,
    [Periodo]                VARCHAR (20)    NULL,
    [Bolsa]                  VARCHAR (30)    NULL,
    [FechaVencimiento]       DATE            NULL,
    [NeedKey]                VARCHAR (64)    NULL,
    [DiasConocidos]          DECIMAL (12, 4) NULL,
    [DiasIndeterminados]     BIT             NOT NULL,
    [Evidencia]              NVARCHAR (2000) NULL,
    [DetectadoEnUtc]         DATETIME2 (7)   NOT NULL,
    [ResueltoEnUtc]          DATETIME2 (7)   NULL,
    [ResueltoPor]            NVARCHAR (150)  NULL,
    [EvaluacionOrigenId]     BIGINT          NULL,
    [EvaluacionResolucionId] BIGINT          NULL,
    CONSTRAINT [PK_Indicadores_Excepcion] PRIMARY KEY CLUSTERED ([ExceptionID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Indicadores_Excepcion_NeedKey]
    ON [dbo].[Indicadores_Ciclo_Excepcion]([NeedKey] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Indicadores_Excepcion_Empleado_Estado]
    ON [dbo].[Indicadores_Ciclo_Excepcion]([EmployeeID] ASC, [Estado] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Indicadores_Excepcion_Captura_Empleado]
    ON [dbo].[Indicadores_Ciclo_Excepcion]([Anio] ASC, [Mes] ASC, [CicloHito] ASC, [CapturaVersion] ASC, [EmployeeID] ASC);


GO


GO
CREATE TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] (
    [DetailID]         BIGINT          IDENTITY (1, 1) NOT NULL,
    [SnapshotID]       INT             NOT NULL,
    [EmployeeID]       INT             NOT NULL,
    [LedgerID]         INT             NOT NULL,
    [Periodo]          VARCHAR (20)    NOT NULL,
    [VinculoLaboralId] NVARCHAR (80)   NULL,
    [EarningPeriodId]  NVARCHAR (40)   NULL,
    [Bolsa]            VARCHAR (30)    NOT NULL,
    [FechaVencimiento] DATE            NOT NULL,
    [Clasificacion]    VARCHAR (15)    NOT NULL,
    [DiasNecesarios]   DECIMAL (12, 4) NOT NULL,
    [InicioHorizonte]  DATE            NOT NULL,
    [FinHorizonte]     DATE            NOT NULL,
    [NeedKey]          VARCHAR (64)    NULL,
    CONSTRAINT [PK_Indicadores_Ciclo_Necesidad] PRIMARY KEY CLUSTERED ([DetailID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Indicadores_Necesidad_Snapshot_NeedKey_Clase]
    ON [dbo].[Indicadores_Ciclo_Necesidad_Detalle]([SnapshotID] ASC, [NeedKey] ASC, [Clasificacion] ASC) WHERE ([NeedKey] IS NOT NULL);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Indicadores_Necesidad_NeedKey]
    ON [dbo].[Indicadores_Ciclo_Necesidad_Detalle]([NeedKey] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Indicadores_Necesidad_Snapshot_Ledger_Clase]
    ON [dbo].[Indicadores_Ciclo_Necesidad_Detalle]([SnapshotID] ASC, [LedgerID] ASC, [Clasificacion] ASC);


GO


GO
CREATE TABLE [dbo].[Indicadores_Objetivos] (
    [VigenteDesde]          DATE           NOT NULL,
    [ObjetivoPlanificacion] DECIMAL (5, 2) NOT NULL,
    [ObjetivoRegistroBuk]   DECIMAL (5, 2) NOT NULL,
    [ObjetivoGoce]          DECIMAL (5, 2) NOT NULL,
    [CreadoEl]              DATETIME2 (7)  NOT NULL,
    [CreadoPor]             NVARCHAR (256) NOT NULL,
    [Nota]                  NVARCHAR (500) NULL,
    CONSTRAINT [PK_Indicadores_Objetivos] PRIMARY KEY CLUSTERED ([VigenteDesde] ASC)
);


GO


GO
CREATE TABLE [dbo].[Indicadores_PoliticaVencidos] (
    [PoliticaID]   INT            IDENTITY (1, 1) NOT NULL,
    [VigenteDesde] DATE           NOT NULL,
    [Politica]     CHAR (1)       NOT NULL,
    [CreadoEl]     DATETIME2 (0)  NOT NULL,
    [CreadoPor]    NVARCHAR (150) NULL,
    [Nota]         NVARCHAR (300) NULL,
    CONSTRAINT [PK_Indicadores_PoliticaVencidos] PRIMARY KEY CLUSTERED ([PoliticaID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Indicadores_Politica_VigenteDesde]
    ON [dbo].[Indicadores_PoliticaVencidos]([VigenteDesde] ASC);


GO


GO
CREATE TABLE [dbo].[Indicadores_Snapshot_Mensual] (
    [SnapshotID]                   INT             IDENTITY (1, 1) NOT NULL,
    [Anio]                         SMALLINT        NOT NULL,
    [Mes]                          TINYINT         NOT NULL,
    [EmployeeID]                   INT             NOT NULL,
    [AreaID]                       INT             NULL,
    [CargoID]                      INT             NULL,
    [BossEmployeeID]               INT             NULL,
    [DiasNecesarios]               DECIMAL (12, 4) NOT NULL,
    [DiasPlanificados]             DECIMAL (12, 4) NOT NULL,
    [DiasRegistrados]              DECIMAL (12, 4) NOT NULL,
    [DiasEjecutados]               DECIMAL (12, 4) NOT NULL,
    [DiasCortadosPorVencimiento]   DECIMAL (12, 4) NOT NULL,
    [DiasRegistradosSinPlan]       DECIMAL (12, 4) NOT NULL,
    [DiasSinVencimiento]           DECIMAL (12, 4) NOT NULL,
    [SaldoDisponible]              DECIMAL (12, 4) NOT NULL,
    [PlanesTotal]                  INT             NOT NULL,
    [PlanesExactos]                INT             NOT NULL,
    [PlanesParciales]              INT             NOT NULL,
    [PlanesPendientes]             INT             NOT NULL,
    [SolicitudesRegistradas]       INT             NOT NULL,
    [Cerrado]                      BIT             NOT NULL,
    [FechaCierre]                  DATETIME2 (0)   NULL,
    [OrigenCalculo]                VARCHAR (20)    NOT NULL,
    [ActualizadoEn]                DATETIME2 (0)   NOT NULL,
    [EsGoceNormal]                 BIT             NOT NULL,
    [DiasPlanificadosTotal]        DECIMAL (12, 4) NOT NULL,
    [DiasRegistradosTotal]         DECIMAL (12, 4) NOT NULL,
    [DiasEjecutadosTotal]          DECIMAL (12, 4) NOT NULL,
    [DiasNecesariosDevengo]        DECIMAL (12, 4) NOT NULL,
    [DiasSaldoRiesgo]              DECIMAL (12, 4) NOT NULL,
    [DiasSaldoDevengo]             DECIMAL (12, 4) NOT NULL,
    [PoliticaVencidos]             CHAR (1)        NULL,
    [DiasExcluidosPolitica]        DECIMAL (12, 4) NOT NULL,
    [DiasTruncosExcluidos]         DECIMAL (12, 4) NOT NULL,
    [CicloHito]                    VARCHAR (20)    NOT NULL,
    [VersionCalculo]               SMALLINT        NOT NULL,
    [FechaReferencia]              DATE            NULL,
    [DiasNecesariosVencidos]       DECIMAL (12, 4) NOT NULL,
    [DiasNecesariosPorVencer]      DECIMAL (12, 4) NOT NULL,
    [DiasCubiertosVencidos]        DECIMAL (12, 4) NOT NULL,
    [DiasNecesariosTransicion]     DECIMAL (12, 4) NOT NULL,
    [DiasNecesariosOperativoCarry] DECIMAL (12, 4) NOT NULL,
    [DiasCubiertosPorVencer]       DECIMAL (12, 4) NOT NULL,
    [FechaFotografia]              DATE            NULL,
    [CapturaVersion]               SMALLINT        NOT NULL,
    [EsProvisional]                BIT             NOT NULL,
    CONSTRAINT [PK_Indicadores_Snapshot] PRIMARY KEY CLUSTERED ([SnapshotID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Indicadores_Ciclo_Empleado]
    ON [dbo].[Indicadores_Snapshot_Mensual]([Anio] ASC, [Mes] ASC, [EmployeeID] ASC, [CicloHito] ASC, [VersionCalculo] ASC, [FechaFotografia] ASC, [CapturaVersion] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Indicadores_Snapshot_Anio_Mes]
    ON [dbo].[Indicadores_Snapshot_Mensual]([Anio] ASC, [Mes] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Indicadores_Empleado]
    ON [dbo].[Indicadores_Snapshot_Mensual]([EmployeeID] ASC, [Anio] ASC, [Mes] ASC);


GO


GO
CREATE TABLE [dbo].[IntegrationConnections] (
    [ConnectionID]   INT            IDENTITY (1, 1) NOT NULL,
    [ConnectionName] NVARCHAR (100) NOT NULL,
    [Provider]       NVARCHAR (50)  NOT NULL,
    [BaseUrl]        NVARCHAR (300) NOT NULL,
    [AuthHeaderName] NVARCHAR (50)  NULL,
    [SecretKey]      NVARCHAR (200) NOT NULL,
    [IsEnabled]      BIT            NOT NULL,
    [CreatedAt]      DATETIME2 (7)  NOT NULL,
    [UpdatedAt]      DATETIME2 (7)  NULL,
    [AuthType]       NVARCHAR (30)  NOT NULL,
    PRIMARY KEY CLUSTERED ([ConnectionID] ASC),
    UNIQUE NONCLUSTERED ([ConnectionName] ASC)
);


GO


GO
CREATE TABLE [dbo].[IntegrationEndpoints] (
    [EndpointID]     INT            IDENTITY (1, 1) NOT NULL,
    [ConnectionID]   INT            NOT NULL,
    [Code]           NVARCHAR (50)  NOT NULL,
    [Path]           NVARCHAR (200) NOT NULL,
    [CronExpression] NVARCHAR (50)  NULL,
    [TimeZoneId]     NVARCHAR (50)  NOT NULL,
    [IsEnabled]      BIT            NOT NULL,
    [AllowManualRun] BIT            NOT NULL,
    [PageSize]       INT            NOT NULL,
    [SettingsJson]   NVARCHAR (MAX) NULL,
    [CreatedAt]      DATETIME2 (7)  NOT NULL,
    [UpdatedAt]      DATETIME2 (7)  NULL,
    [AutoRunEnabled] BIT            NOT NULL,
    [RecoveryPolicy] NVARCHAR (20)  NOT NULL,
    [LastFiredAt]    DATETIME2 (7)  NULL,
    [Category]       NVARCHAR (40)  NOT NULL,
    [DisplayOrder]   INT            NOT NULL,
    [DisplayName]    NVARCHAR (150) NULL,
    [Description]    NVARCHAR (500) NULL,
    PRIMARY KEY CLUSTERED ([EndpointID] ASC),
    CONSTRAINT [UQ_IntegrationEndpoints_ConnCode] UNIQUE NONCLUSTERED ([ConnectionID] ASC, [Code] ASC)
);


GO


GO
CREATE TABLE [dbo].[IntegrationFlowRuns] (
    [FlowRunID]           INT             IDENTITY (1, 1) NOT NULL,
    [FlowID]              INT             NOT NULL,
    [FlowName]            NVARCHAR (150)  NOT NULL,
    [TriggerType]         NVARCHAR (10)   NOT NULL,
    [TriggeredByUserID]   INT             NULL,
    [Status]              NVARCHAR (15)   NOT NULL,
    [StartedAt]           DATETIME2 (7)   NOT NULL,
    [FinishedAt]          DATETIME2 (7)   NULL,
    [TotalSteps]          INT             NOT NULL,
    [SucceededSteps]      INT             NOT NULL,
    [PartialSuccessSteps] INT             NOT NULL,
    [FailedSteps]         INT             NOT NULL,
    [SkippedSteps]        INT             NOT NULL,
    [ErrorMessage]        NVARCHAR (1000) NULL,
    CONSTRAINT [PK_IntegrationFlowRuns] PRIMARY KEY CLUSTERED ([FlowRunID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_IntegrationFlowRuns_Running]
    ON [dbo].[IntegrationFlowRuns]([FlowID] ASC) WHERE ([Status]=N'Running');


GO


GO
CREATE NONCLUSTERED INDEX [IX_IntegrationFlowRuns_Flow_StartedAt]
    ON [dbo].[IntegrationFlowRuns]([FlowID] ASC, [StartedAt] DESC);


GO


GO
CREATE TABLE [dbo].[IntegrationFlowRunSteps] (
    [FlowRunStepID]       INT             IDENTITY (1, 1) NOT NULL,
    [FlowRunID]           INT             NOT NULL,
    [FlowStepID]          INT             NULL,
    [EndpointID]          INT             NOT NULL,
    [StepOrder]           INT             NOT NULL,
    [EndpointCode]        NVARCHAR (50)   NOT NULL,
    [EndpointDisplayName] NVARCHAR (150)  NULL,
    [Attempt]             INT             NOT NULL,
    [Status]              NVARCHAR (20)   NOT NULL,
    [StartedAt]           DATETIME2 (7)   NULL,
    [FinishedAt]          DATETIME2 (7)   NULL,
    [IntegrationRunID]    INT             NULL,
    [ErrorMessage]        NVARCHAR (1000) NULL,
    CONSTRAINT [PK_IntegrationFlowRunSteps] PRIMARY KEY CLUSTERED ([FlowRunStepID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UQ_IntegrationFlowRunSteps_Run_Order_Attempt]
    ON [dbo].[IntegrationFlowRunSteps]([FlowRunID] ASC, [StepOrder] ASC, [Attempt] ASC);


GO


GO
CREATE TABLE [dbo].[IntegrationFlows] (
    [FlowID]                       INT            IDENTITY (1, 1) NOT NULL,
    [Name]                         NVARCHAR (150) NOT NULL,
    [Description]                  NVARCHAR (500) NULL,
    [IsEnabled]                    BIT            NOT NULL,
    [AutoRunEnabled]               BIT            NOT NULL,
    [AllowManualRun]               BIT            NOT NULL,
    [CronExpression]               NVARCHAR (50)  NULL,
    [TimeZoneId]                   NVARCHAR (50)  NOT NULL,
    [RecoveryPolicy]               NVARCHAR (20)  NOT NULL,
    [FailurePolicy]                NVARCHAR (20)  NOT NULL,
    [DefaultContinuationCondition] NVARCHAR (30)  NOT NULL,
    [MaxRetries]                   INT            NOT NULL,
    [RetryDelaySeconds]            INT            NOT NULL,
    [TimeoutSeconds]               INT            NULL,
    [LastFiredAt]                  DATETIME2 (7)  NULL,
    [CreatedAt]                    DATETIME2 (7)  NOT NULL,
    [UpdatedAt]                    DATETIME2 (7)  NULL,
    CONSTRAINT [PK_IntegrationFlows] PRIMARY KEY CLUSTERED ([FlowID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UQ_IntegrationFlows_Name]
    ON [dbo].[IntegrationFlows]([Name] ASC);


GO


GO
CREATE TABLE [dbo].[IntegrationFlowSteps] (
    [FlowStepID]            INT           IDENTITY (1, 1) NOT NULL,
    [FlowID]                INT           NOT NULL,
    [EndpointID]            INT           NOT NULL,
    [StepOrder]             INT           NOT NULL,
    [DependsOnStepID]       INT           NULL,
    [DependsOnFlowID]       INT           NULL,
    [IsEnabled]             BIT           NOT NULL,
    [ContinuationCondition] NVARCHAR (30) NULL,
    [MaxRetries]            INT           NULL,
    [RetryDelaySeconds]     INT           NULL,
    [TimeoutSeconds]        INT           NULL,
    [CreatedAt]             DATETIME2 (7) NOT NULL,
    [UpdatedAt]             DATETIME2 (7) NULL,
    CONSTRAINT [PK_IntegrationFlowSteps] PRIMARY KEY CLUSTERED ([FlowStepID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UQ_IntegrationFlowSteps_Flow_Endpoint]
    ON [dbo].[IntegrationFlowSteps]([FlowID] ASC, [EndpointID] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UQ_IntegrationFlowSteps_Flow_Step]
    ON [dbo].[IntegrationFlowSteps]([FlowID] ASC, [FlowStepID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_IntegrationFlowSteps_DependsOn]
    ON [dbo].[IntegrationFlowSteps]([DependsOnFlowID] ASC, [DependsOnStepID] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UQ_IntegrationFlowSteps_Flow_Order]
    ON [dbo].[IntegrationFlowSteps]([FlowID] ASC, [StepOrder] ASC);


GO


GO
CREATE TABLE [dbo].[IntegrationRuns] (
    [RunID]             INT             IDENTITY (1, 1) NOT NULL,
    [EndpointID]        INT             NOT NULL,
    [TriggerType]       NVARCHAR (10)   NOT NULL,
    [TriggeredByUserID] INT             NULL,
    [Status]            NVARCHAR (15)   NOT NULL,
    [StartedAt]         DATETIME2 (7)   NOT NULL,
    [FinishedAt]        DATETIME2 (7)   NULL,
    [Fetched]           INT             NOT NULL,
    [Inserted]          INT             NOT NULL,
    [Updated]           INT             NOT NULL,
    [Unchanged]         INT             NOT NULL,
    [Missing]           INT             NOT NULL,
    [ErrorMessage]      NVARCHAR (1000) NULL,
    [Failed]            INT             NOT NULL,
    PRIMARY KEY CLUSTERED ([RunID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_IntegrationRuns_Endpoint_Started]
    ON [dbo].[IntegrationRuns]([EndpointID] ASC, [StartedAt] DESC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_IntegrationRuns_Running]
    ON [dbo].[IntegrationRuns]([EndpointID] ASC) WHERE ([Status]=N'Running');


GO


GO
CREATE TABLE [dbo].[IntegrationSchedulerHeartbeat] (
    [Id]         INT            NOT NULL,
    [InstanceId] NVARCHAR (150) NOT NULL,
    [StartedAt]  DATETIME2 (7)  NOT NULL,
    [LastTickAt] DATETIME2 (7)  NOT NULL,
    [UpdatedAt]  DATETIME2 (7)  NULL,
    CONSTRAINT [PK_IntegrationSchedulerHeartbeat] PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE TABLE [dbo].[Log_Impersonation] (
    [ImpersonationID]        INT           IDENTITY (1, 1) NOT NULL,
    [AdminUserID]            INT           NOT NULL,
    [ImpersonatedEmployeeID] INT           NOT NULL,
    [StartedAt]              DATETIME2 (0) NOT NULL,
    [EndedAt]                DATETIME2 (0) NULL,
    [ResolvedAppUserID]      INT           NULL,
    [ResolvedEmployeeID]     INT           NULL,
    [ResolutionMode]         VARCHAR (20)  NULL,
    [Ip]                     VARCHAR (45)  NULL,
    [Renewals]               INT           NOT NULL,
    [CloseReason]            NVARCHAR (20) NULL,
    CONSTRAINT [PK_Log_Impersonation] PRIMARY KEY CLUSTERED ([ImpersonationID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Log_Impersonation_Admin]
    ON [dbo].[Log_Impersonation]([AdminUserID] ASC, [StartedAt] ASC);


GO


GO
CREATE TABLE [dbo].[MPAV_Auditoria] (
    [Id]         BIGINT         IDENTITY (1, 1) NOT NULL,
    [PeriodId]   INT            NOT NULL,
    [Action]     VARCHAR (40)   NOT NULL,
    [Reason]     VARCHAR (500)  NOT NULL,
    [Actor]      VARCHAR (150)  NOT NULL,
    [BeforeJSON] NVARCHAR (MAX) NOT NULL,
    [AfterJSON]  NVARCHAR (MAX) NOT NULL,
    [CreatedAt]  DATETIME2 (3)  NOT NULL,
    CONSTRAINT [PK_MPAV_Auditoria] PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_MPAV_Auditoria_Periodo_Fecha]
    ON [dbo].[MPAV_Auditoria]([PeriodId] ASC, [CreatedAt] ASC);


GO


GO
CREATE TABLE [dbo].[MPAV_Bloques] (
    [Id]              INT           IDENTITY (1, 1) NOT NULL,
    [PeriodId]        INT           NOT NULL,
    [Order]           INT           NOT NULL,
    [DaysCents]       INT           NOT NULL,
    [State]           VARCHAR (30)  NOT NULL,
    [IncludesDecimal] BIT           NOT NULL,
    [Mandatory]       BIT           NOT NULL,
    [StartDate]       DATE          NOT NULL,
    [EndDate]         DATE          NOT NULL,
    [CancelledAt]     DATETIME2 (3) NULL,
    [CancelReason]    VARCHAR (300) NULL,
    [CreatedAt]       DATETIME2 (3) NOT NULL,
    [UpdatedAt]       DATETIME2 (3) NOT NULL,
    CONSTRAINT [PK_MPAV_Bloques] PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_MPAV_Bloques_Vivos_Orden]
    ON [dbo].[MPAV_Bloques]([PeriodId] ASC, [Order] ASC) WHERE ([State]<>'CANCELLED' AND [State]<>'REJECTED');


GO


GO
CREATE TABLE [dbo].[MPAV_Config] (
    [Id]                         INT           NOT NULL,
    [BloqueA]                    INT           NOT NULL,
    [BloqueB]                    INT           NOT NULL,
    [UmbralLibre]                INT           NOT NULL,
    [UmbralFlex]                 INT           NOT NULL,
    [MesesUrgAlta]               INT           NOT NULL,
    [MesesUrgMedia]              INT           NOT NULL,
    [MaxAdelanto]                INT           NOT NULL,
    [PermiteAdelanto]            BIT           NOT NULL,
    [PermiteCancelarObligatorio] BIT           NOT NULL,
    [PermiteCancelarAprobado]    BIT           NOT NULL,
    [UpdatedAt]                  DATETIME2 (3) NOT NULL,
    CONSTRAINT [PK_MPAV_Config] PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE TABLE [dbo].[MPAV_Periodos] (
    [Id]                     INT           IDENTITY (1, 1) NOT NULL,
    [EmployeeID]             INT           NOT NULL,
    [PeriodLabel]            VARCHAR (50)  NOT NULL,
    [TotalCents]             INT           NOT NULL,
    [UsedCents]              INT           NOT NULL,
    [ReservedCents]          INT           NOT NULL,
    [AccruedTodayCents]      INT           NOT NULL,
    [AdvanceCents]           INT           NOT NULL,
    [DecimalConsumed]        BIT           NOT NULL,
    [PeriodStartDate]        DATE          NOT NULL,
    [MaxGoceDate]            DATE          NOT NULL,
    [Mode]                   VARCHAR (30)  NOT NULL,
    [Version]                INT           NOT NULL,
    [CreatedAt]              DATETIME2 (3) NOT NULL,
    [UpdatedAt]              DATETIME2 (3) NOT NULL,
    [RowVersion]             ROWVERSION    NOT NULL,
    [SnapshotC4Hash]         VARCHAR (64)  NULL,
    [SnapshotC4CalculatedAt] DATETIME2 (3) NULL,
    CONSTRAINT [PK_MPAV_Periodos] PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_MPAV_Periodos_Empleado_Periodo]
    ON [dbo].[MPAV_Periodos]([EmployeeID] ASC, [PeriodLabel] ASC);


GO


GO
CREATE TABLE [dbo].[Notificaciones_Log] (
    [Id]                   BIGINT         IDENTITY (1, 1) NOT NULL,
    [PortalNotificacionId] INT            NOT NULL,
    [EmployeeID]           INT            NULL,
    [EmailDestino]         VARCHAR (150)  NOT NULL,
    [FechaEnvio]           DATETIME       NULL,
    [EstadoEnvio]          VARCHAR (50)   NOT NULL,
    [MensajeError]         NVARCHAR (MAX) NULL,
    [CuerpoHtmlEnviado]    NVARCHAR (MAX) NULL,
    PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE TABLE [dbo].[Permissions] (
    [PermissionID]   INT            IDENTITY (1, 1) NOT NULL,
    [PermissionName] NVARCHAR (100) NOT NULL,
    [Description]    NVARCHAR (255) NULL,
    PRIMARY KEY CLUSTERED ([PermissionID] ASC),
    UNIQUE NONCLUSTERED ([PermissionName] ASC)
);


GO


GO
CREATE TABLE [dbo].[Planificacion_Conciliacion_Log] (
    [Id]                INT            IDENTITY (1, 1) NOT NULL,
    [EmployeeID]        INT            NOT NULL,
    [Accion]            VARCHAR (30)   NOT NULL,
    [PlanIds]           VARCHAR (500)  NULL,
    [SolicitudIds]      VARCHAR (500)  NULL,
    [Connect_Id]        VARCHAR (100)  NULL,
    [Justificacion]     VARCHAR (1000) NULL,
    [UsuarioEmployeeID] INT            NOT NULL,
    [Fecha]             DATETIME2 (3)  NOT NULL,
    [AntesJson]         NVARCHAR (MAX) NULL,
    [DespuesJson]       NVARCHAR (MAX) NULL,
    CONSTRAINT [PK_Planificacion_Conciliacion_Log] PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Planificacion_Conciliacion_Log_Empleado_Fecha]
    ON [dbo].[Planificacion_Conciliacion_Log]([EmployeeID] ASC, [Fecha] ASC);


GO


GO
CREATE TABLE [dbo].[Planificacion_Envios] (
    [Id]                   INT             IDENTITY (1, 1) NOT NULL,
    [EmployeeID]           INT             NOT NULL,
    [EnviadoPorEmployeeID] INT             NOT NULL,
    [Tipo]                 VARCHAR (20)    NOT NULL,
    [Destinatario]         VARCHAR (150)   NOT NULL,
    [CC]                   VARCHAR (1000)  NULL,
    [FechaEnvio]           DATETIME2 (3)   NOT NULL,
    [Asunto]               NVARCHAR (250)  NOT NULL,
    [CuerpoHtml]           NVARCHAR (MAX)  NOT NULL,
    [SnapshotJson]         NVARCHAR (MAX)  NOT NULL,
    [Resultado]            VARCHAR (20)    NOT NULL,
    [Error]                NVARCHAR (1000) NULL,
    [Intentos]             INT             NOT NULL,
    [ClaveIdempotencia]    VARCHAR (200)   NOT NULL,
    [CreatedAt]            DATETIME2 (3)   NOT NULL,
    CONSTRAINT [PK_Planificacion_Envios] PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Planificacion_Envios_Empleado_Fecha]
    ON [dbo].[Planificacion_Envios]([EmployeeID] ASC, [FechaEnvio] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Planificacion_Envios_Idempotencia]
    ON [dbo].[Planificacion_Envios]([ClaveIdempotencia] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Planificacion_Envios_Estado]
    ON [dbo].[Planificacion_Envios]([EmployeeID] ASC, [Resultado] ASC, [FechaEnvio] ASC);


GO


GO
CREATE TABLE [dbo].[Planificacion_Envios_Detalle] (
    [Id]             INT             IDENTITY (1, 1) NOT NULL,
    [EnvioID]        INT             NOT NULL,
    [PlanID]         INT             NOT NULL,
    [Connect_Id]     VARCHAR (100)   NULL,
    [FechaInicio]    DATE            NOT NULL,
    [FechaFin]       DATE            NOT NULL,
    [Dias]           DECIMAL (12, 4) NOT NULL,
    [Periodo]        VARCHAR (50)    NOT NULL,
    [TipoVacaciones] VARCHAR (30)    NOT NULL,
    [PlanUpdatedAt]  DATETIME2 (3)   NULL,
    [SnapshotJson]   NVARCHAR (MAX)  NOT NULL,
    CONSTRAINT [PK_Planificacion_Envios_Detalle] PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Planificacion_Envios_Detalle_Plan]
    ON [dbo].[Planificacion_Envios_Detalle]([PlanID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Planificacion_Envios_Detalle_Envio]
    ON [dbo].[Planificacion_Envios_Detalle]([EnvioID] ASC);


GO


GO
CREATE TABLE [dbo].[Planificacion_Vacaciones] (
    [Id]                   INT             IDENTITY (1, 1) NOT NULL,
    [EmployeeID]           INT             NOT NULL,
    [FechaInicioPropuesta] DATE            NOT NULL,
    [FechaFinPropuesta]    DATE            NOT NULL,
    [DiasPropuestos]       DECIMAL (12, 4) NOT NULL,
    [Estado]               VARCHAR (50)    NOT NULL,
    [Observaciones]        NVARCHAR (MAX)  NULL,
    [CreatedAt]            DATETIME        NULL,
    [UpdatedAt]            DATETIME        NULL,
    [CreatedByEmail]       VARCHAR (150)   NULL,
    [CreatedByEmployeeID]  INT             NULL,
    [DesgloseBolsas]       NVARCHAR (MAX)  NULL,
    [DeletedAt]            DATETIME2 (3)   NULL,
    [DeletedByEmployeeID]  INT             NULL,
    [DeleteReason]         VARCHAR (300)   NULL,
    [Connect_Id]           VARCHAR (100)   NULL,
    [SolicitudID]          INT             NULL,
    [Origen]               VARCHAR (30)    NOT NULL,
    PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Planificacion_Vacaciones_EmployeeID]
    ON [dbo].[Planificacion_Vacaciones]([EmployeeID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Planificacion_ConnectId]
    ON [dbo].[Planificacion_Vacaciones]([Connect_Id] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Planificacion_SolicitudID]
    ON [dbo].[Planificacion_Vacaciones]([SolicitudID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Planificacion_Vacaciones_Vigentes]
    ON [dbo].[Planificacion_Vacaciones]([EmployeeID] ASC, [FechaInicioPropuesta] ASC) WHERE ([DeletedAt] IS NULL);


GO


GO
CREATE TABLE [dbo].[Portal_Notificaciones] (
    [Id]               INT            IDENTITY (1, 1) NOT NULL,
    [PortalId]         INT            NOT NULL,
    [CodigoEvento]     VARCHAR (50)   NOT NULL,
    [Nombre]           VARCHAR (150)  NOT NULL,
    [Asunto]           NVARCHAR (200) NOT NULL,
    [PlantillaHtml]    NVARCHAR (MAX) NOT NULL,
    [RemitenteEmail]   VARCHAR (150)  NOT NULL,
    [TipoDestinatario] VARCHAR (50)   NOT NULL,
    [CorreosFijos]     VARCHAR (500)  NULL,
    [DiasDelMes]       VARCHAR (50)   NOT NULL,
    [Activo]           BIT            NOT NULL,
    [CreatedAt]        DATETIME       NULL,
    [UpdatedAt]        DATETIME       NULL,
    PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE TABLE [dbo].[PortalExternoAcceso] (
    [AccesoID]          BIGINT         IDENTITY (1, 1) NOT NULL,
    [Portal]            NVARCHAR (40)  NOT NULL,
    [EmployeeID]        INT            NOT NULL,
    [TokenHash]         VARBINARY (32) NOT NULL,
    [CodigoHash]        VARBINARY (32) NOT NULL,
    [CodigoSalt]        VARBINARY (16) NOT NULL,
    [CorreoEnmascarado] NVARCHAR (100) NULL,
    [ExpiraEl]          DATETIME2 (7)  NOT NULL,
    [Intentos]          TINYINT        NOT NULL,
    [VerificadoEl]      DATETIME2 (7)  NULL,
    [CreadoEl]          DATETIME2 (7)  NOT NULL,
    [IpSolicitud]       NVARCHAR (45)  NULL,
    [CesadoProcesoID]   INT            NULL,
    [Estado]            NVARCHAR (20)  NOT NULL,
    [RevocadoEl]        DATETIME2 (7)  NULL,
    [RevocadoPor]       NVARCHAR (150) NULL,
    [MotivoRevocacion]  NVARCHAR (300) NULL,
    [UltimoAccesoEl]    DATETIME2 (7)  NULL,
    [ConsumidoEl]       DATETIME2 (7)  NULL,
    [CorreoDestino]     NVARCHAR (254) NULL,
    [CodigoExpiraEl]    DATETIME2 (7)  NULL,
    [CodigoEnviadoEl]   DATETIME2 (7)  NULL,
    PRIMARY KEY CLUSTERED ([AccesoID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_PortalExternoAcceso_Expira]
    ON [dbo].[PortalExternoAcceso]([Estado] ASC, [ExpiraEl] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_PortalExternoAcceso_Cesado]
    ON [dbo].[PortalExternoAcceso]([CesadoProcesoID] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_PortalAcceso_Token]
    ON [dbo].[PortalExternoAcceso]([TokenHash] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_PortalExternoAcceso_Empleado]
    ON [dbo].[PortalExternoAcceso]([EmployeeID] ASC, [Portal] ASC, [Estado] ASC);


GO


GO
CREATE TABLE [dbo].[PortalExternoConsultaLog] (
    [ConsultaID]      BIGINT         IDENTITY (1, 1) NOT NULL,
    [FechaHora]       DATETIME2 (7)  NOT NULL,
    [Portal]          NVARCHAR (40)  NOT NULL,
    [Ip]              NVARCHAR (45)  NOT NULL,
    [DocumentoHash]   VARBINARY (32) NULL,
    [Resultado]       NVARCHAR (20)  NOT NULL,
    [UserAgent]       NVARCHAR (300) NULL,
    [AccesoID]        BIGINT         NULL,
    [CesadoProcesoID] INT            NULL,
    [Ruta]            NVARCHAR (200) NULL,
    PRIMARY KEY CLUSTERED ([ConsultaID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_PortalLog_Ip]
    ON [dbo].[PortalExternoConsultaLog]([Ip] ASC, [FechaHora] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_PortalExternoConsultaLog_Acceso]
    ON [dbo].[PortalExternoConsultaLog]([AccesoID] ASC, [FechaHora] DESC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_PortalExternoConsultaLog_Cesado]
    ON [dbo].[PortalExternoConsultaLog]([CesadoProcesoID] ASC, [FechaHora] DESC);


GO


GO
CREATE TABLE [dbo].[Portals] (
    [PortalId]    INT            IDENTITY (1, 1) NOT NULL,
    [Name]        NVARCHAR (100) NOT NULL,
    [Description] NVARCHAR (255) NULL,
    [ColorHex]    VARCHAR (7)    NOT NULL,
    [Icon]        NVARCHAR (MAX) NULL,
    [Status]      NVARCHAR (50)  NOT NULL,
    [IsActive]    BIT            NOT NULL,
    [CreatedAt]   DATETIME2 (7)  NOT NULL,
    [UpdatedAt]   DATETIME2 (7)  NULL,
    [DeletedAt]   DATETIME2 (7)  NULL,
    [RoleID]      NVARCHAR (450) NULL,
    [Code]        VARCHAR (50)   NULL,
    PRIMARY KEY CLUSTERED ([PortalId] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Portals_Code]
    ON [dbo].[Portals]([Code] ASC) WHERE ([Code] IS NOT NULL);


GO


GO
CREATE TABLE [dbo].[PortalSections] (
    [SectionId]    INT            IDENTITY (1, 1) NOT NULL,
    [PortalId]     INT            NOT NULL,
    [Title]        NVARCHAR (100) NOT NULL,
    [Description]  NVARCHAR (255) NULL,
    [Icon]         NVARCHAR (MAX) NULL,
    [Route]        NVARCHAR (255) NOT NULL,
    [Status]       NVARCHAR (50)  NOT NULL,
    [SectionGroup] NVARCHAR (100) NULL,
    [DisplayOrder] INT            NOT NULL,
    [IsActive]     BIT            NOT NULL,
    PRIMARY KEY CLUSTERED ([SectionId] ASC)
);


GO


GO
CREATE TABLE [dbo].[Remuneraciones_Historico_Auditoria] (
    [Id]              INT             IDENTITY (1, 1) NOT NULL,
    [Accion]          VARCHAR (40)    NOT NULL,
    [Actor]           VARCHAR (150)   NOT NULL,
    [Tipo]            VARCHAR (20)    NOT NULL,
    [SourceRecordKey] NVARCHAR (200)  NOT NULL,
    [EmployeeID]      INT             NOT NULL,
    [Periodo]         VARCHAR (20)    NOT NULL,
    [Dias]            DECIMAL (10, 2) NOT NULL,
    [MovimientoID]    INT             NULL,
    [Detalle]         VARCHAR (2000)  NULL,
    [Fecha]           DATETIME2 (7)   NOT NULL,
    CONSTRAINT [PK_Remuneraciones_Historico_Auditoria] PRIMARY KEY CLUSTERED ([Id] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Hist_Audit_Tipo_Fecha]
    ON [dbo].[Remuneraciones_Historico_Auditoria]([Tipo] ASC, [Fecha] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Hist_Audit_SourceRecordKey]
    ON [dbo].[Remuneraciones_Historico_Auditoria]([SourceRecordKey] ASC);


GO


GO
CREATE TABLE [dbo].[Roles] (
    [RoleID]      INT            IDENTITY (1, 1) NOT NULL,
    [RoleName]    NVARCHAR (50)  NOT NULL,
    [Description] NVARCHAR (255) NULL,
    PRIMARY KEY CLUSTERED ([RoleID] ASC),
    UNIQUE NONCLUSTERED ([RoleName] ASC)
);


GO


GO
CREATE TABLE [dbo].[Solicitud_Asignaciones] (
    [AsignacionID]     INT             IDENTITY (1, 1) NOT NULL,
    [VacationID]       INT             NOT NULL,
    [MovimientoID]     INT             NOT NULL,
    [Bolsa]            VARCHAR (30)    NOT NULL,
    [Periodo]          NVARCHAR (20)   NULL,
    [Dias]             DECIMAL (12, 4) NOT NULL,
    [CreadoEl]         DATETIME2 (7)   NOT NULL,
    [VinculoLaboralId] NVARCHAR (80)   NULL,
    [EarningPeriodId]  NVARCHAR (40)   NULL,
    CONSTRAINT [PK_Solicitud_Asignaciones] PRIMARY KEY CLUSTERED ([AsignacionID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Asig_Detalle]
    ON [dbo].[Solicitud_Asignaciones]([VacationID] ASC, [MovimientoID] ASC, [Bolsa] ASC, [Periodo] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Asig_Movimiento]
    ON [dbo].[Solicitud_Asignaciones]([MovimientoID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Asig_Vacation]
    ON [dbo].[Solicitud_Asignaciones]([VacationID] ASC);


GO


GO
CREATE TABLE [dbo].[Solicitudes_Vacaciones] (
    [VacationID]              INT             NOT NULL,
    [EmployeeID]              INT             NOT NULL,
    [StartDate]               DATE            NOT NULL,
    [EndDate]                 DATE            NOT NULL,
    [CalendarDays]            DECIMAL (10, 2) NOT NULL,
    [WorkingDays]             DECIMAL (10, 2) NOT NULL,
    [Status]                  VARCHAR (50)    NOT NULL,
    [VacationTypeID]          INT             NULL,
    [RequestedAt]             DATETIME        NULL,
    [ApprovedAt]              DATETIME        NULL,
    [CreatedAt]               DATETIME        NULL,
    [RequiereAuditoria]       BIT             NULL,
    [FechaDeteccionAnulacion] DATETIME        NULL,
    [EstadoMapeo]             VARCHAR (20)    NOT NULL,
    PRIMARY KEY CLUSTERED ([VacationID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Solicitudes_EstadoMapeo_EmployeeID]
    ON [dbo].[Solicitudes_Vacaciones]([EstadoMapeo] ASC, [EmployeeID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Solicitudes_Vacaciones_Employee_Status]
    ON [dbo].[Solicitudes_Vacaciones]([EmployeeID] ASC, [Status] ASC)
    INCLUDE([VacationID], [ApprovedAt], [CalendarDays], [CreatedAt], [EndDate], [FechaDeteccionAnulacion], [RequestedAt], [RequiereAuditoria], [StartDate], [VacationTypeID], [WorkingDays]);


GO


GO
CREATE TABLE [dbo].[SyncBukLog] (
    [SyncBukLogID]     INT            IDENTITY (1, 1) NOT NULL,
    [ConnectionID]     INT            NULL,
    [StartedAt]        DATETIME2 (0)  NOT NULL,
    [FinishedAt]       DATETIME2 (0)  NULL,
    [Status]           VARCHAR (20)   NOT NULL,
    [EmployeesRead]    INT            NOT NULL,
    [EmployeesCreated] INT            NOT NULL,
    [EmployeesUpdated] INT            NOT NULL,
    [UsersCreated]     INT            NOT NULL,
    [MissingPending]   INT            NOT NULL,
    [Deactivated]      INT            NOT NULL,
    [PersonReconciled] INT            NOT NULL,
    [Alerts]           INT            NOT NULL,
    [Detail]           NVARCHAR (MAX) NULL,
    [BossUnresolved]   INT            NOT NULL,
    CONSTRAINT [PK_SyncBukLog] PRIMARY KEY CLUSTERED ([SyncBukLogID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_SyncBukLog_StartedAt]
    ON [dbo].[SyncBukLog]([StartedAt] DESC);


GO


GO
CREATE TABLE [dbo].[TrasladoActivos] (
    [TrasladoID]                     INT            IDENTITY (1, 1) NOT NULL,
    [ZohoRecordId]                   NVARCHAR (40)  NOT NULL,
    [Ticket]                         NVARCHAR (50)  NULL,
    [NroSolicitud]                   NVARCHAR (50)  NULL,
    [Correlativo]                    NVARCHAR (50)  NULL,
    [TipoSolicitud]                  NVARCHAR (100) NULL,
    [DetalleSolicitud]               NVARCHAR (MAX) NULL,
    [FechaHoraSolicitud]             DATETIME2 (7)  NULL,
    [FechaEstimadaAtencion]          DATE           NULL,
    [SolicitanteNombre]              NVARCHAR (200) NULL,
    [SolicitanteCorreo]              NVARCHAR (200) NULL,
    [TipoDocumento]                  NVARCHAR (10)  NULL,
    [NumeroDocumento]                NVARCHAR (20)  NULL,
    [NombreCompleto]                 NVARCHAR (200) NULL,
    [Campania]                       NVARCHAR (150) NULL,
    [UnidadNegocio]                  NVARCHAR (150) NULL,
    [Telefono]                       NVARCHAR (30)  NULL,
    [ContactoEmergencia]             NVARCHAR (30)  NULL,
    [Distrito]                       NVARCHAR (100) NULL,
    [Direccion]                      NVARCHAR (300) NULL,
    [Referencias]                    NVARCHAR (500) NULL,
    [EstadoGeneral]                  NVARCHAR (60)  NOT NULL,
    [EstadoFecha]                    DATETIME2 (7)  NULL,
    [ZohoModifiedTime]               DATETIME2 (7)  NULL,
    [CesadoID]                       INT            NULL,
    [CreadoEl]                       DATETIME2 (7)  NOT NULL,
    [ActualizadoEl]                  DATETIME2 (7)  NULL,
    [UltimaConsultaZohoEl]           DATETIME2 (7)  NULL,
    [UltimaConsultaOk]               BIT            NULL,
    [SubtipoSolicitud]               NVARCHAR (30)  NULL,
    [TipoSolicitudSede]              NVARCHAR (80)  NULL,
    [EstadoRevision]                 NVARCHAR (40)  NULL,
    [EstadoTI]                       NVARCHAR (40)  NULL,
    [ConfirmacionTI]                 NVARCHAR (10)  NULL,
    [CasoResuelto]                   NVARCHAR (10)  NULL,
    [MotivoCambio]                   NVARCHAR (150) NULL,
    [MotivoDesestimiento]            NVARCHAR (300) NULL,
    [SedeAsignacion]                 NVARCHAR (50)  NULL,
    [ParaSerAsignadoEn]              NVARCHAR (20)  NULL,
    [CondicionActivo]                NVARCHAR (20)  NULL,
    [EquipoAEntregarORecoger]        NVARCHAR (500) NULL,
    [OrigenTraslado]                 NVARCHAR (150) NULL,
    [DestinoTraslado]                NVARCHAR (150) NULL,
    [BienATrasladar]                 NVARCHAR (150) NULL,
    [Cantidad]                       INT            NULL,
    [ZohoKardexRecordId]             NVARCHAR (40)  NULL,
    [ZohoKardexID]                   INT            NULL,
    [ZohoNumeroSolicitudRecordId]    NVARCHAR (40)  NULL,
    [ZohoControlActivoRecordId]      NVARCHAR (40)  NULL,
    [FechaHoraAtencion]              DATETIME2 (7)  NULL,
    [FechaHoraDesestimiento]         DATETIME2 (7)  NULL,
    [FechaRechazo]                   DATETIME2 (7)  NULL,
    [FechaCargosATI]                 DATETIME2 (7)  NULL,
    [FechaCargosAFinanzas]           DATETIME2 (7)  NULL,
    [FechaLiberacionFinanzas]        DATE           NULL,
    [FechaCese]                      DATE           NULL,
    [FechaIngreso]                   DATE           NULL,
    [FechaReporteRemuneraciones]     DATE           NULL,
    [FechaEnvioMacroRemuneraciones]  DATE           NULL,
    [FechaPagoLiquidacion]           DATE           NULL,
    [FechaVerificacionInventario]    DATETIME2 (7)  NULL,
    [FechaInicialVerificacionKardex] DATETIME2 (7)  NULL,
    [VerificacionInicialKardex]      BIT            NULL,
    [VerificacionInventario]         BIT            NULL,
    [CoordinacionColaborador]        BIT            NULL,
    [ZohoLastActivityTime]           DATETIME2 (7)  NULL,
    [HashOrigen]                     CHAR (64)      NULL,
    PRIMARY KEY CLUSTERED ([TrasladoID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_TrasladoActivos_Cesado]
    ON [dbo].[TrasladoActivos]([CesadoID] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_TrasladoActivos_Zoho]
    ON [dbo].[TrasladoActivos]([ZohoRecordId] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_TrasladoActivos_Doc]
    ON [dbo].[TrasladoActivos]([TipoDocumento] ASC, [NumeroDocumento] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_TrasladoActivos_Kardex]
    ON [dbo].[TrasladoActivos]([ZohoKardexID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_TrasladoActivos_Solicitud]
    ON [dbo].[TrasladoActivos]([FechaHoraSolicitud] DESC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_TrasladoActivos_Estado]
    ON [dbo].[TrasladoActivos]([EstadoGeneral] ASC, [EstadoFecha] DESC);


GO


GO
CREATE TABLE [dbo].[TrasladoActivosHistorial] (
    [HistorialID]    BIGINT         IDENTITY (1, 1) NOT NULL,
    [TrasladoID]     INT            NOT NULL,
    [Estado]         NVARCHAR (60)  NOT NULL,
    [FechaEstado]    DATETIME2 (7)  NOT NULL,
    [OrigenFecha]    NVARCHAR (15)  NOT NULL,
    [MensajePublico] NVARCHAR (300) NULL,
    [EsPublico]      BIT            NOT NULL,
    [MensajeEditado] BIT            NOT NULL,
    [DetectadoEl]    DATETIME2 (7)  NOT NULL,
    PRIMARY KEY CLUSTERED ([HistorialID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_TrasladoHist]
    ON [dbo].[TrasladoActivosHistorial]([TrasladoID] ASC, [Estado] ASC, [FechaEstado] ASC);


GO


GO
CREATE TABLE [dbo].[UserPortals] (
    [UserID]     INT      NOT NULL,
    [PortalID]   INT      NOT NULL,
    [AssignedAt] DATETIME NOT NULL,
    CONSTRAINT [PK_UserPortals] PRIMARY KEY CLUSTERED ([UserID] ASC, [PortalID] ASC)
);


GO


GO
CREATE TABLE [dbo].[Usuarios] (
    [UserID]               INT            IDENTITY (1, 1) NOT NULL,
    [EmployeeID]           INT            NULL,
    [IsActive]             BIT            NULL,
    [CreatedAt]            DATETIME       NULL,
    [UpdatedAt]            DATETIME       NULL,
    [EmailCorporativo]     NVARCHAR (150) NULL,
    [ExternalProvider]     VARCHAR (50)   NULL,
    [ExternalSubject]      VARCHAR (200)  NULL,
    [AuthenticationSource] VARCHAR (20)   NOT NULL,
    [CanImpersonate]       BIT            NOT NULL,
    PRIMARY KEY CLUSTERED ([UserID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Usuarios_IdentidadExterna]
    ON [dbo].[Usuarios]([ExternalProvider] ASC, [ExternalSubject] ASC) WHERE ([ExternalProvider] IS NOT NULL AND [ExternalSubject] IS NOT NULL);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Usuarios_EmailCorporativo]
    ON [dbo].[Usuarios]([EmailCorporativo] ASC) WHERE ([EmailCorporativo] IS NOT NULL);


GO


GO
CREATE TABLE [dbo].[Usuarios_Roles] (
    [UserID]     INT      NOT NULL,
    [RoleID]     INT      NOT NULL,
    [AssignedAt] DATETIME NULL,
    PRIMARY KEY CLUSTERED ([UserID] ASC, [RoleID] ASC)
);


GO


GO
CREATE TABLE [dbo].[Vacaciones_Alertas] (
    [AlertID]                     INT             IDENTITY (1, 1) NOT NULL,
    [Periodo]                     DATE            NOT NULL,
    [Tipo]                        VARCHAR (20)    NOT NULL,
    [AprobadorEmployeeID]         INT             NOT NULL,
    [AprobadorEmail]              VARCHAR (150)   NULL,
    [AprobadorOriginalEmployeeID] INT             NULL,
    [AprobadorDesdeEl]            DATETIME2 (7)   NOT NULL,
    [ReasignadaEl]                DATETIME2 (7)   NULL,
    [GerenteEmployeeID]           INT             NULL,
    [Etapa]                       VARCHAR (20)    NOT NULL,
    [Estado]                      VARCHAR (20)    NOT NULL,
    [DiasRiesgoTotal]             DECIMAL (12, 4) NOT NULL,
    [DiasPlanificados]            DECIMAL (12, 4) NOT NULL,
    [DiasEjecutados]              DECIMAL (12, 4) NOT NULL,
    [DiasDevengoTotal]            DECIMAL (12, 4) NOT NULL,
    [FechaInicio]                 DATE            NOT NULL,
    [FechaVencePlan]              DATE            NULL,
    [FechaVenceEjecucion]         DATE            NULL,
    [CerradaEl]                   DATETIME2 (7)   NULL,
    [CreatedAt]                   DATETIME2 (7)   NOT NULL,
    [UpdatedAt]                   DATETIME2 (7)   NOT NULL,
    CONSTRAINT [PK_Vacaciones_Alertas] PRIMARY KEY CLUSTERED ([AlertID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Vacaciones_Alertas_Estado_Vencimiento]
    ON [dbo].[Vacaciones_Alertas]([Estado] ASC, [FechaVencePlan] ASC, [FechaVenceEjecucion] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Vacaciones_Alertas_Periodo_Tipo_Aprobador]
    ON [dbo].[Vacaciones_Alertas]([Periodo] ASC, [Tipo] ASC, [AprobadorEmployeeID] ASC);


GO


GO
CREATE TABLE [dbo].[Vacaciones_Alertas_Detalle] (
    [DetalleID]            INT             IDENTITY (1, 1) NOT NULL,
    [AlertID]              INT             NOT NULL,
    [EmployeeID]           INT             NOT NULL,
    [BossEmployeeIDActual] INT             NULL,
    [Clasificacion]        VARCHAR (20)    NULL,
    [DiasRiesgo]           DECIMAL (12, 4) NOT NULL,
    [DiasDevengo]          DECIMAL (12, 4) NOT NULL,
    [DiasPlanificados]     DECIMAL (12, 4) NOT NULL,
    [DiasEjecutados]       DECIMAL (12, 4) NOT NULL,
    [Estado]               VARCHAR (20)    NOT NULL,
    [CreatedAt]            DATETIME2 (7)   NOT NULL,
    [UpdatedAt]            DATETIME2 (7)   NOT NULL,
    CONSTRAINT [PK_Vacaciones_Alertas_Detalle] PRIMARY KEY CLUSTERED ([DetalleID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Vacaciones_Alertas_Detalle_Empleado]
    ON [dbo].[Vacaciones_Alertas_Detalle]([EmployeeID] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Vacaciones_Alertas_Detalle_Alerta_Empleado]
    ON [dbo].[Vacaciones_Alertas_Detalle]([AlertID] ASC, [EmployeeID] ASC);


GO


GO
CREATE TABLE [dbo].[Vacaciones_ApiBuk] (
    [ApiPeriodoID]         INT             IDENTITY (1, 1) NOT NULL,
    [EmployeeID]           INT             NOT NULL,
    [VacationDefinitionID] INT             NULL,
    [PeriodStartDate]      DATE            NOT NULL,
    [PeriodEndDate]        DATE            NULL,
    [EarnedDays]           DECIMAL (12, 4) NOT NULL,
    [IsProportional]       BIT             NOT NULL,
    [EarnedAt]             DATE            NULL,
    [Compensated]          BIT             NOT NULL,
    [ExpirationDate]       DATE            NULL,
    [SincronizadoEl]       DATETIME2 (7)   NOT NULL,
    CONSTRAINT [PK_Vacaciones_ApiBuk] PRIMARY KEY CLUSTERED ([ApiPeriodoID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_ApiBuk_EmployeeID]
    ON [dbo].[Vacaciones_ApiBuk]([EmployeeID] ASC, [PeriodStartDate] ASC);


GO


GO
CREATE TABLE [dbo].[Vacaciones_Cierres] (
    [CierreID]            INT             IDENTITY (1, 1) NOT NULL,
    [EmployeeID]          INT             NOT NULL,
    [EmpleadoPeriodoID]   INT             NULL,
    [VinculoLaboralId]    NVARCHAR (80)   NULL,
    [EarningPeriodId]     NVARCHAR (40)   NULL,
    [Periodo]             NVARCHAR (20)   NULL,
    [FechaCorte]          DATE            NOT NULL,
    [DiasDevengados]      DECIMAL (12, 4) NOT NULL,
    [DiasGozados]         DECIMAL (12, 4) NOT NULL,
    [DerechosReconocidos] DECIMAL (12, 4) NOT NULL,
    [DiasCompensados]     DECIMAL (12, 4) NOT NULL,
    [SaldoCierre]         DECIMAL (12, 4) NOT NULL,
    [MovimientoID]        INT             NULL,
    [CerradoPor]          NVARCHAR (150)  NULL,
    [CerradoEl]           DATETIME2 (7)   NOT NULL,
    CONSTRAINT [PK_Vacaciones_Cierres] PRIMARY KEY CLUSTERED ([CierreID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Cierre_Empleado_Vinculo_Periodo]
    ON [dbo].[Vacaciones_Cierres]([EmployeeID] ASC, [VinculoLaboralId] ASC, [Periodo] ASC) WHERE ([VinculoLaboralId] IS NOT NULL AND [Periodo] IS NOT NULL);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Cierre_Empleado_Fecha]
    ON [dbo].[Vacaciones_Cierres]([EmployeeID] ASC, [FechaCorte] ASC);


GO


GO
CREATE TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] (
    [EvidenciaID]              BIGINT          IDENTITY (1, 1) NOT NULL,
    [EmployeeID]               INT             NOT NULL,
    [VinculoLaboralId]         NVARCHAR (80)   NOT NULL,
    [EarningPeriodId]          NVARCHAR (40)   NOT NULL,
    [IntegrationRunID]         INT             NULL,
    [ConsultadoEl]             DATETIME2 (7)   NOT NULL,
    [ResultadoConsulta]        NVARCHAR (30)   NOT NULL,
    [RespuestaCompleta]        BIT             NOT NULL,
    [EvidenciaNormalizadaJson] NVARCHAR (MAX)  NULL,
    [DiasEfectivosObservados]  DECIMAL (12, 4) NULL,
    [HuellaSha256]             CHAR (64)       NULL,
    [Evaluacion]               NVARCHAR (20)   NOT NULL,
    [Detalle]                  NVARCHAR (1000) NULL,
    [SeguimientoID]            BIGINT          NULL,
    CONSTRAINT [PK_Vacaciones_Consolidacion_Evidencia] PRIMARY KEY CLUSTERED ([EvidenciaID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_VacConsolidacionEvidencia_IntegrationRun]
    ON [dbo].[Vacaciones_Consolidacion_Evidencia]([IntegrationRunID] ASC) WHERE ([IntegrationRunID] IS NOT NULL);


GO


GO
CREATE NONCLUSTERED INDEX [IX_VacConsolidacionEvidencia_Periodo_Consultado]
    ON [dbo].[Vacaciones_Consolidacion_Evidencia]([EmployeeID] ASC, [VinculoLaboralId] ASC, [EarningPeriodId] ASC, [ConsultadoEl] ASC);


GO


GO
CREATE TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] (
    [SeguimientoID]             BIGINT        IDENTITY (1, 1) NOT NULL,
    [EmployeeID]                INT           NOT NULL,
    [VinculoLaboralId]          NVARCHAR (80) NOT NULL,
    [EarningPeriodId]           NVARCHAR (40) NOT NULL,
    [FechaAniversario]          DATE          NOT NULL,
    [Estado]                    NVARCHAR (30) NOT NULL,
    [UltimoIntentoEl]           DATETIME2 (7) NULL,
    [ProximaConsultaEl]         DATETIME2 (7) NULL,
    [NumeroIntentos]            INT           NOT NULL,
    [CierreID]                  INT           NULL,
    [ConsolidadoEl]             DATE          NULL,
    [ConvalidacionPrevistaEl]   DATE          NULL,
    [ConvalidadoEl]             DATE          NULL,
    [EvidenciaAceptadaID]       BIGINT        NULL,
    [UltimaEvidenciaEvaluadaID] BIGINT        NULL,
    [CreadoEl]                  DATETIME2 (7) NOT NULL,
    [ActualizadoEl]             DATETIME2 (7) NOT NULL,
    [VersionFila]               ROWVERSION    NOT NULL,
    CONSTRAINT [PK_Vacaciones_Consolidacion_Seguimiento] PRIMARY KEY CLUSTERED ([SeguimientoID] ASC)
);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_VacConsolidacionSeguimiento_Identidad]
    ON [dbo].[Vacaciones_Consolidacion_Seguimiento]([EmployeeID] ASC, [VinculoLaboralId] ASC, [EarningPeriodId] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_VacConsolidacionSeguimiento_ProximaConsulta]
    ON [dbo].[Vacaciones_Consolidacion_Seguimiento]([Estado] ASC, [ProximaConsultaEl] ASC)
    INCLUDE([EmployeeID], [VinculoLaboralId], [EarningPeriodId]);


GO


GO
CREATE TABLE [dbo].[Vacaciones_Definitions] (
    [DefinitionID]     INT            NOT NULL,
    [Code]             VARCHAR (100)  NOT NULL,
    [Name]             NVARCHAR (200) NOT NULL,
    [VacationTypeCode] VARCHAR (100)  NULL,
    [VacationTypeName] NVARCHAR (200) NULL,
    [LastSyncAt]       DATETIME2 (7)  NULL,
    PRIMARY KEY CLUSTERED ([DefinitionID] ASC)
);


GO


GO
CREATE TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion_Historial] (
    [AtribucionID]            BIGINT          NOT NULL,
    [EmployeeID]              INT             NOT NULL,
    [VinculoLaboralId]        NVARCHAR (80)   NOT NULL,
    [EarningPeriodId]         NVARCHAR (40)   NOT NULL,
    [OrigenTipo]              NVARCHAR (20)   NOT NULL,
    [OrigenID]                INT             NOT NULL,
    [Bloque]                  NVARCHAR (20)   NOT NULL,
    [Dias]                    DECIMAL (10, 4) NOT NULL,
    [Atribucion]              NVARCHAR (20)   NOT NULL,
    [EvidenciaJson]           NVARCHAR (MAX)  NULL,
    [CreadoEl]                DATETIME2 (0)   NOT NULL,
    [CreadoPorEmployeeID]     INT             NULL,
    [CreadoPorEmail]          NVARCHAR (150)  NULL,
    [ModificadoEl]            DATETIME2 (0)   NULL,
    [ModificadoPorEmployeeID] INT             NULL,
    [ModificadoPorEmail]      NVARCHAR (150)  NULL,
    [RowVersion]              ROWVERSION      NOT NULL,
    [SysStartTime]            DATETIME2 (7)   NOT NULL,
    [SysEndTime]              DATETIME2 (7)   NOT NULL
);


GO


GO
CREATE CLUSTERED INDEX [ix_Vacaciones_Fraccionamiento_Atribucion_Historial]
    ON [dbo].[Vacaciones_Fraccionamiento_Atribucion_Historial]([SysEndTime] ASC, [SysStartTime] ASC) WITH (DATA_COMPRESSION = PAGE);


GO


GO
CREATE TABLE [dbo].[Vacaciones_Fraccionamiento_Politica_Historial] (
    [EmployeeID]              INT             NOT NULL,
    [VinculoLaboralId]        NVARCHAR (80)   NOT NULL,
    [EarningPeriodId]         NVARCHAR (40)   NOT NULL,
    [Politica]                NVARCHAR (30)   NOT NULL,
    [PoliticaVersion]         NVARCHAR (20)   NOT NULL,
    [DerechoEspecial]         DECIMAL (10, 4) NULL,
    [AdoptadaEl]              DATETIME2 (0)   NOT NULL,
    [Motivo]                  NVARCHAR (500)  NOT NULL,
    [Origen]                  NVARCHAR (30)   NOT NULL,
    [ResponsableEmployeeID]   INT             NULL,
    [ResponsableEmail]        NVARCHAR (150)  NULL,
    [CreadoEl]                DATETIME2 (0)   NOT NULL,
    [ModificadoEl]            DATETIME2 (0)   NULL,
    [ModificadoPorEmployeeID] INT             NULL,
    [ModificadoPorEmail]      NVARCHAR (150)  NULL,
    [RowVersion]              ROWVERSION      NOT NULL,
    [SysStartTime]            DATETIME2 (7)   NOT NULL,
    [SysEndTime]              DATETIME2 (7)   NOT NULL
);


GO


GO
CREATE CLUSTERED INDEX [ix_Vacaciones_Fraccionamiento_Politica_Historial]
    ON [dbo].[Vacaciones_Fraccionamiento_Politica_Historial]([SysEndTime] ASC, [SysStartTime] ASC) WITH (DATA_COMPRESSION = PAGE);


GO


GO
CREATE TABLE [dbo].[Vacaciones_LedgerFinal] (
    [LedgerID]          INT             IDENTITY (1, 1) NOT NULL,
    [EmployeeID]        INT             NOT NULL,
    [Periodo]           NVARCHAR (20)   NOT NULL,
    [InicioPeriodo]     DATE            NULL,
    [FinPeriodo]        DATE            NULL,
    [MaximoGoce]        DATE            NULL,
    [Tipo]              VARCHAR (30)    NOT NULL,
    [Ganadas]           DECIMAL (12, 4) NOT NULL,
    [Tomadas]           DECIMAL (12, 4) NOT NULL,
    [Compensadas]       DECIMAL (12, 4) NOT NULL,
    [Adelantadas]       DECIMAL (12, 4) NOT NULL,
    [Vencidas]          DECIMAL (12, 4) NOT NULL,
    [Truncas]           DECIMAL (12, 4) NOT NULL,
    [Acumuladas]        DECIMAL (12, 4) NOT NULL,
    [SaldoPendiente]    DECIMAL (12, 4) NOT NULL,
    [CalculadoEl]       DATETIME2 (7)   NOT NULL,
    [EsVigente]         BIT             NOT NULL,
    [VinculoLaboralId]  NVARCHAR (80)   NULL,
    [EarningPeriodId]   NVARCHAR (40)   NULL,
    [OpeningRunId]      INT             NULL,
    [ReservasAprobadas] DECIMAL (12, 4) NOT NULL,
    [Suspense]          DECIMAL (12, 4) NOT NULL,
    [Confianza]         VARCHAR (10)    NULL,
    CONSTRAINT [PK_Vacaciones_LedgerFinal] PRIMARY KEY CLUSTERED ([LedgerID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Ledger_EmployeeID]
    ON [dbo].[Vacaciones_LedgerFinal]([EmployeeID] ASC, [Periodo] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Ledger_EsVigente]
    ON [dbo].[Vacaciones_LedgerFinal]([EsVigente] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Ledger_OpeningRun]
    ON [dbo].[Vacaciones_LedgerFinal]([OpeningRunId] ASC, [EsVigente] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Ledger_Vinculo_Periodo]
    ON [dbo].[Vacaciones_LedgerFinal]([VinculoLaboralId] ASC, [Periodo] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Ledger_Empleado_Periodo_Tipo]
    ON [dbo].[Vacaciones_LedgerFinal]([EmployeeID] ASC, [Periodo] ASC, [Tipo] ASC) WHERE ([EsVigente]=(1));


GO


GO
CREATE TABLE [dbo].[Vacaciones_Movimientos] (
    [MovimientoID]         INT             IDENTITY (1, 1) NOT NULL,
    [EmployeeID]           INT             NOT NULL,
    [TipoMovimiento]       VARCHAR (20)    NOT NULL,
    [Bolsa]                VARCHAR (30)    NULL,
    [Periodo]              NVARCHAR (20)   NULL,
    [Fecha]                DATE            NOT NULL,
    [Dias]                 DECIMAL (12, 4) NOT NULL,
    [ReferenciaTipo]       VARCHAR (20)    NULL,
    [ReferenciaID]         INT             NULL,
    [Motivo]               NVARCHAR (500)  NULL,
    [Estado]               VARCHAR (15)    NOT NULL,
    [CreadoPor]            NVARCHAR (150)  NULL,
    [CreadoEl]             DATETIME2 (7)   NOT NULL,
    [AnuladoPor]           NVARCHAR (150)  NULL,
    [AnuladoEl]            DATETIME2 (7)   NULL,
    [MotivoAnulacion]      NVARCHAR (500)  NULL,
    [EsAcumulada]          BIT             NOT NULL,
    [MovimientoAnteriorID] INT             NULL,
    [VinculoLaboralId]     NVARCHAR (80)   NULL,
    [EarningPeriodId]      NVARCHAR (40)   NULL,
    [PostingKey]           NVARCHAR (200)  NULL,
    [ReversalOfMovementId] INT             NULL,
    [SourceSystem]         VARCHAR (30)    NULL,
    [SourceRecordKey]      NVARCHAR (200)  NULL,
    [SourceHash]           VARCHAR (64)    NULL,
    [OpeningRunId]         INT             NULL,
    [Confianza]            VARCHAR (10)    NULL,
    [EstadoRevision]       VARCHAR (30)    NULL,
    CONSTRAINT [PK_Vacaciones_Movimientos] PRIMARY KEY CLUSTERED ([MovimientoID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Mov_OpeningRun]
    ON [dbo].[Vacaciones_Movimientos]([OpeningRunId] ASC, [Estado] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Mov_PostingKey]
    ON [dbo].[Vacaciones_Movimientos]([PostingKey] ASC) WHERE ([PostingKey] IS NOT NULL AND [Estado]='Vigente');


GO


GO
CREATE NONCLUSTERED INDEX [IX_Mov_Referencia]
    ON [dbo].[Vacaciones_Movimientos]([ReferenciaTipo] ASC, [ReferenciaID] ASC, [TipoMovimiento] ASC, [Bolsa] ASC, [Periodo] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Mov_MovimientoAnterior]
    ON [dbo].[Vacaciones_Movimientos]([MovimientoAnteriorID] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Mov_Idempotencia_Legacy]
    ON [dbo].[Vacaciones_Movimientos]([ReferenciaTipo] ASC, [ReferenciaID] ASC, [TipoMovimiento] ASC, [Bolsa] ASC, [Periodo] ASC) WHERE ([ReferenciaID] IS NOT NULL AND [Estado]='Vigente' AND [PostingKey] IS NULL AND [ReversalOfMovementId] IS NULL);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Mov_Empleado_Fecha]
    ON [dbo].[Vacaciones_Movimientos]([EmployeeID] ASC, [Fecha] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Mov_Empleado_Bolsa_Periodo]
    ON [dbo].[Vacaciones_Movimientos]([EmployeeID] ASC, [Bolsa] ASC, [Periodo] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Mov_Vinculo_Periodo_Bolsa]
    ON [dbo].[Vacaciones_Movimientos]([VinculoLaboralId] ASC, [Periodo] ASC, [Bolsa] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Mov_Source]
    ON [dbo].[Vacaciones_Movimientos]([SourceSystem] ASC, [SourceRecordKey] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Mov_Reverso]
    ON [dbo].[Vacaciones_Movimientos]([ReversalOfMovementId] ASC) WHERE ([ReversalOfMovementId] IS NOT NULL AND [Estado]='Vigente');


GO


GO
CREATE TABLE [dbo].[Vacaciones_Notificaciones] (
    [NotificacionID]    INT             IDENTITY (1, 1) NOT NULL,
    [AlertID]           INT             NOT NULL,
    [TipoEvento]        VARCHAR (30)    NOT NULL,
    [Destinatario]      VARCHAR (150)   NOT NULL,
    [CC]                VARCHAR (500)   NULL,
    [Asunto]            NVARCHAR (250)  NOT NULL,
    [CuerpoHtml]        NVARCHAR (MAX)  NOT NULL,
    [Estado]            VARCHAR (20)    NOT NULL,
    [ProgramadaEl]      DATETIME2 (7)   NOT NULL,
    [EnviadaEl]         DATETIME2 (7)   NULL,
    [Intentos]          INT             NOT NULL,
    [ProximoIntentoEl]  DATETIME2 (7)   NULL,
    [Error]             NVARCHAR (1000) NULL,
    [ClaveIdempotencia] VARCHAR (200)   NOT NULL,
    [CreatedAt]         DATETIME2 (7)   NOT NULL,
    CONSTRAINT [PK_Vacaciones_Notificaciones] PRIMARY KEY CLUSTERED ([NotificacionID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Vacaciones_Notificaciones_Alerta]
    ON [dbo].[Vacaciones_Notificaciones]([AlertID] ASC, [CreatedAt] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_Vacaciones_Notificaciones_Outbox]
    ON [dbo].[Vacaciones_Notificaciones]([Estado] ASC, [ProgramadaEl] ASC, [ProximoIntentoEl] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_Vacaciones_Notificaciones_Idempotencia]
    ON [dbo].[Vacaciones_Notificaciones]([ClaveIdempotencia] ASC);


GO


GO
CREATE TABLE [dbo].[ZohoKardex] (
    [ZohoKardexID]               INT             IDENTITY (1, 1) NOT NULL,
    [ZohoRecordId]               NVARCHAR (40)   NOT NULL,
    [DocumentType]               NVARCHAR (10)   NULL,
    [DocumentNumber]             NVARCHAR (20)   NOT NULL,
    [EmployeeID]                 INT             NULL,
    [NombreCompleto]             NVARCHAR (200)  NULL,
    [EstatusTrabajador]          NVARCHAR (40)   NULL,
    [EstatusAtencion]            NVARCHAR (40)   NULL,
    [EstatusGeneralTrabajador]   NVARCHAR (20)   NULL,
    [ValidacionFinanzas]         NVARCHAR (30)   NULL,
    [AsignadoEn]                 NVARCHAR (30)   NULL,
    [AsignadoEnSede]             BIT             NULL,
    [AsignadoEnDomicilio]        BIT             NULL,
    [Sede]                       NVARCHAR (50)   NULL,
    [Linea]                      NVARCHAR (50)   NULL,
    [Departamento]               NVARCHAR (100)  NULL,
    [DetalleSolicitud]           NVARCHAR (80)   NULL,
    [EstadoTI]                   NVARCHAR (40)   NULL,
    [FechaIngreso]               DATE            NULL,
    [FechaCese]                  DATE            NULL,
    [FechaLiberacionLiquidacion] DATE            NULL,
    [FechaRecepcionDocumento]    DATETIME2 (7)   NULL,
    [FechaRegistro]              DATETIME2 (7)   NULL,
    [FechaNuevaSolicitud]        DATETIME2 (7)   NULL,
    [Correlativo]                NVARCHAR (50)   NULL,
    [SolicitudReferencia]        NVARCHAR (50)   NULL,
    [ValorActivoSoles]           DECIMAL (18, 2) NULL,
    [ZohoLastActivityTime]       DATETIME2 (7)   NULL,
    [UltimaConsultaZohoEl]       DATETIME2 (7)   NULL,
    [UltimaConsultaOk]           BIT             NULL,
    [HashOrigen]                 CHAR (64)       NULL,
    [CreadoEl]                   DATETIME2 (7)   NOT NULL,
    [ActualizadoEl]              DATETIME2 (7)   NULL,
    CONSTRAINT [PK_ZohoKardex] PRIMARY KEY CLUSTERED ([ZohoKardexID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_ZohoKardex_Fechas]
    ON [dbo].[ZohoKardex]([FechaCese] ASC, [FechaIngreso] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_ZohoKardex_Record]
    ON [dbo].[ZohoKardex]([ZohoRecordId] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_ZohoKardex_Empleado]
    ON [dbo].[ZohoKardex]([EmployeeID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_ZohoKardex_Documento]
    ON [dbo].[ZohoKardex]([DocumentType] ASC, [DocumentNumber] ASC);


GO


GO
CREATE TABLE [dbo].[ZohoKardexDetalle] (
    [ZohoKardexDetalleID] BIGINT         IDENTITY (1, 1) NOT NULL,
    [ZohoKardexID]        INT            NOT NULL,
    [ZohoDetalleRecordId] NVARCHAR (40)  NOT NULL,
    [TipoActivo]          NVARCHAR (40)  NOT NULL,
    [IdentificadorActivo] NVARCHAR (100) NULL,
    [NumeroSerie]         NVARCHAR (50)  NULL,
    [EstatusActivo]       NVARCHAR (30)  NOT NULL,
    [FechaAsignacion]     DATE           NULL,
    [FechaDesasignacion]  DATE           NULL,
    [AsignacionEn]        NVARCHAR (30)  NULL,
    [Observaciones]       NVARCHAR (500) NULL,
    [CreatedTime]         DATETIME2 (7)  NULL,
    [ModifiedTime]        DATETIME2 (7)  NULL,
    [HashOrigen]          CHAR (64)      NULL,
    [CreadoEl]            DATETIME2 (7)  NOT NULL,
    [ActualizadoEl]       DATETIME2 (7)  NULL,
    CONSTRAINT [PK_ZohoKardexDetalle] PRIMARY KEY CLUSTERED ([ZohoKardexDetalleID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_ZohoKardexDetalle_Estado]
    ON [dbo].[ZohoKardexDetalle]([EstatusActivo] ASC, [FechaDesasignacion] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_ZohoKardexDetalle_Identificador]
    ON [dbo].[ZohoKardexDetalle]([IdentificadorActivo] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_ZohoKardexDetalle_Fechas]
    ON [dbo].[ZohoKardexDetalle]([FechaAsignacion] ASC, [FechaDesasignacion] ASC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_ZohoKardexDetalle_Record]
    ON [dbo].[ZohoKardexDetalle]([ZohoKardexID] ASC, [ZohoDetalleRecordId] ASC);


GO


GO
CREATE TABLE [dbo].[ZohoKardexHistorial] (
    [ZohoKardexHistorialID] BIGINT         IDENTITY (1, 1) NOT NULL,
    [ZohoKardexID]          INT            NOT NULL,
    [ZohoKardexDetalleID]   BIGINT         NULL,
    [EventoClave]           CHAR (64)      NOT NULL,
    [TipoEvento]            NVARCHAR (30)  NOT NULL,
    [Campo]                 NVARCHAR (80)  NULL,
    [ValorAnterior]         NVARCHAR (400) NULL,
    [ValorNuevo]            NVARCHAR (400) NULL,
    [FechaEvento]           DATETIME2 (7)  NOT NULL,
    [OrigenFecha]           NVARCHAR (15)  NOT NULL,
    [MensajePublico]        NVARCHAR (400) NULL,
    [EsPublico]             BIT            NOT NULL,
    [MensajeEditado]        BIT            NOT NULL,
    [DetectadoEl]           DATETIME2 (7)  NOT NULL,
    CONSTRAINT [PK_ZohoKardexHistorial] PRIMARY KEY CLUSTERED ([ZohoKardexHistorialID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_ZohoKardexHistorial_Publico]
    ON [dbo].[ZohoKardexHistorial]([EsPublico] ASC, [FechaEvento] DESC);


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_ZohoKardexHistorial_Evento]
    ON [dbo].[ZohoKardexHistorial]([EventoClave] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_ZohoKardexHistorial_Detalle]
    ON [dbo].[ZohoKardexHistorial]([ZohoKardexDetalleID] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_ZohoKardexHistorial_Kardex_Fecha]
    ON [dbo].[ZohoKardexHistorial]([ZohoKardexID] ASC, [FechaEvento] DESC);


GO


GO
CREATE TABLE [dbo].[ZohoSyncEstado] (
    [Modulo]             NVARCHAR (80)   NOT NULL,
    [UltimoModifiedTime] DATETIME2 (7)   NULL,
    [UltimaCorridaOkEl]  DATETIME2 (7)   NULL,
    [SyncCompletoEl]     DATETIME2 (7)   NULL,
    [CursorCampo]        NVARCHAR (40)   NULL,
    [CursorValor]        DATETIME2 (7)   NULL,
    [UltimoError]        NVARCHAR (1000) NULL,
    PRIMARY KEY CLUSTERED ([Modulo] ASC)
);


GO


GO
CREATE TABLE [dbo].[ZohoSyncLog] (
    [SyncID]            BIGINT          IDENTITY (1, 1) NOT NULL,
    [IntegrationRunID]  INT             NULL,
    [Modulo]            NVARCHAR (80)   NOT NULL,
    [Modo]              NVARCHAR (15)   NOT NULL,
    [IniciadoEl]        DATETIME2 (7)   NOT NULL,
    [FinalizadoEl]      DATETIME2 (7)   NULL,
    [DesdeModifiedTime] DATETIME2 (7)   NULL,
    [HastaModifiedTime] DATETIME2 (7)   NULL,
    [Leidos]            INT             NOT NULL,
    [Insertados]        INT             NOT NULL,
    [Actualizados]      INT             NOT NULL,
    [Omitidos]          INT             NOT NULL,
    [Exito]             BIT             NOT NULL,
    [Error]             NVARCHAR (1000) NULL,
    [Detalle]           NVARCHAR (MAX)  NULL,
    [Documento]         NVARCHAR (20)   NULL,
    [CursorCampo]       NVARCHAR (40)   NULL,
    PRIMARY KEY CLUSTERED ([SyncID] ASC)
);


GO


GO
CREATE NONCLUSTERED INDEX [IX_ZohoSyncLog_Modulo_Documento]
    ON [dbo].[ZohoSyncLog]([Modulo] ASC, [Documento] ASC, [IniciadoEl] DESC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_ZohoSyncLog_Modulo]
    ON [dbo].[ZohoSyncLog]([Modulo] ASC, [IniciadoEl] DESC);


GO


GO
CREATE TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] (
    [AtribucionID]            BIGINT                                             IDENTITY (1, 1) NOT NULL,
    [EmployeeID]              INT                                                NOT NULL,
    [VinculoLaboralId]        NVARCHAR (80)                                      NOT NULL,
    [EarningPeriodId]         NVARCHAR (40)                                      NOT NULL,
    [OrigenTipo]              NVARCHAR (20)                                      NOT NULL,
    [OrigenID]                INT                                                NOT NULL,
    [Bloque]                  NVARCHAR (20)                                      NOT NULL,
    [Dias]                    DECIMAL (10, 4)                                    NOT NULL,
    [Atribucion]              NVARCHAR (20)                                      NOT NULL,
    [EvidenciaJson]           NVARCHAR (MAX)                                     NULL,
    [CreadoEl]                DATETIME2 (0)                                      NOT NULL,
    [CreadoPorEmployeeID]     INT                                                NULL,
    [CreadoPorEmail]          NVARCHAR (150)                                     NULL,
    [ModificadoEl]            DATETIME2 (0)                                      NULL,
    [ModificadoPorEmployeeID] INT                                                NULL,
    [ModificadoPorEmail]      NVARCHAR (150)                                     NULL,
    [RowVersion]              ROWVERSION                                         NOT NULL,
    [SysStartTime]            DATETIME2 (7) GENERATED ALWAYS AS ROW START HIDDEN NOT NULL,
    [SysEndTime]              DATETIME2 (7) GENERATED ALWAYS AS ROW END HIDDEN   NOT NULL,
    CONSTRAINT [PK_VacFraccAtribucion] PRIMARY KEY CLUSTERED ([AtribucionID] ASC),
    PERIOD FOR SYSTEM_TIME ([SysStartTime], [SysEndTime])
)
WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE=[dbo].[Vacaciones_Fraccionamiento_Atribucion_Historial], DATA_CONSISTENCY_CHECK=ON));


GO


GO
CREATE UNIQUE NONCLUSTERED INDEX [UX_VacFraccAtribucion_OrigenBloque]
    ON [dbo].[Vacaciones_Fraccionamiento_Atribucion]([EmployeeID] ASC, [VinculoLaboralId] ASC, [EarningPeriodId] ASC, [OrigenTipo] ASC, [OrigenID] ASC, [Bloque] ASC);


GO


GO
CREATE NONCLUSTERED INDEX [IX_VacFraccAtribucion_Periodo]
    ON [dbo].[Vacaciones_Fraccionamiento_Atribucion]([EmployeeID] ASC, [VinculoLaboralId] ASC, [EarningPeriodId] ASC, [Atribucion] ASC);


GO


GO
CREATE TABLE [dbo].[Vacaciones_Fraccionamiento_Politica] (
    [EmployeeID]              INT                                                NOT NULL,
    [VinculoLaboralId]        NVARCHAR (80)                                      NOT NULL,
    [EarningPeriodId]         NVARCHAR (40)                                      NOT NULL,
    [Politica]                NVARCHAR (30)                                      NOT NULL,
    [PoliticaVersion]         NVARCHAR (20)                                      NOT NULL,
    [DerechoEspecial]         DECIMAL (10, 4)                                    NULL,
    [AdoptadaEl]              DATETIME2 (0)                                      NOT NULL,
    [Motivo]                  NVARCHAR (500)                                     NOT NULL,
    [Origen]                  NVARCHAR (30)                                      NOT NULL,
    [ResponsableEmployeeID]   INT                                                NULL,
    [ResponsableEmail]        NVARCHAR (150)                                     NULL,
    [CreadoEl]                DATETIME2 (0)                                      NOT NULL,
    [ModificadoEl]            DATETIME2 (0)                                      NULL,
    [ModificadoPorEmployeeID] INT                                                NULL,
    [ModificadoPorEmail]      NVARCHAR (150)                                     NULL,
    [RowVersion]              ROWVERSION                                         NOT NULL,
    [SysStartTime]            DATETIME2 (7) GENERATED ALWAYS AS ROW START HIDDEN NOT NULL,
    [SysEndTime]              DATETIME2 (7) GENERATED ALWAYS AS ROW END HIDDEN   NOT NULL,
    CONSTRAINT [PK_VacFraccPolitica] PRIMARY KEY CLUSTERED ([EmployeeID] ASC, [VinculoLaboralId] ASC, [EarningPeriodId] ASC),
    PERIOD FOR SYSTEM_TIME ([SysStartTime], [SysEndTime])
)
WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE=[dbo].[Vacaciones_Fraccionamiento_Politica_Historial], DATA_CONSISTENCY_CHECK=ON));


GO


GO
ALTER TABLE [dbo].[Acuerdos_Compra]
    ADD DEFAULT ('Aprobado') FOR [Estado];


GO


GO
ALTER TABLE [dbo].[Acuerdos_Compra]
    ADD DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[Acuerdos_Compra]
    ADD CONSTRAINT [DF_Compras_EsHistorico] DEFAULT ((0)) FOR [EsHistorico];


GO


GO
ALTER TABLE [dbo].[Acuerdos_Compra]
    ADD CONSTRAINT [DF_Compras_DocumentoFirmado] DEFAULT ((0)) FOR [DocumentoFirmado];


GO


GO
ALTER TABLE [dbo].[Acuerdos_Compra]
    ADD CONSTRAINT [DF_Compras_DocumentoSubidoBuk] DEFAULT ((0)) FOR [DocumentoSubidoBuk];


GO


GO
ALTER TABLE [dbo].[Areas]
    ADD DEFAULT (getdate()) FOR [UpdatedAt];


GO


GO
ALTER TABLE [dbo].[Areas]
    ADD DEFAULT (getdate()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[Cargos]
    ADD DEFAULT (getdate()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[Cargos]
    ADD DEFAULT (getdate()) FOR [UpdatedAt];


GO


GO
ALTER TABLE [dbo].[CesadoProceso]
    ADD CONSTRAINT [DF_CesadoProceso_CreadoEl] DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[CesadoProceso]
    ADD CONSTRAINT [DF_CesadoProceso_EstadoVerificacionBUK] DEFAULT (N'Sin verificar') FOR [EstadoVerificacionBUK];


GO


GO
ALTER TABLE [dbo].[CesadoProceso]
    ADD DEFAULT ((0)) FOR [TieneDescuentoEquipo];


GO


GO
ALTER TABLE [dbo].[CesadoProceso]
    ADD CONSTRAINT [DF_CesadoProceso_EstadoGeneral] DEFAULT (N'Abierto') FOR [EstadoGeneral];


GO


GO
ALTER TABLE [dbo].[CesadoProceso]
    ADD DEFAULT ((0)) FOR [EnviadoPorPlataforma];


GO


GO
ALTER TABLE [dbo].[CesadoProceso]
    ADD DEFAULT ((1)) FOR [SeguimientoActivo];


GO


GO
ALTER TABLE [dbo].[CesadoProceso]
    ADD CONSTRAINT [DF_CesadoProceso_EstadoVerificacionActivos] DEFAULT (N'Sin verificar') FOR [EstadoVerificacionActivos];


GO


GO
ALTER TABLE [dbo].[CesadoProceso]
    ADD DEFAULT ((0)) FOR [TieneActivoEmpresa];


GO


GO
ALTER TABLE [dbo].[CesadoProceso]
    ADD DEFAULT ('Auto') FOR [Origen];


GO


GO
ALTER TABLE [dbo].[CesadoProceso]
    ADD DEFAULT ((0)) FOR [MacrosEnviadasFinanzas];


GO


GO
ALTER TABLE [dbo].[CesadoProcesoActivos]
    ADD CONSTRAINT [DF_CesadoProcesoActivos_CreadoEl] DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[CesadoProcesoActivos]
    ADD CONSTRAINT [DF_CesadoProcesoActivos_EsPublico] DEFAULT ((0)) FOR [EsPublico];


GO


GO
ALTER TABLE [dbo].[CesadoProcesoHistorial]
    ADD CONSTRAINT [DF_CesadoProcesoHistorial_FechaEvento] DEFAULT (sysutcdatetime()) FOR [FechaEvento];


GO


GO
ALTER TABLE [dbo].[CesadoProcesoHistorial]
    ADD CONSTRAINT [DF_CesadoProcesoHistorial_EsPublico] DEFAULT ((0)) FOR [EsPublico];


GO


GO
ALTER TABLE [dbo].[Companies]
    ADD DEFAULT (getdate()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[Companies]
    ADD DEFAULT ((0)) FOR [IsActive];


GO


GO
ALTER TABLE [dbo].[Companies]
    ADD DEFAULT (getdate()) FOR [UpdatedAt];


GO


GO
ALTER TABLE [dbo].[Convenios_Acumulacion]
    ADD DEFAULT ('Activo') FOR [Estado];


GO


GO
ALTER TABLE [dbo].[Convenios_Acumulacion]
    ADD DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[Convenios_Acumulacion]
    ADD CONSTRAINT [DF_Convenios_EsHistorico] DEFAULT ((0)) FOR [EsHistorico];


GO


GO
ALTER TABLE [dbo].[Convenios_Acumulacion]
    ADD CONSTRAINT [DF_Convenios_DocumentoFirmado] DEFAULT ((0)) FOR [DocumentoFirmado];


GO


GO
ALTER TABLE [dbo].[Convenios_Acumulacion]
    ADD CONSTRAINT [DF_Convenios_DocumentoSubidoBuk] DEFAULT ((0)) FOR [DocumentoSubidoBuk];


GO


GO
ALTER TABLE [dbo].[EmpleadoPeriodos]
    ADD CONSTRAINT [DF_EmpleadoPeriodos_CreadoEl] DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[Empleados]
    ADD CONSTRAINT [DF_Empleados_MissingSyncs] DEFAULT ((0)) FOR [MissingSyncs];


GO


GO
ALTER TABLE [dbo].[Empleados]
    ADD DEFAULT (getdate()) FOR [LastSyncAt];


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Captura]
    ADD CONSTRAINT [DF_Indicadores_Captura_Indeterminado] DEFAULT ((0)) FOR [UniversoIndeterminado];


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Captura]
    ADD CONSTRAINT [DF_Indicadores_ObjetivoPlanificacion] DEFAULT ((100.00)) FOR [ObjetivoPlanificacion];


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Captura]
    ADD CONSTRAINT [DF_Indicadores_Captura_Evaluado] DEFAULT ((0)) FOR [UniversoEvaluado];


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Captura]
    ADD CONSTRAINT [DF_Indicadores_ObjetivoGoce] DEFAULT ((50.00)) FOR [ObjetivoGoce];


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Captura]
    ADD CONSTRAINT [DF_Indicadores_Captura_Excluido] DEFAULT ((0)) FOR [UniversoExcluidoJustificado];


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Captura]
    ADD CONSTRAINT [DF_Indicadores_ObjetivoRegistroBuk] DEFAULT ((95.00)) FOR [ObjetivoRegistroBuk];


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Captura]
    ADD CONSTRAINT [DF_Indicadores_Captura_Version] DEFAULT ((1)) FOR [CapturaVersion];


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Excepcion]
    ADD CONSTRAINT [DF_Indicadores_Excepcion_Version] DEFAULT ((1)) FOR [CapturaVersion];


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Excepcion]
    ADD CONSTRAINT [DF_Indicadores_Excepcion_Indeterminado] DEFAULT ((1)) FOR [DiasIndeterminados];


GO


GO
ALTER TABLE [dbo].[Indicadores_Objetivos]
    ADD CONSTRAINT [DF_Indicadores_Objetivos_CreadoEl] DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[Indicadores_PoliticaVencidos]
    ADD CONSTRAINT [DF_Indicadores_Politica_CreadoEl] DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_Planificados] DEFAULT ((0)) FOR [DiasPlanificados];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_DiasTruncosExcluidos] DEFAULT ((0)) FOR [DiasTruncosExcluidos];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_SinPlan] DEFAULT ((0)) FOR [DiasRegistradosSinPlan];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_Cortados] DEFAULT ((0)) FOR [DiasCortadosPorVencimiento];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_CubiertosVencidos] DEFAULT ((0)) FOR [DiasCubiertosVencidos];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_NecesariosPorVencer] DEFAULT ((0)) FOR [DiasNecesariosPorVencer];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_Snapshot_Version] DEFAULT ((1)) FOR [CapturaVersion];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_Origen] DEFAULT ('cron') FOR [OrigenCalculo];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_Solicitudes] DEFAULT ((0)) FOR [SolicitudesRegistradas];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_SaldoDevengo] DEFAULT ((0)) FOR [DiasSaldoDevengo];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_NecesidadDevengo] DEFAULT ((0)) FOR [DiasNecesariosDevengo];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_Actualizado] DEFAULT (sysutcdatetime()) FOR [ActualizadoEn];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_CicloHito] DEFAULT ('operativo') FOR [CicloHito];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_PlanesPendientes] DEFAULT ((0)) FOR [PlanesPendientes];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_RegTotal] DEFAULT ((0)) FOR [DiasRegistradosTotal];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_GoceNormal] DEFAULT ((0)) FOR [EsGoceNormal];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_DiasExcluidosPolitica] DEFAULT ((0)) FOR [DiasExcluidosPolitica];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_SinVenc] DEFAULT ((0)) FOR [DiasSinVencimiento];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_Necesarios] DEFAULT ((0)) FOR [DiasNecesarios];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_PlanesTotal] DEFAULT ((0)) FOR [PlanesTotal];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_PlanTotal] DEFAULT ((0)) FOR [DiasPlanificadosTotal];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_VersionCalculo] DEFAULT ((1)) FOR [VersionCalculo];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_NecesariosOperativoCarry] DEFAULT ((0)) FOR [DiasNecesariosOperativoCarry];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_Snapshot_Provisional] DEFAULT ((0)) FOR [EsProvisional];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_PlanesExactos] DEFAULT ((0)) FOR [PlanesExactos];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_NecesariosTransicion] DEFAULT ((0)) FOR [DiasNecesariosTransicion];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_Ejecutados] DEFAULT ((0)) FOR [DiasEjecutados];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_PlanesParciales] DEFAULT ((0)) FOR [PlanesParciales];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_SaldoRiesgo] DEFAULT ((0)) FOR [DiasSaldoRiesgo];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_NecesariosVencidos] DEFAULT ((0)) FOR [DiasNecesariosVencidos];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_EjeTotal] DEFAULT ((0)) FOR [DiasEjecutadosTotal];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_Registrados] DEFAULT ((0)) FOR [DiasRegistrados];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_Saldo] DEFAULT ((0)) FOR [SaldoDisponible];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Indicadores_CubiertosPorVencer] DEFAULT ((0)) FOR [DiasCubiertosPorVencer];


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual]
    ADD CONSTRAINT [DF_Ind_Cerrado] DEFAULT ((0)) FOR [Cerrado];


GO


GO
ALTER TABLE [dbo].[IntegrationConnections]
    ADD CONSTRAINT [DF_IntegrationConnections_AuthType] DEFAULT ('ApiKeyHeader') FOR [AuthType];


GO


GO
ALTER TABLE [dbo].[IntegrationConnections]
    ADD DEFAULT ((1)) FOR [IsEnabled];


GO


GO
ALTER TABLE [dbo].[IntegrationConnections]
    ADD DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[IntegrationEndpoints]
    ADD CONSTRAINT [DF_IntegrationEndpoints_Category] DEFAULT (N'ExternalIntegration') FOR [Category];


GO


GO
ALTER TABLE [dbo].[IntegrationEndpoints]
    ADD CONSTRAINT [DF_IntegrationEndpoints_RecoveryPolicy] DEFAULT (N'Latest') FOR [RecoveryPolicy];


GO


GO
ALTER TABLE [dbo].[IntegrationEndpoints]
    ADD DEFAULT ((1)) FOR [IsEnabled];


GO


GO
ALTER TABLE [dbo].[IntegrationEndpoints]
    ADD DEFAULT ((100)) FOR [PageSize];


GO


GO
ALTER TABLE [dbo].[IntegrationEndpoints]
    ADD CONSTRAINT [DF_IntegrationEndpoints_DisplayOrder] DEFAULT ((100)) FOR [DisplayOrder];


GO


GO
ALTER TABLE [dbo].[IntegrationEndpoints]
    ADD DEFAULT ('America/Lima') FOR [TimeZoneId];


GO


GO
ALTER TABLE [dbo].[IntegrationEndpoints]
    ADD CONSTRAINT [DF_IntegrationEndpoints_AutoRunEnabled] DEFAULT ((1)) FOR [AutoRunEnabled];


GO


GO
ALTER TABLE [dbo].[IntegrationEndpoints]
    ADD DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[IntegrationEndpoints]
    ADD DEFAULT ((1)) FOR [AllowManualRun];


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRuns]
    ADD CONSTRAINT [DF_IntegrationFlowRuns_Total] DEFAULT ((0)) FOR [TotalSteps];


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRuns]
    ADD CONSTRAINT [DF_IntegrationFlowRuns_StartedAt] DEFAULT (sysutcdatetime()) FOR [StartedAt];


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRuns]
    ADD CONSTRAINT [DF_IntegrationFlowRuns_Partial] DEFAULT ((0)) FOR [PartialSuccessSteps];


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRuns]
    ADD CONSTRAINT [DF_IntegrationFlowRuns_Failed] DEFAULT ((0)) FOR [FailedSteps];


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRuns]
    ADD CONSTRAINT [DF_IntegrationFlowRuns_Succeeded] DEFAULT ((0)) FOR [SucceededSteps];


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRuns]
    ADD CONSTRAINT [DF_IntegrationFlowRuns_Status] DEFAULT (N'Running') FOR [Status];


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRuns]
    ADD CONSTRAINT [DF_IntegrationFlowRuns_Skipped] DEFAULT ((0)) FOR [SkippedSteps];


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRunSteps]
    ADD CONSTRAINT [DF_IntegrationFlowRunSteps_Status] DEFAULT (N'Pending') FOR [Status];


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRunSteps]
    ADD CONSTRAINT [DF_IntegrationFlowRunSteps_Attempt] DEFAULT ((1)) FOR [Attempt];


GO


GO
ALTER TABLE [dbo].[IntegrationFlows]
    ADD CONSTRAINT [DF_IntegrationFlows_TimeZoneId] DEFAULT (N'America/Lima') FOR [TimeZoneId];


GO


GO
ALTER TABLE [dbo].[IntegrationFlows]
    ADD CONSTRAINT [DF_IntegrationFlows_FailurePolicy] DEFAULT (N'Stop') FOR [FailurePolicy];


GO


GO
ALTER TABLE [dbo].[IntegrationFlows]
    ADD CONSTRAINT [DF_IntegrationFlows_RetryDelay] DEFAULT ((0)) FOR [RetryDelaySeconds];


GO


GO
ALTER TABLE [dbo].[IntegrationFlows]
    ADD CONSTRAINT [DF_IntegrationFlows_MaxRetries] DEFAULT ((0)) FOR [MaxRetries];


GO


GO
ALTER TABLE [dbo].[IntegrationFlows]
    ADD CONSTRAINT [DF_IntegrationFlows_AutoRunEnabled] DEFAULT ((0)) FOR [AutoRunEnabled];


GO


GO
ALTER TABLE [dbo].[IntegrationFlows]
    ADD CONSTRAINT [DF_IntegrationFlows_IsEnabled] DEFAULT ((1)) FOR [IsEnabled];


GO


GO
ALTER TABLE [dbo].[IntegrationFlows]
    ADD CONSTRAINT [DF_IntegrationFlows_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[IntegrationFlows]
    ADD CONSTRAINT [DF_IntegrationFlows_RecoveryPolicy] DEFAULT (N'Latest') FOR [RecoveryPolicy];


GO


GO
ALTER TABLE [dbo].[IntegrationFlows]
    ADD CONSTRAINT [DF_IntegrationFlows_Continuation] DEFAULT (N'SuccessOnly') FOR [DefaultContinuationCondition];


GO


GO
ALTER TABLE [dbo].[IntegrationFlows]
    ADD CONSTRAINT [DF_IntegrationFlows_AllowManualRun] DEFAULT ((1)) FOR [AllowManualRun];


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps]
    ADD CONSTRAINT [DF_IntegrationFlowSteps_IsEnabled] DEFAULT ((1)) FOR [IsEnabled];


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps]
    ADD CONSTRAINT [DF_IntegrationFlowSteps_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[IntegrationRuns]
    ADD DEFAULT ((0)) FOR [Inserted];


GO


GO
ALTER TABLE [dbo].[IntegrationRuns]
    ADD DEFAULT (sysutcdatetime()) FOR [StartedAt];


GO


GO
ALTER TABLE [dbo].[IntegrationRuns]
    ADD DEFAULT ((0)) FOR [Missing];


GO


GO
ALTER TABLE [dbo].[IntegrationRuns]
    ADD DEFAULT ((0)) FOR [Unchanged];


GO


GO
ALTER TABLE [dbo].[IntegrationRuns]
    ADD DEFAULT ((0)) FOR [Updated];


GO


GO
ALTER TABLE [dbo].[IntegrationRuns]
    ADD DEFAULT ((0)) FOR [Fetched];


GO


GO
ALTER TABLE [dbo].[IntegrationRuns]
    ADD CONSTRAINT [DF_IntegrationRuns_Failed] DEFAULT ((0)) FOR [Failed];


GO


GO
ALTER TABLE [dbo].[Log_Impersonation]
    ADD CONSTRAINT [DF_Log_Impersonation_Renewals] DEFAULT ((0)) FOR [Renewals];


GO


GO
ALTER TABLE [dbo].[Log_Impersonation]
    ADD CONSTRAINT [DF_Log_Impersonation_StartedAt] DEFAULT (sysutcdatetime()) FOR [StartedAt];


GO


GO
ALTER TABLE [dbo].[MPAV_Auditoria]
    ADD CONSTRAINT [DF_MPAV_Auditoria_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[MPAV_Bloques]
    ADD CONSTRAINT [DF_MPAV_Bloques_UpdatedAt] DEFAULT (sysutcdatetime()) FOR [UpdatedAt];


GO


GO
ALTER TABLE [dbo].[MPAV_Bloques]
    ADD CONSTRAINT [DF_MPAV_Bloques_State] DEFAULT ('PLANNED') FOR [State];


GO


GO
ALTER TABLE [dbo].[MPAV_Bloques]
    ADD CONSTRAINT [DF_MPAV_Bloques_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[MPAV_Bloques]
    ADD CONSTRAINT [DF_MPAV_Bloques_Mandatory] DEFAULT ((0)) FOR [Mandatory];


GO


GO
ALTER TABLE [dbo].[MPAV_Bloques]
    ADD CONSTRAINT [DF_MPAV_Bloques_IncludesDecimal] DEFAULT ((0)) FOR [IncludesDecimal];


GO


GO
ALTER TABLE [dbo].[MPAV_Config]
    ADD CONSTRAINT [DF_MPAV_Config_PermiteAdelanto] DEFAULT ((1)) FOR [PermiteAdelanto];


GO


GO
ALTER TABLE [dbo].[MPAV_Config]
    ADD CONSTRAINT [DF_MPAV_Config_MaxAdelanto] DEFAULT ((0)) FOR [MaxAdelanto];


GO


GO
ALTER TABLE [dbo].[MPAV_Config]
    ADD CONSTRAINT [DF_MPAV_Config_UmbralLibre] DEFAULT ((15)) FOR [UmbralLibre];


GO


GO
ALTER TABLE [dbo].[MPAV_Config]
    ADD CONSTRAINT [DF_MPAV_Config_BloqueB] DEFAULT ((8)) FOR [BloqueB];


GO


GO
ALTER TABLE [dbo].[MPAV_Config]
    ADD CONSTRAINT [DF_MPAV_Config_UmbralFlex] DEFAULT ((10)) FOR [UmbralFlex];


GO


GO
ALTER TABLE [dbo].[MPAV_Config]
    ADD CONSTRAINT [DF_MPAV_Config_PermiteCancelarObligatorio] DEFAULT ((0)) FOR [PermiteCancelarObligatorio];


GO


GO
ALTER TABLE [dbo].[MPAV_Config]
    ADD CONSTRAINT [DF_MPAV_Config_BloqueA] DEFAULT ((7)) FOR [BloqueA];


GO


GO
ALTER TABLE [dbo].[MPAV_Config]
    ADD CONSTRAINT [DF_MPAV_Config_MesesUrgMedia] DEFAULT ((6)) FOR [MesesUrgMedia];


GO


GO
ALTER TABLE [dbo].[MPAV_Config]
    ADD CONSTRAINT [DF_MPAV_Config_PermiteCancelarAprobado] DEFAULT ((1)) FOR [PermiteCancelarAprobado];


GO


GO
ALTER TABLE [dbo].[MPAV_Config]
    ADD CONSTRAINT [DF_MPAV_Config_MesesUrgAlta] DEFAULT ((3)) FOR [MesesUrgAlta];


GO


GO
ALTER TABLE [dbo].[MPAV_Config]
    ADD CONSTRAINT [DF_MPAV_Config_UpdatedAt] DEFAULT (sysutcdatetime()) FOR [UpdatedAt];


GO


GO
ALTER TABLE [dbo].[MPAV_Periodos]
    ADD CONSTRAINT [DF_MPAV_Periodos_UpdatedAt] DEFAULT (sysutcdatetime()) FOR [UpdatedAt];


GO


GO
ALTER TABLE [dbo].[MPAV_Periodos]
    ADD CONSTRAINT [DF_MPAV_Periodos_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[MPAV_Periodos]
    ADD CONSTRAINT [DF_MPAV_Periodos_ReservedCents] DEFAULT ((0)) FOR [ReservedCents];


GO


GO
ALTER TABLE [dbo].[MPAV_Periodos]
    ADD CONSTRAINT [DF_MPAV_Periodos_AdvanceCents] DEFAULT ((0)) FOR [AdvanceCents];


GO


GO
ALTER TABLE [dbo].[MPAV_Periodos]
    ADD CONSTRAINT [DF_MPAV_Periodos_Mode] DEFAULT ('FRACCIONAMIENTO') FOR [Mode];


GO


GO
ALTER TABLE [dbo].[MPAV_Periodos]
    ADD CONSTRAINT [DF_MPAV_Periodos_Version] DEFAULT ((0)) FOR [Version];


GO


GO
ALTER TABLE [dbo].[MPAV_Periodos]
    ADD CONSTRAINT [DF_MPAV_Periodos_AccruedTodayCents] DEFAULT ((0)) FOR [AccruedTodayCents];


GO


GO
ALTER TABLE [dbo].[MPAV_Periodos]
    ADD CONSTRAINT [DF_MPAV_Periodos_DecimalConsumed] DEFAULT ((0)) FOR [DecimalConsumed];


GO


GO
ALTER TABLE [dbo].[MPAV_Periodos]
    ADD CONSTRAINT [DF_MPAV_Periodos_UsedCents] DEFAULT ((0)) FOR [UsedCents];


GO


GO
ALTER TABLE [dbo].[Notificaciones_Log]
    ADD DEFAULT (getdate()) FOR [FechaEnvio];


GO


GO
ALTER TABLE [dbo].[Planificacion_Conciliacion_Log]
    ADD CONSTRAINT [DF_Planificacion_Conciliacion_Log_Fecha] DEFAULT (sysutcdatetime()) FOR [Fecha];


GO


GO
ALTER TABLE [dbo].[Planificacion_Envios]
    ADD CONSTRAINT [DF_Planificacion_Envios_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[Planificacion_Envios]
    ADD CONSTRAINT [DF_Planificacion_Envios_Tipo] DEFAULT ('Inicial') FOR [Tipo];


GO


GO
ALTER TABLE [dbo].[Planificacion_Envios]
    ADD CONSTRAINT [DF_Planificacion_Envios_Resultado] DEFAULT ('Enviando') FOR [Resultado];


GO


GO
ALTER TABLE [dbo].[Planificacion_Envios]
    ADD CONSTRAINT [DF_Planificacion_Envios_Intentos] DEFAULT ((0)) FOR [Intentos];


GO


GO
ALTER TABLE [dbo].[Planificacion_Vacaciones]
    ADD DEFAULT (getdate()) FOR [UpdatedAt];


GO


GO
ALTER TABLE [dbo].[Planificacion_Vacaciones]
    ADD CONSTRAINT [DF_Planificacion_Vacaciones_Origen] DEFAULT ('Aprobador') FOR [Origen];


GO


GO
ALTER TABLE [dbo].[Planificacion_Vacaciones]
    ADD DEFAULT ('Planificado') FOR [Estado];


GO


GO
ALTER TABLE [dbo].[Planificacion_Vacaciones]
    ADD DEFAULT (getdate()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[Planificacion_Vacaciones]
    ADD DEFAULT (NULL) FOR [Connect_Id];


GO


GO
ALTER TABLE [dbo].[Portal_Notificaciones]
    ADD DEFAULT ((1)) FOR [Activo];


GO


GO
ALTER TABLE [dbo].[Portal_Notificaciones]
    ADD DEFAULT (getdate()) FOR [UpdatedAt];


GO


GO
ALTER TABLE [dbo].[Portal_Notificaciones]
    ADD DEFAULT ('no-reply@ibr.com.pe') FOR [RemitenteEmail];


GO


GO
ALTER TABLE [dbo].[Portal_Notificaciones]
    ADD DEFAULT (getdate()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[PortalExternoAcceso]
    ADD CONSTRAINT [DF_PortalExternoAcceso_Estado] DEFAULT (N'Pendiente') FOR [Estado];


GO


GO
ALTER TABLE [dbo].[PortalExternoAcceso]
    ADD DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[PortalExternoAcceso]
    ADD DEFAULT ((0)) FOR [Intentos];


GO


GO
ALTER TABLE [dbo].[PortalExternoConsultaLog]
    ADD DEFAULT (sysutcdatetime()) FOR [FechaHora];


GO


GO
ALTER TABLE [dbo].[Portals]
    ADD DEFAULT ((1)) FOR [IsActive];


GO


GO
ALTER TABLE [dbo].[Portals]
    ADD DEFAULT (getdate()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[Portals]
    ADD DEFAULT ('DISPONIBLE') FOR [Status];


GO


GO
ALTER TABLE [dbo].[PortalSections]
    ADD DEFAULT ((1)) FOR [IsActive];


GO


GO
ALTER TABLE [dbo].[PortalSections]
    ADD DEFAULT ((1)) FOR [DisplayOrder];


GO


GO
ALTER TABLE [dbo].[PortalSections]
    ADD DEFAULT ('Próximamente') FOR [Status];


GO


GO
ALTER TABLE [dbo].[Solicitud_Asignaciones]
    ADD CONSTRAINT [DF_Asig_CreadoEl] DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[Solicitudes_Vacaciones]
    ADD DEFAULT (getdate()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[Solicitudes_Vacaciones]
    ADD CONSTRAINT [DF_Solicitudes_EstadoMapeo] DEFAULT ('Pendiente') FOR [EstadoMapeo];


GO


GO
ALTER TABLE [dbo].[Solicitudes_Vacaciones]
    ADD DEFAULT ((0)) FOR [RequiereAuditoria];


GO


GO
ALTER TABLE [dbo].[SyncBukLog]
    ADD CONSTRAINT [DF_SyncBukLog_Deactivated] DEFAULT ((0)) FOR [Deactivated];


GO


GO
ALTER TABLE [dbo].[SyncBukLog]
    ADD CONSTRAINT [DF_SyncBukLog_PersonReconciled] DEFAULT ((0)) FOR [PersonReconciled];


GO


GO
ALTER TABLE [dbo].[SyncBukLog]
    ADD CONSTRAINT [DF_SyncBukLog_UsersCreated] DEFAULT ((0)) FOR [UsersCreated];


GO


GO
ALTER TABLE [dbo].[SyncBukLog]
    ADD CONSTRAINT [DF_SyncBukLog_MissingPending] DEFAULT ((0)) FOR [MissingPending];


GO


GO
ALTER TABLE [dbo].[SyncBukLog]
    ADD CONSTRAINT [DF_SyncBukLog_BossUnresolved] DEFAULT ((0)) FOR [BossUnresolved];


GO


GO
ALTER TABLE [dbo].[SyncBukLog]
    ADD CONSTRAINT [DF_SyncBukLog_EmployeesUpdated] DEFAULT ((0)) FOR [EmployeesUpdated];


GO


GO
ALTER TABLE [dbo].[SyncBukLog]
    ADD CONSTRAINT [DF_SyncBukLog_Alerts] DEFAULT ((0)) FOR [Alerts];


GO


GO
ALTER TABLE [dbo].[SyncBukLog]
    ADD CONSTRAINT [DF_SyncBukLog_EmployeesCreated] DEFAULT ((0)) FOR [EmployeesCreated];


GO


GO
ALTER TABLE [dbo].[SyncBukLog]
    ADD CONSTRAINT [DF_SyncBukLog_EmployeesRead] DEFAULT ((0)) FOR [EmployeesRead];


GO


GO
ALTER TABLE [dbo].[TrasladoActivos]
    ADD DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[TrasladoActivosHistorial]
    ADD DEFAULT ((1)) FOR [EsPublico];


GO


GO
ALTER TABLE [dbo].[TrasladoActivosHistorial]
    ADD DEFAULT ((0)) FOR [MensajeEditado];


GO


GO
ALTER TABLE [dbo].[TrasladoActivosHistorial]
    ADD DEFAULT (sysutcdatetime()) FOR [DetectadoEl];


GO


GO
ALTER TABLE [dbo].[UserPortals]
    ADD DEFAULT (getdate()) FOR [AssignedAt];


GO


GO
ALTER TABLE [dbo].[Usuarios]
    ADD DEFAULT (getdate()) FOR [UpdatedAt];


GO


GO
ALTER TABLE [dbo].[Usuarios]
    ADD DEFAULT ((1)) FOR [IsActive];


GO


GO
ALTER TABLE [dbo].[Usuarios]
    ADD CONSTRAINT [DF_Usuarios_CanImpersonate] DEFAULT ((0)) FOR [CanImpersonate];


GO


GO
ALTER TABLE [dbo].[Usuarios]
    ADD DEFAULT (getdate()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[Usuarios]
    ADD CONSTRAINT [DF_Usuarios_AuthenticationSource] DEFAULT ('Local') FOR [AuthenticationSource];


GO


GO
ALTER TABLE [dbo].[Usuarios_Roles]
    ADD DEFAULT (getdate()) FOR [AssignedAt];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_DiasEjecutados] DEFAULT ((0)) FOR [DiasEjecutados];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_DiasPlanificados] DEFAULT ((0)) FOR [DiasPlanificados];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_DiasDevengoTotal] DEFAULT ((0)) FOR [DiasDevengoTotal];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_UpdatedAt] DEFAULT (sysutcdatetime()) FOR [UpdatedAt];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_AprobadorDesdeEl] DEFAULT (sysutcdatetime()) FOR [AprobadorDesdeEl];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_DiasRiesgoTotal] DEFAULT ((0)) FOR [DiasRiesgoTotal];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_Detalle_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_Detalle_DiasDevengo] DEFAULT ((0)) FOR [DiasDevengo];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_Detalle_UpdatedAt] DEFAULT (sysutcdatetime()) FOR [UpdatedAt];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_Detalle_DiasPlanificados] DEFAULT ((0)) FOR [DiasPlanificados];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_Detalle_DiasRiesgo] DEFAULT ((0)) FOR [DiasRiesgo];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle]
    ADD CONSTRAINT [DF_Vacaciones_Alertas_Detalle_DiasEjecutados] DEFAULT ((0)) FOR [DiasEjecutados];


GO


GO
ALTER TABLE [dbo].[Vacaciones_ApiBuk]
    ADD CONSTRAINT [DF_ApiBuk_IsProportional] DEFAULT ((0)) FOR [IsProportional];


GO


GO
ALTER TABLE [dbo].[Vacaciones_ApiBuk]
    ADD CONSTRAINT [DF_ApiBuk_SincronizadoEl] DEFAULT (sysutcdatetime()) FOR [SincronizadoEl];


GO


GO
ALTER TABLE [dbo].[Vacaciones_ApiBuk]
    ADD CONSTRAINT [DF_ApiBuk_Compensated] DEFAULT ((0)) FOR [Compensated];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Cierres]
    ADD CONSTRAINT [DF_Cierre_Devengados] DEFAULT ((0)) FOR [DiasDevengados];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Cierres]
    ADD CONSTRAINT [DF_Cierre_Saldo] DEFAULT ((0)) FOR [SaldoCierre];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Cierres]
    ADD CONSTRAINT [DF_Cierre_Gozados] DEFAULT ((0)) FOR [DiasGozados];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Cierres]
    ADD CONSTRAINT [DF_Cierre_CerradoEl] DEFAULT (sysutcdatetime()) FOR [CerradoEl];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Cierres]
    ADD CONSTRAINT [DF_Cierre_Compensados] DEFAULT ((0)) FOR [DiasCompensados];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Cierres]
    ADD CONSTRAINT [DF_Cierre_Reconocidos] DEFAULT ((0)) FOR [DerechosReconocidos];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento]
    ADD CONSTRAINT [DF_VacConsolidacionSeguimiento_Intentos] DEFAULT ((0)) FOR [NumeroIntentos];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento]
    ADD CONSTRAINT [DF_VacConsolidacionSeguimiento_Creado] DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento]
    ADD CONSTRAINT [DF_VacConsolidacionSeguimiento_Actualizado] DEFAULT (sysutcdatetime()) FOR [ActualizadoEl];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion]
    ADD DEFAULT (sysutcdatetime()) FOR [SysStartTime];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion]
    ADD DEFAULT ('9999-12-31 23:59:59.9999999') FOR [SysEndTime];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion]
    ADD DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica]
    ADD DEFAULT (sysutcdatetime()) FOR [SysStartTime];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica]
    ADD DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica]
    ADD DEFAULT ('9999-12-31 23:59:59.9999999') FOR [SysEndTime];


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal]
    ADD CONSTRAINT [DF_Ledger_Adelantadas] DEFAULT ((0)) FOR [Adelantadas];


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal]
    ADD CONSTRAINT [DF_Ledger_EsVigente] DEFAULT ((1)) FOR [EsVigente];


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal]
    ADD CONSTRAINT [DF_Ledger_Compensadas] DEFAULT ((0)) FOR [Compensadas];


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal]
    ADD CONSTRAINT [DF_Ledger_Tomadas] DEFAULT ((0)) FOR [Tomadas];


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal]
    ADD CONSTRAINT [DF_Ledger_Oficial_Reservas] DEFAULT ((0)) FOR [ReservasAprobadas];


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal]
    ADD CONSTRAINT [DF_Ledger_Ganadas] DEFAULT ((0)) FOR [Ganadas];


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal]
    ADD CONSTRAINT [DF_Ledger_Acumuladas] DEFAULT ((0)) FOR [Acumuladas];


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal]
    ADD CONSTRAINT [DF_Ledger_SaldoPendiente] DEFAULT ((0)) FOR [SaldoPendiente];


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal]
    ADD CONSTRAINT [DF_Ledger_Vencidas] DEFAULT ((0)) FOR [Vencidas];


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal]
    ADD CONSTRAINT [DF_Ledger_Truncas] DEFAULT ((0)) FOR [Truncas];


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal]
    ADD CONSTRAINT [DF_Ledger_Oficial_Suspense] DEFAULT ((0)) FOR [Suspense];


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal]
    ADD CONSTRAINT [DF_Ledger_CalculadoEl] DEFAULT (sysutcdatetime()) FOR [CalculadoEl];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos]
    ADD CONSTRAINT [DF_Mov_EsAcumulada] DEFAULT ((0)) FOR [EsAcumulada];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos]
    ADD CONSTRAINT [DF_Mov_CreadoEl] DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos]
    ADD CONSTRAINT [DF_Mov_Estado] DEFAULT ('Vigente') FOR [Estado];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Notificaciones]
    ADD CONSTRAINT [DF_Vacaciones_Notificaciones_Intentos] DEFAULT ((0)) FOR [Intentos];


GO


GO
ALTER TABLE [dbo].[Vacaciones_Notificaciones]
    ADD CONSTRAINT [DF_Vacaciones_Notificaciones_CreatedAt] DEFAULT (sysutcdatetime()) FOR [CreatedAt];


GO


GO
ALTER TABLE [dbo].[ZohoKardex]
    ADD CONSTRAINT [DF_ZohoKardex_CreadoEl] DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[ZohoKardexDetalle]
    ADD CONSTRAINT [DF_ZohoKardexDetalle_CreadoEl] DEFAULT (sysutcdatetime()) FOR [CreadoEl];


GO


GO
ALTER TABLE [dbo].[ZohoKardexHistorial]
    ADD CONSTRAINT [DF_ZohoKardexHistorial_MensajeEditado] DEFAULT ((0)) FOR [MensajeEditado];


GO


GO
ALTER TABLE [dbo].[ZohoKardexHistorial]
    ADD CONSTRAINT [DF_ZohoKardexHistorial_EsPublico] DEFAULT ((0)) FOR [EsPublico];


GO


GO
ALTER TABLE [dbo].[ZohoKardexHistorial]
    ADD CONSTRAINT [DF_ZohoKardexHistorial_DetectadoEl] DEFAULT (sysutcdatetime()) FOR [DetectadoEl];


GO


GO
ALTER TABLE [dbo].[ZohoSyncLog]
    ADD DEFAULT ((0)) FOR [Insertados];


GO


GO
ALTER TABLE [dbo].[ZohoSyncLog]
    ADD DEFAULT ((0)) FOR [Omitidos];


GO


GO
ALTER TABLE [dbo].[ZohoSyncLog]
    ADD DEFAULT ((0)) FOR [Actualizados];


GO


GO
ALTER TABLE [dbo].[ZohoSyncLog]
    ADD DEFAULT ((0)) FOR [Exito];


GO


GO
ALTER TABLE [dbo].[ZohoSyncLog]
    ADD DEFAULT ((0)) FOR [Leidos];


GO


GO
ALTER TABLE [dbo].[Acuerdos_Compra] WITH NOCHECK
    ADD CONSTRAINT [FK_Compras_Movimiento] FOREIGN KEY ([MovimientoID]) REFERENCES [dbo].[Vacaciones_Movimientos] ([MovimientoID]);


GO


GO
ALTER TABLE [dbo].[Acuerdos_Compra] WITH NOCHECK
    ADD CONSTRAINT [FK_Compras_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Cargos_Areas] WITH NOCHECK
    ADD FOREIGN KEY ([CargoID]) REFERENCES [dbo].[Cargos] ([CargoID]);


GO


GO
ALTER TABLE [dbo].[Cargos_Areas] WITH NOCHECK
    ADD FOREIGN KEY ([AreaID]) REFERENCES [dbo].[Areas] ([AreaID]);


GO


GO
ALTER TABLE [dbo].[CesadoProceso] WITH NOCHECK
    ADD CONSTRAINT [FK_CesadoProceso_Company] FOREIGN KEY ([CompanyID]) REFERENCES [dbo].[Companies] ([CompanyID]);


GO


GO
ALTER TABLE [dbo].[CesadoProceso] WITH NOCHECK
    ADD FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[CesadoProcesoActivos] WITH NOCHECK
    ADD CONSTRAINT [FK_CesadoProcesoActivos_Traslado] FOREIGN KEY ([TrasladoID]) REFERENCES [dbo].[TrasladoActivos] ([TrasladoID]);


GO


GO
ALTER TABLE [dbo].[CesadoProcesoActivos] WITH NOCHECK
    ADD CONSTRAINT [FK_CesadoProcesoActivos_Kardex] FOREIGN KEY ([ZohoKardexID]) REFERENCES [dbo].[ZohoKardex] ([ZohoKardexID]);


GO


GO
ALTER TABLE [dbo].[CesadoProcesoActivos] WITH NOCHECK
    ADD CONSTRAINT [FK_CesadoProcesoActivos_Cesado] FOREIGN KEY ([CesadoProcesoID]) REFERENCES [dbo].[CesadoProceso] ([CesadoProcesoID]);


GO


GO
ALTER TABLE [dbo].[CesadoProcesoActivos] WITH NOCHECK
    ADD CONSTRAINT [FK_CesadoProcesoActivos_KardexDetalle] FOREIGN KEY ([ZohoKardexDetalleID]) REFERENCES [dbo].[ZohoKardexDetalle] ([ZohoKardexDetalleID]);


GO


GO
ALTER TABLE [dbo].[CesadoProcesoHistorial] WITH NOCHECK
    ADD CONSTRAINT [FK_CesadoProcesoHistorial_Cesado] FOREIGN KEY ([CesadoProcesoID]) REFERENCES [dbo].[CesadoProceso] ([CesadoProcesoID]);


GO


GO
ALTER TABLE [dbo].[Convenios_Acumulacion] WITH NOCHECK
    ADD CONSTRAINT [FK_Convenios_Movimiento] FOREIGN KEY ([MovimientoID]) REFERENCES [dbo].[Vacaciones_Movimientos] ([MovimientoID]);


GO


GO
ALTER TABLE [dbo].[Convenios_Acumulacion] WITH NOCHECK
    ADD CONSTRAINT [FK_Convenios_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[EmpleadoPeriodos] WITH NOCHECK
    ADD CONSTRAINT [FK_EmpleadoPeriodos_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[EmpleadoPeriodos] WITH NOCHECK
    ADD CONSTRAINT [FK_EmpleadoPeriodos_Company] FOREIGN KEY ([CompanyID]) REFERENCES [dbo].[Companies] ([CompanyID]);


GO


GO
ALTER TABLE [dbo].[EmpleadoPeriodos] WITH NOCHECK
    ADD CONSTRAINT [FK_EmpleadoPeriodos_CesadoProceso] FOREIGN KEY ([CesadoProcesoID]) REFERENCES [dbo].[CesadoProceso] ([CesadoProcesoID]);


GO


GO
ALTER TABLE [dbo].[Empleados] WITH NOCHECK
    ADD CONSTRAINT [FK_Empleados_BossMap] FOREIGN KEY ([BossIDMap]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Excepcion] WITH NOCHECK
    ADD CONSTRAINT [FK_Indicadores_Excepcion_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Excepcion] WITH NOCHECK
    ADD CONSTRAINT [FK_Indicadores_Excepcion_Captura] FOREIGN KEY ([CaptureID]) REFERENCES [dbo].[Indicadores_Ciclo_Captura] ([CaptureID]);


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] WITH NOCHECK
    ADD CONSTRAINT [FK_Indicadores_Necesidad_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] WITH NOCHECK
    ADD CONSTRAINT [FK_Indicadores_Necesidad_Snapshot] FOREIGN KEY ([SnapshotID]) REFERENCES [dbo].[Indicadores_Snapshot_Mensual] ([SnapshotID]);


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] WITH NOCHECK
    ADD CONSTRAINT [FK_Indicadores_Necesidad_Ledger] FOREIGN KEY ([LedgerID]) REFERENCES [dbo].[Vacaciones_LedgerFinal] ([LedgerID]);


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual] WITH NOCHECK
    ADD CONSTRAINT [FK_Indicadores_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[IntegrationEndpoints] WITH NOCHECK
    ADD CONSTRAINT [FK_IntegrationEndpoints_Connections] FOREIGN KEY ([ConnectionID]) REFERENCES [dbo].[IntegrationConnections] ([ConnectionID]);


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRuns] WITH NOCHECK
    ADD CONSTRAINT [FK_IntegrationFlowRuns_Users] FOREIGN KEY ([TriggeredByUserID]) REFERENCES [dbo].[Usuarios] ([UserID]) ON DELETE SET NULL;


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRuns] WITH NOCHECK
    ADD CONSTRAINT [FK_IntegrationFlowRuns_Flows] FOREIGN KEY ([FlowID]) REFERENCES [dbo].[IntegrationFlows] ([FlowID]);


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH NOCHECK
    ADD CONSTRAINT [FK_IntegrationFlowRunSteps_IntegrationRuns] FOREIGN KEY ([IntegrationRunID]) REFERENCES [dbo].[IntegrationRuns] ([RunID]) ON DELETE SET NULL;


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH NOCHECK
    ADD CONSTRAINT [FK_IntegrationFlowRunSteps_FlowSteps] FOREIGN KEY ([FlowStepID]) REFERENCES [dbo].[IntegrationFlowSteps] ([FlowStepID]) ON DELETE SET NULL;


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH NOCHECK
    ADD CONSTRAINT [FK_IntegrationFlowRunSteps_Endpoints] FOREIGN KEY ([EndpointID]) REFERENCES [dbo].[IntegrationEndpoints] ([EndpointID]);


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH NOCHECK
    ADD CONSTRAINT [FK_IntegrationFlowRunSteps_Runs] FOREIGN KEY ([FlowRunID]) REFERENCES [dbo].[IntegrationFlowRuns] ([FlowRunID]) ON DELETE CASCADE;


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps] WITH NOCHECK
    ADD CONSTRAINT [FK_IntegrationFlowSteps_Endpoints] FOREIGN KEY ([EndpointID]) REFERENCES [dbo].[IntegrationEndpoints] ([EndpointID]);


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps] WITH NOCHECK
    ADD CONSTRAINT [FK_IntegrationFlowSteps_DependsOn] FOREIGN KEY ([DependsOnFlowID], [DependsOnStepID]) REFERENCES [dbo].[IntegrationFlowSteps] ([FlowID], [FlowStepID]);


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps] WITH NOCHECK
    ADD CONSTRAINT [FK_IntegrationFlowSteps_Flows] FOREIGN KEY ([FlowID]) REFERENCES [dbo].[IntegrationFlows] ([FlowID]) ON DELETE CASCADE;


GO


GO
ALTER TABLE [dbo].[IntegrationRuns] WITH NOCHECK
    ADD CONSTRAINT [FK_IntegrationRuns_Users] FOREIGN KEY ([TriggeredByUserID]) REFERENCES [dbo].[Usuarios] ([UserID]);


GO


GO
ALTER TABLE [dbo].[IntegrationRuns] WITH NOCHECK
    ADD CONSTRAINT [FK_IntegrationRuns_Endpoints] FOREIGN KEY ([EndpointID]) REFERENCES [dbo].[IntegrationEndpoints] ([EndpointID]);


GO


GO
ALTER TABLE [dbo].[MPAV_Bloques] WITH NOCHECK
    ADD CONSTRAINT [FK_MPAV_Bloques_Periodos] FOREIGN KEY ([PeriodId]) REFERENCES [dbo].[MPAV_Periodos] ([Id]) ON DELETE CASCADE;


GO


GO
ALTER TABLE [dbo].[MPAV_Periodos] WITH NOCHECK
    ADD CONSTRAINT [FK_MPAV_Periodos_Empleados] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Notificaciones_Log] WITH NOCHECK
    ADD FOREIGN KEY ([PortalNotificacionId]) REFERENCES [dbo].[Portal_Notificaciones] ([Id]);


GO


GO
ALTER TABLE [dbo].[Planificacion_Conciliacion_Log] WITH NOCHECK
    ADD CONSTRAINT [FK_Planificacion_Conciliacion_Log_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Planificacion_Conciliacion_Log] WITH NOCHECK
    ADD CONSTRAINT [FK_Planificacion_Conciliacion_Log_Usuario] FOREIGN KEY ([UsuarioEmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Planificacion_Envios] WITH NOCHECK
    ADD CONSTRAINT [FK_Planificacion_Envios_Usuario] FOREIGN KEY ([EnviadoPorEmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Planificacion_Envios] WITH NOCHECK
    ADD CONSTRAINT [FK_Planificacion_Envios_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Planificacion_Envios_Detalle] WITH NOCHECK
    ADD CONSTRAINT [FK_Planificacion_Envios_Detalle_Plan] FOREIGN KEY ([PlanID]) REFERENCES [dbo].[Planificacion_Vacaciones] ([Id]);


GO


GO
ALTER TABLE [dbo].[Planificacion_Envios_Detalle] WITH NOCHECK
    ADD CONSTRAINT [FK_Planificacion_Envios_Detalle_Envio] FOREIGN KEY ([EnvioID]) REFERENCES [dbo].[Planificacion_Envios] ([Id]) ON DELETE CASCADE;


GO


GO
ALTER TABLE [dbo].[Planificacion_Vacaciones] WITH NOCHECK
    ADD FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Planificacion_Vacaciones] WITH NOCHECK
    ADD CONSTRAINT [FK_Planificacion_Creador] FOREIGN KEY ([CreatedByEmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Planificacion_Vacaciones] WITH NOCHECK
    ADD CONSTRAINT [FK_Planificacion_Solicitud] FOREIGN KEY ([SolicitudID]) REFERENCES [dbo].[Solicitudes_Vacaciones] ([VacationID]);


GO


GO
ALTER TABLE [dbo].[PortalExternoAcceso] WITH NOCHECK
    ADD FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[PortalExternoAcceso] WITH NOCHECK
    ADD CONSTRAINT [FK_PortalExternoAcceso_CesadoProceso] FOREIGN KEY ([CesadoProcesoID]) REFERENCES [dbo].[CesadoProceso] ([CesadoProcesoID]);


GO


GO
ALTER TABLE [dbo].[PortalExternoConsultaLog] WITH NOCHECK
    ADD CONSTRAINT [FK_PortalExternoConsultaLog_Cesado] FOREIGN KEY ([CesadoProcesoID]) REFERENCES [dbo].[CesadoProceso] ([CesadoProcesoID]);


GO


GO
ALTER TABLE [dbo].[PortalExternoConsultaLog] WITH NOCHECK
    ADD CONSTRAINT [FK_PortalExternoConsultaLog_Acceso] FOREIGN KEY ([AccesoID]) REFERENCES [dbo].[PortalExternoAcceso] ([AccesoID]);


GO


GO
ALTER TABLE [dbo].[PortalSections] WITH NOCHECK
    ADD CONSTRAINT [FK_PortalSections_Portals] FOREIGN KEY ([PortalId]) REFERENCES [dbo].[Portals] ([PortalId]) ON DELETE CASCADE;


GO


GO
ALTER TABLE [dbo].[Remuneraciones_Historico_Auditoria] WITH NOCHECK
    ADD CONSTRAINT [FK_Hist_Audit_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Solicitud_Asignaciones] WITH NOCHECK
    ADD CONSTRAINT [FK_Asig_Movimiento] FOREIGN KEY ([MovimientoID]) REFERENCES [dbo].[Vacaciones_Movimientos] ([MovimientoID]);


GO


GO
ALTER TABLE [dbo].[Solicitud_Asignaciones] WITH NOCHECK
    ADD CONSTRAINT [FK_Asig_Solicitud] FOREIGN KEY ([VacationID]) REFERENCES [dbo].[Solicitudes_Vacaciones] ([VacationID]);


GO


GO
ALTER TABLE [dbo].[Solicitudes_Vacaciones] WITH NOCHECK
    ADD FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[TrasladoActivos] WITH NOCHECK
    ADD FOREIGN KEY ([CesadoID]) REFERENCES [dbo].[CesadoProceso] ([CesadoProcesoID]);


GO


GO
ALTER TABLE [dbo].[TrasladoActivos] WITH NOCHECK
    ADD CONSTRAINT [FK_TrasladoActivos_ZohoKardex] FOREIGN KEY ([ZohoKardexID]) REFERENCES [dbo].[ZohoKardex] ([ZohoKardexID]);


GO


GO
ALTER TABLE [dbo].[TrasladoActivosHistorial] WITH NOCHECK
    ADD FOREIGN KEY ([TrasladoID]) REFERENCES [dbo].[TrasladoActivos] ([TrasladoID]);


GO


GO
ALTER TABLE [dbo].[UserPortals] WITH NOCHECK
    ADD CONSTRAINT [FK_UserPortals_Portals] FOREIGN KEY ([PortalID]) REFERENCES [dbo].[Portals] ([PortalId]);


GO


GO
ALTER TABLE [dbo].[UserPortals] WITH NOCHECK
    ADD CONSTRAINT [FK_UserPortals_Users] FOREIGN KEY ([UserID]) REFERENCES [dbo].[Usuarios] ([UserID]);


GO


GO
ALTER TABLE [dbo].[Usuarios] WITH NOCHECK
    ADD FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Usuarios_Roles] WITH NOCHECK
    ADD FOREIGN KEY ([RoleID]) REFERENCES [dbo].[Roles] ([RoleID]) ON DELETE CASCADE;


GO


GO
ALTER TABLE [dbo].[Usuarios_Roles] WITH NOCHECK
    ADD FOREIGN KEY ([UserID]) REFERENCES [dbo].[Usuarios] ([UserID]) ON DELETE CASCADE;


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas] WITH NOCHECK
    ADD CONSTRAINT [FK_Vacaciones_Alertas_Gerente] FOREIGN KEY ([GerenteEmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas] WITH NOCHECK
    ADD CONSTRAINT [FK_Vacaciones_Alertas_AprobadorOriginal] FOREIGN KEY ([AprobadorOriginalEmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas] WITH NOCHECK
    ADD CONSTRAINT [FK_Vacaciones_Alertas_Aprobador] FOREIGN KEY ([AprobadorEmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle] WITH NOCHECK
    ADD CONSTRAINT [FK_Vacaciones_Alertas_Detalle_Alerta] FOREIGN KEY ([AlertID]) REFERENCES [dbo].[Vacaciones_Alertas] ([AlertID]) ON DELETE CASCADE;


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle] WITH NOCHECK
    ADD CONSTRAINT [FK_Vacaciones_Alertas_Detalle_Boss] FOREIGN KEY ([BossEmployeeIDActual]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle] WITH NOCHECK
    ADD CONSTRAINT [FK_Vacaciones_Alertas_Detalle_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_ApiBuk] WITH NOCHECK
    ADD CONSTRAINT [FK_ApiBuk_Empleados] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Cierres] WITH NOCHECK
    ADD CONSTRAINT [FK_Cierre_EmpleadoPeriodo] FOREIGN KEY ([EmpleadoPeriodoID]) REFERENCES [dbo].[EmpleadoPeriodos] ([PeriodoID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Cierres] WITH NOCHECK
    ADD CONSTRAINT [FK_Cierre_Movimiento] FOREIGN KEY ([MovimientoID]) REFERENCES [dbo].[Vacaciones_Movimientos] ([MovimientoID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Cierres] WITH NOCHECK
    ADD CONSTRAINT [FK_Cierre_Empleados] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] WITH NOCHECK
    ADD CONSTRAINT [FK_VacConsolidacionEvidencia_Seguimiento] FOREIGN KEY ([SeguimientoID]) REFERENCES [dbo].[Vacaciones_Consolidacion_Seguimiento] ([SeguimientoID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] WITH NOCHECK
    ADD CONSTRAINT [FK_VacConsolidacionEvidencia_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] WITH NOCHECK
    ADD CONSTRAINT [FK_VacConsolidacionEvidencia_IntegrationRun] FOREIGN KEY ([IntegrationRunID]) REFERENCES [dbo].[IntegrationRuns] ([RunID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH NOCHECK
    ADD CONSTRAINT [FK_VacConsolidacionSeguimiento_EvidenciaAceptada] FOREIGN KEY ([EvidenciaAceptadaID]) REFERENCES [dbo].[Vacaciones_Consolidacion_Evidencia] ([EvidenciaID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH NOCHECK
    ADD CONSTRAINT [FK_VacConsolidacionSeguimiento_UltimaEvidencia] FOREIGN KEY ([UltimaEvidenciaEvaluadaID]) REFERENCES [dbo].[Vacaciones_Consolidacion_Evidencia] ([EvidenciaID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH NOCHECK
    ADD CONSTRAINT [FK_VacConsolidacionSeguimiento_Cierre] FOREIGN KEY ([CierreID]) REFERENCES [dbo].[Vacaciones_Cierres] ([CierreID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH NOCHECK
    ADD CONSTRAINT [FK_VacConsolidacionSeguimiento_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH NOCHECK
    ADD CONSTRAINT [FK_VacFraccAtribucion_Politica] FOREIGN KEY ([EmployeeID], [VinculoLaboralId], [EarningPeriodId]) REFERENCES [dbo].[Vacaciones_Fraccionamiento_Politica] ([EmployeeID], [VinculoLaboralId], [EarningPeriodId]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica] WITH NOCHECK
    ADD CONSTRAINT [FK_VacFraccPolitica_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal] WITH NOCHECK
    ADD CONSTRAINT [FK_Ledger_Empleados] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [FK_Mov_MovimientoAnterior] FOREIGN KEY ([MovimientoAnteriorID]) REFERENCES [dbo].[Vacaciones_Movimientos] ([MovimientoID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [FK_Mov_Reverso] FOREIGN KEY ([ReversalOfMovementId]) REFERENCES [dbo].[Vacaciones_Movimientos] ([MovimientoID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [FK_Mov_Empleados] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Notificaciones] WITH NOCHECK
    ADD CONSTRAINT [FK_Vacaciones_Notificaciones_Alerta] FOREIGN KEY ([AlertID]) REFERENCES [dbo].[Vacaciones_Alertas] ([AlertID]) ON DELETE CASCADE;


GO


GO
ALTER TABLE [dbo].[ZohoKardex] WITH NOCHECK
    ADD CONSTRAINT [FK_ZohoKardex_Empleado] FOREIGN KEY ([EmployeeID]) REFERENCES [dbo].[Empleados] ([EmployeeID]);


GO


GO
ALTER TABLE [dbo].[ZohoKardexDetalle] WITH NOCHECK
    ADD CONSTRAINT [FK_ZohoKardexDetalle_Kardex] FOREIGN KEY ([ZohoKardexID]) REFERENCES [dbo].[ZohoKardex] ([ZohoKardexID]);


GO


GO
ALTER TABLE [dbo].[ZohoKardexHistorial] WITH NOCHECK
    ADD CONSTRAINT [FK_ZohoKardexHistorial_Detalle] FOREIGN KEY ([ZohoKardexDetalleID]) REFERENCES [dbo].[ZohoKardexDetalle] ([ZohoKardexDetalleID]);


GO


GO
ALTER TABLE [dbo].[ZohoKardexHistorial] WITH NOCHECK
    ADD CONSTRAINT [FK_ZohoKardexHistorial_Kardex] FOREIGN KEY ([ZohoKardexID]) REFERENCES [dbo].[ZohoKardex] ([ZohoKardexID]);


GO


GO
ALTER TABLE [dbo].[Acuerdos_Compra] WITH NOCHECK
    ADD CONSTRAINT [CK_Compras_EstadoContable] CHECK ([EstadoContable] IS NULL OR ([EstadoContable]='Revertido' OR [EstadoContable]='SinImpacto' OR [EstadoContable]='YaContabilizado' OR [EstadoContable]='PendienteAplicacion'));


GO


GO
ALTER TABLE [dbo].[Acuerdos_Compra] WITH NOCHECK
    ADD CONSTRAINT [CK_Compras_Historico_Integridad] CHECK ([EsHistorico]=(0) OR [SourceRecordKey] IS NOT NULL AND len(ltrim(rtrim([SourceRecordKey])))>(0) AND [VinculoLaboralId] IS NOT NULL AND len(ltrim(rtrim([VinculoLaboralId])))>(0) AND [EarningPeriodId] IS NOT NULL AND len(ltrim(rtrim([EarningPeriodId])))>(0) AND [EstadoContable] IS NOT NULL AND [EstadoContable]='YaContabilizado');


GO


GO
ALTER TABLE [dbo].[CesadoProceso] WITH NOCHECK
    ADD CONSTRAINT [CK_CesadoProceso_EstadoGeneral] CHECK ([EstadoGeneral]=N'Anulado' OR [EstadoGeneral]=N'Cerrado' OR [EstadoGeneral]=N'Observado' OR [EstadoGeneral]=N'Verificado' OR [EstadoGeneral]=N'EnVerificacion' OR [EstadoGeneral]=N'Abierto');


GO


GO
ALTER TABLE [dbo].[CesadoProceso] WITH NOCHECK
    ADD CONSTRAINT [CK_CesadoProceso_EstadoVerificacionBUK] CHECK ([EstadoVerificacionBUK]=N'No encontrado' OR [EstadoVerificacionBUK]=N'Discrepancia' OR [EstadoVerificacionBUK]=N'Confirmado' OR [EstadoVerificacionBUK]=N'Sin verificar');


GO


GO
ALTER TABLE [dbo].[CesadoProceso] WITH NOCHECK
    ADD CONSTRAINT [CK_CesadoProceso_EstadoVerificacionActivos] CHECK ([EstadoVerificacionActivos]=N'Liberado' OR [EstadoVerificacionActivos]=N'Discrepancia' OR [EstadoVerificacionActivos]=N'En devolucion' OR [EstadoVerificacionActivos]=N'Sin evidencia' OR [EstadoVerificacionActivos]=N'Sin activos confirmados' OR [EstadoVerificacionActivos]=N'Con activos' OR [EstadoVerificacionActivos]=N'Sin verificar');


GO


GO
ALTER TABLE [dbo].[CesadoProcesoActivos] WITH NOCHECK
    ADD CONSTRAINT [CK_CesadoProcesoActivos_EstadoVerificacion] CHECK ([EstadoVerificacion]=N'Liberado' OR [EstadoVerificacion]=N'Discrepancia' OR [EstadoVerificacion]=N'En devolucion' OR [EstadoVerificacion]=N'Sin evidencia' OR [EstadoVerificacion]=N'Sin activos confirmados' OR [EstadoVerificacion]=N'Con activos' OR [EstadoVerificacion]=N'Sin verificar');


GO


GO
ALTER TABLE [dbo].[CesadoProcesoActivos] WITH NOCHECK
    ADD CONSTRAINT [CK_CesadoProcesoActivos_EstadoActivo] CHECK ([EstadoActivo]=N'DESCONOCIDO' OR [EstadoActivo]=N'CAMBIO' OR [EstadoActivo]=N'BAJA' OR [EstadoActivo]=N'DESASIGNADO TEMPORAL' OR [EstadoActivo]=N'ASIGNADO TEMPORAL' OR [EstadoActivo]=N'DESASIGNADO' OR [EstadoActivo]=N'ASIGNADO');


GO


GO
ALTER TABLE [dbo].[CesadoProcesoActivos] WITH NOCHECK
    ADD CONSTRAINT [CK_CesadoProcesoActivos_OrigenEvidencia] CHECK ([OrigenEvidencia]=N'Excel' OR [OrigenEvidencia]=N'Manual' OR [OrigenEvidencia]=N'Solicitud' OR [OrigenEvidencia]=N'Kardex');


GO


GO
ALTER TABLE [dbo].[CesadoProcesoHistorial] WITH NOCHECK
    ADD CONSTRAINT [CK_CesadoProcesoHistorial_Origen] CHECK ([Origen]=N'Excel' OR [Origen]=N'Sistema' OR [Origen]=N'Zoho' OR [Origen]=N'BUK' OR [Origen]=N'Manual');


GO


GO
ALTER TABLE [dbo].[Convenios_Acumulacion] WITH NOCHECK
    ADD CONSTRAINT [CK_Convenios_EstadoContable] CHECK ([EstadoContable] IS NULL OR ([EstadoContable]='Revertido' OR [EstadoContable]='SinImpacto' OR [EstadoContable]='YaContabilizado' OR [EstadoContable]='PendienteAplicacion'));


GO


GO
ALTER TABLE [dbo].[Convenios_Acumulacion] WITH NOCHECK
    ADD CONSTRAINT [CK_Convenios_Historico_Integridad] CHECK ([EsHistorico]=(0) OR [SourceRecordKey] IS NOT NULL AND len(ltrim(rtrim([SourceRecordKey])))>(0) AND [VinculoLaboralId] IS NOT NULL AND len(ltrim(rtrim([VinculoLaboralId])))>(0) AND [EarningPeriodId] IS NOT NULL AND len(ltrim(rtrim([EarningPeriodId])))>(0) AND [EstadoContable] IS NOT NULL AND [EstadoContable]='SinImpacto');


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Captura] WITH NOCHECK
    ADD CONSTRAINT [CK_Indicadores_Ciclo_Captura_Horizonte] CHECK ([FinHorizonte]>=[InicioHorizonte]);


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Captura] WITH NOCHECK
    ADD CONSTRAINT [CK_Indicadores_Ciclo_Captura_Conteos] CHECK ([UniversoEsperado]>=(0) AND [FilasCapturadas]>=(0) AND [FilasCapturadas]<=[UniversoEsperado]);


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Excepcion] WITH NOCHECK
    ADD CONSTRAINT [CK_Indicadores_Excepcion_Anio] CHECK ([Anio]>=(2000) AND [Anio]<=(2100));


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Excepcion] WITH NOCHECK
    ADD CONSTRAINT [CK_Indicadores_Excepcion_Mes] CHECK ([Mes]>=(1) AND [Mes]<=(12));


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] WITH NOCHECK
    ADD CONSTRAINT [CK_Indicadores_Necesidad_Clasificacion] CHECK ([Clasificacion]='por-vencer' OR [Clasificacion]='vencido');


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] WITH NOCHECK
    ADD CONSTRAINT [CK_Indicadores_Necesidad_Dias] CHECK ([DiasNecesarios]>(0));


GO


GO
ALTER TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] WITH NOCHECK
    ADD CONSTRAINT [CK_Indicadores_Necesidad_Horizonte] CHECK ([FinHorizonte]>=[InicioHorizonte]);


GO


GO
ALTER TABLE [dbo].[Indicadores_Objetivos] WITH NOCHECK
    ADD CONSTRAINT [CK_Indicadores_Objetivos_Rango] CHECK ([ObjetivoPlanificacion]>=(0) AND [ObjetivoPlanificacion]<=(100) AND ([ObjetivoRegistroBuk]>=(0) AND [ObjetivoRegistroBuk]<=(100)) AND ([ObjetivoGoce]>=(0) AND [ObjetivoGoce]<=(100)));


GO


GO
ALTER TABLE [dbo].[Indicadores_PoliticaVencidos] WITH NOCHECK
    ADD CONSTRAINT [CK_Indicadores_Politica_DiaUno] CHECK (datepart(day,[VigenteDesde])=(1));


GO


GO
ALTER TABLE [dbo].[Indicadores_PoliticaVencidos] WITH NOCHECK
    ADD CONSTRAINT [CK_Indicadores_Politica_Codigo] CHECK ([Politica]='F' OR [Politica]='C');


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual] WITH NOCHECK
    ADD CONSTRAINT [CK_Indicadores_Anio] CHECK ([Anio]>=(2000) AND [Anio]<=(2100));


GO


GO
ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual] WITH NOCHECK
    ADD CONSTRAINT [CK_Indicadores_Mes] CHECK ([Mes]>=(1) AND [Mes]<=(12));


GO


GO
ALTER TABLE [dbo].[IntegrationConnections] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationConnections_AuthType] CHECK ([AuthType]='None' OR [AuthType]='OAuth2RefreshToken' OR [AuthType]='ApiKeyHeader');


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRuns] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowRuns_Status] CHECK ([Status]=N'Aborted' OR [Status]=N'Failed' OR [Status]=N'PartialSuccess' OR [Status]=N'Success' OR [Status]=N'Running');


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRuns] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowRuns_Trigger] CHECK ([TriggerType]=N'Flow' OR [TriggerType]=N'Manual' OR [TriggerType]=N'Cron');


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowRunSteps_Status] CHECK ([Status]=N'Retrying' OR [Status]=N'Skipped' OR [Status]=N'TimedOut' OR [Status]=N'Failed' OR [Status]=N'PartialSuccess' OR [Status]=N'Success' OR [Status]=N'Running' OR [Status]=N'Pending');


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowRunSteps_StepOrder] CHECK ([StepOrder]>(0));


GO


GO
ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowRunSteps_Attempt] CHECK ([Attempt]>=(1));


GO


GO
ALTER TABLE [dbo].[IntegrationFlows] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlows_RetryDelay] CHECK ([RetryDelaySeconds]>=(0));


GO


GO
ALTER TABLE [dbo].[IntegrationFlows] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlows_Timeout] CHECK ([TimeoutSeconds] IS NULL OR [TimeoutSeconds]>(0));


GO


GO
ALTER TABLE [dbo].[IntegrationFlows] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlows_MaxRetries] CHECK ([MaxRetries]>=(0));


GO


GO
ALTER TABLE [dbo].[IntegrationFlows] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlows_RecoveryPolicy] CHECK ([RecoveryPolicy]=N'Latest' OR [RecoveryPolicy]=N'None');


GO


GO
ALTER TABLE [dbo].[IntegrationFlows] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlows_FailurePolicy] CHECK ([FailurePolicy]=N'Continue' OR [FailurePolicy]=N'Stop');


GO


GO
ALTER TABLE [dbo].[IntegrationFlows] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlows_ContinuationCondition] CHECK ([DefaultContinuationCondition]=N'Always' OR [DefaultContinuationCondition]=N'SuccessOrPartialSuccess' OR [DefaultContinuationCondition]=N'SuccessOnly');


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowSteps_NoSelfDependency] CHECK ([DependsOnStepID] IS NULL OR [DependsOnStepID]<>[FlowStepID]);


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowSteps_DependsOnPair] CHECK ([DependsOnStepID] IS NULL AND [DependsOnFlowID] IS NULL OR [DependsOnStepID] IS NOT NULL AND [DependsOnFlowID] IS NOT NULL);


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowSteps_MaxRetries] CHECK ([MaxRetries] IS NULL OR [MaxRetries]>=(0));


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowSteps_DependsOnFlow] CHECK ([DependsOnFlowID] IS NULL OR [DependsOnFlowID]=[FlowID]);


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowSteps_Timeout] CHECK ([TimeoutSeconds] IS NULL OR [TimeoutSeconds]>(0));


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowSteps_RetryDelay] CHECK ([RetryDelaySeconds] IS NULL OR [RetryDelaySeconds]>=(0));


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowSteps_StepOrder] CHECK ([StepOrder]>(0));


GO


GO
ALTER TABLE [dbo].[IntegrationFlowSteps] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationFlowSteps_ContinuationCondition] CHECK ([ContinuationCondition] IS NULL OR ([ContinuationCondition]=N'Always' OR [ContinuationCondition]=N'SuccessOrPartialSuccess' OR [ContinuationCondition]=N'SuccessOnly'));


GO


GO
ALTER TABLE [dbo].[IntegrationRuns] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationRuns_Trigger] CHECK ([TriggerType]=N'Flow' OR [TriggerType]=N'Manual' OR [TriggerType]=N'Cron');


GO


GO
ALTER TABLE [dbo].[IntegrationRuns] WITH NOCHECK
    ADD CONSTRAINT [CK_IntegrationRuns_Status] CHECK ([Status]=N'Failed' OR [Status]=N'PartialSuccess' OR [Status]=N'Success' OR [Status]=N'Running');


GO


GO
ALTER TABLE [dbo].[Log_Impersonation] WITH NOCHECK
    ADD CONSTRAINT [CK_Log_Impersonation_CloseReason] CHECK ([CloseReason] IS NULL OR ([CloseReason]='huerfana' OR [CloseReason]='expirada' OR [CloseReason]='manual'));


GO


GO
ALTER TABLE [dbo].[Log_Impersonation] WITH NOCHECK
    ADD CONSTRAINT [CK_Log_Impersonation_ResolutionMode] CHECK ([ResolutionMode] IS NULL OR ([ResolutionMode]='SamePerson' OR [ResolutionMode]='Exact'));


GO


GO
ALTER TABLE [dbo].[PortalExternoAcceso] WITH NOCHECK
    ADD CONSTRAINT [CK_PortalExternoAcceso_Estado] CHECK ([Estado]=N'Consumido' OR [Estado]=N'Revocado' OR [Estado]=N'Expirado' OR [Estado]=N'Verificado' OR [Estado]=N'Pendiente');


GO


GO
ALTER TABLE [dbo].[Solicitud_Asignaciones] WITH NOCHECK
    ADD CONSTRAINT [CK_Asig_Dias_Positivo] CHECK ([Dias]>(0));


GO


GO
ALTER TABLE [dbo].[Solicitud_Asignaciones] WITH NOCHECK
    ADD CONSTRAINT [CK_Asig_Bolsa] CHECK ([Bolsa]='Adelantadas' OR [Bolsa]='Adelantada' OR [Bolsa]='Truncas' OR [Bolsa]='Acumuladas' OR [Bolsa]='Legales_Vencidas_Acumuladas' OR [Bolsa]='Legales_Vencidas' OR [Bolsa]='Legales');


GO


GO
ALTER TABLE [dbo].[Solicitudes_Vacaciones] WITH NOCHECK
    ADD CONSTRAINT [CK_Solicitudes_EstadoMapeo] CHECK ([EstadoMapeo]='Ignorada' OR [EstadoMapeo]='Mapeada' OR [EstadoMapeo]='Mapeada_Temp' OR [EstadoMapeo]='Corte' OR [EstadoMapeo]='Pendiente');


GO


GO
ALTER TABLE [dbo].[SyncBukLog] WITH NOCHECK
    ADD CONSTRAINT [CK_SyncBukLog_Status] CHECK ([Status]='Error' OR [Status]='Abortado' OR [Status]='Completado' OR [Status]='En curso');


GO


GO
ALTER TABLE [dbo].[Usuarios] WITH NOCHECK
    ADD CONSTRAINT [CK_Usuarios_AuthenticationSource] CHECK ([AuthenticationSource]='Both' OR [AuthenticationSource]='EntraId' OR [AuthenticationSource]='Local');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas] WITH NOCHECK
    ADD CONSTRAINT [CK_Vacaciones_Alertas_Etapa] CHECK ([Etapa]='Cerrada' OR [Etapa]='Ejecucion' OR [Etapa]='Planificacion');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas] WITH NOCHECK
    ADD CONSTRAINT [CK_Vacaciones_Alertas_Tipo] CHECK ([Tipo]='Devengo' OR [Tipo]='Riesgo');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas] WITH NOCHECK
    ADD CONSTRAINT [CK_Vacaciones_Alertas_Dias] CHECK ([DiasRiesgoTotal]>=(0) AND [DiasPlanificados]>=(0) AND [DiasEjecutados]>=(0) AND [DiasDevengoTotal]>=(0));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle] WITH NOCHECK
    ADD CONSTRAINT [CK_Vacaciones_Alertas_Detalle_Dias] CHECK ([DiasRiesgo]>=(0) AND [DiasDevengo]>=(0) AND [DiasPlanificados]>=(0) AND [DiasEjecutados]>=(0));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] WITH NOCHECK
    ADD CONSTRAINT [CK_VacConsolidacionEvidencia_Json] CHECK ([EvidenciaNormalizadaJson] IS NULL OR isjson([EvidenciaNormalizadaJson])=(1));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] WITH NOCHECK
    ADD CONSTRAINT [CK_VacConsolidacionEvidencia_Resultado] CHECK ([ResultadoConsulta]=N'QueryError' OR [ResultadoConsulta]=N'Ambiguous' OR [ResultadoConsulta]=N'Incomplete' OR [ResultadoConsulta]=N'Empty' OR [ResultadoConsulta]=N'CompleteNotApplicable' OR [ResultadoConsulta]=N'CompleteValid');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] WITH NOCHECK
    ADD CONSTRAINT [CK_VacConsolidacionEvidencia_Evaluacion] CHECK ([Evaluacion]=N'Error' OR [Evaluacion]=N'Changed' OR [Evaluacion]=N'Conflict' OR [Evaluacion]=N'NoEvidence' OR [Evaluacion]=N'Accepted');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH NOCHECK
    ADD CONSTRAINT [CK_VacConsolidacionSeguimiento_Estado] CHECK ([Estado]=N'ReviewRequired' OR [Estado]=N'EvidenceConflict' OR [Estado]=N'Validated' OR [Estado]=N'PendingConvalidation' OR [Estado]=N'PendingEvidence');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH NOCHECK
    ADD CONSTRAINT [CK_VacConsolidacionSeguimiento_Intentos] CHECK ([NumeroIntentos]>=(0));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH NOCHECK
    ADD CONSTRAINT [CK_VacConsolidacionSeguimiento_Identidad] CHECK (len(ltrim(rtrim([VinculoLaboralId])))>(0) AND len(ltrim(rtrim([EarningPeriodId])))>(0));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH NOCHECK
    ADD CONSTRAINT [CK_VacFraccAtribucion_Bloque] CHECK ([Bloque]='NoResuelta' OR [Bloque]='Flexible' OR [Bloque]='Fijo8' OR [Bloque]='Fijo7');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH NOCHECK
    ADD CONSTRAINT [CK_VacFraccAtribucion_Atribucion] CHECK ([Atribucion]='NoResuelta' OR [Atribucion]='Confirmada' OR [Atribucion]='Inferida');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH NOCHECK
    ADD CONSTRAINT [CK_VacFraccAtribucion_Dias] CHECK ([Dias]>(0) AND ([Bloque]='Fijo7' AND [Dias]=(7) OR [Bloque]='Fijo8' AND [Dias]=(8) OR ([Bloque]='NoResuelta' OR [Bloque]='Flexible')));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH NOCHECK
    ADD CONSTRAINT [CK_VacFraccAtribucion_Json] CHECK ([EvidenciaJson] IS NULL OR isjson([EvidenciaJson])=(1));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH NOCHECK
    ADD CONSTRAINT [CK_VacFraccAtribucion_Compra] CHECK ([OrigenTipo]<>'Compra' OR ([Bloque]='NoResuelta' OR [Bloque]='Flexible'));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH NOCHECK
    ADD CONSTRAINT [CK_VacFraccAtribucion_Confirmada] CHECK ([Atribucion]<>'Confirmada' OR ([CreadoPorEmployeeID] IS NOT NULL OR nullif(Trim([CreadoPorEmail]),'') IS NOT NULL OR [ModificadoPorEmployeeID] IS NOT NULL OR nullif(Trim([ModificadoPorEmail]),'') IS NOT NULL));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH NOCHECK
    ADD CONSTRAINT [CK_VacFraccAtribucion_Resolucion] CHECK ([Bloque]='NoResuelta' AND [Atribucion]='NoResuelta' OR [Bloque]<>'NoResuelta' AND ([Atribucion]='Confirmada' OR [Atribucion]='Inferida'));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH NOCHECK
    ADD CONSTRAINT [CK_VacFraccAtribucion_OrigenTipo] CHECK (([OrigenTipo]='Compra' OR [OrigenTipo]='Planificacion' OR [OrigenTipo]='Solicitud') AND [OrigenID]>(0));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica] WITH NOCHECK
    ADD CONSTRAINT [CK_VacFraccPolitica_Identidad] CHECK (len(Trim([VinculoLaboralId]))>(0) AND len(Trim([EarningPeriodId]))>(0) AND len(Trim([PoliticaVersion]))>(0) AND len(Trim([Motivo]))>(0));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica] WITH NOCHECK
    ADD CONSTRAINT [CK_VacFraccPolitica_Origen] CHECK ([Origen]='Excepcion' OR [Origen]='Transicion' OR [Origen]='Confirmada' OR [Origen]='Inferida');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica] WITH NOCHECK
    ADD CONSTRAINT [CK_VacFraccPolitica_Politica] CHECK ([Politica]='CustomEntitlement' OR [Politica]='LegacyFlexible' OR [Politica]='FixedFlexible7815');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica] WITH NOCHECK
    ADD CONSTRAINT [CK_VacFraccPolitica_Derecho] CHECK ([Politica]='CustomEntitlement' AND [DerechoEspecial] IS NOT NULL AND [DerechoEspecial]>(0) OR [Politica]<>'CustomEntitlement' AND [DerechoEspecial] IS NULL);


GO


GO
ALTER TABLE [dbo].[Vacaciones_LedgerFinal] WITH NOCHECK
    ADD CONSTRAINT [CK_Ledger_Tipo] CHECK ([Tipo]='Legales_Acumuladas' OR [Tipo]='Legales_Vencidas' OR [Tipo]='Legales');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [CK_Mov_Goce_Solicitud] CHECK ([TipoMovimiento]<>'Goce' OR [ReferenciaTipo]='Solicitud' AND [ReferenciaID] IS NOT NULL AND ([Dias]<(0) OR [ReversalOfMovementId] IS NOT NULL));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [CK_Mov_Devengo_Positivo] CHECK ([TipoMovimiento]<>'Devengo' OR [Dias]>(0) OR [ReversalOfMovementId] IS NOT NULL);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [CK_Mov_Estado] CHECK ([Estado]='Anulado' OR [Estado]='Vigente');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [CK_Mov_Dias_NoCero] CHECK ([Dias]<>(0));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [CK_Mov_Bolsa] CHECK ([Bolsa] IS NULL OR ([Bolsa]='Adelantadas' OR [Bolsa]='Adelantada' OR [Bolsa]='Truncas' OR [Bolsa]='Acumuladas' OR [Bolsa]='Legales_Vencidas_Acumuladas' OR [Bolsa]='Legales_Vencidas' OR [Bolsa]='Legales'));


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [CK_Mov_Compensacion_Legales] CHECK (NOT ([TipoMovimiento]='Compensadas' OR [TipoMovimiento]='Compensacion') OR [Bolsa]='Legales');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [CK_Mov_Tipo] CHECK ([TipoMovimiento]='Traspaso' OR [TipoMovimiento]='Cierre' OR [TipoMovimiento]='Ajuste' OR [TipoMovimiento]='Truncas' OR [TipoMovimiento]='Vencimiento' OR [TipoMovimiento]='Compensacion' OR [TipoMovimiento]='Goce' OR [TipoMovimiento]='Devengo' OR [TipoMovimiento]='Vencidas' OR [TipoMovimiento]='Compensadas' OR [TipoMovimiento]='Tomadas' OR [TipoMovimiento]='Ganadas');


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [CK_Mov_Reverso_NoSelf] CHECK ([ReversalOfMovementId] IS NULL OR [ReversalOfMovementId]<>[MovimientoID]);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [CK_Mov_Traspaso_Referencia] CHECK ([TipoMovimiento]<>'Traspaso' OR [ReferenciaTipo] IS NOT NULL AND [ReferenciaID] IS NOT NULL AND [Bolsa] IS NOT NULL);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH NOCHECK
    ADD CONSTRAINT [CK_Mov_Anulacion] CHECK ([Estado]='Vigente' AND [AnuladoPor] IS NULL AND [AnuladoEl] IS NULL AND [MotivoAnulacion] IS NULL OR [Estado]='Anulado' AND [AnuladoPor] IS NOT NULL AND [AnuladoEl] IS NOT NULL AND [MotivoAnulacion] IS NOT NULL);


GO


GO
ALTER TABLE [dbo].[Vacaciones_Notificaciones] WITH NOCHECK
    ADD CONSTRAINT [CK_Vacaciones_Notificaciones_Intentos] CHECK ([Intentos]>=(0));


GO


GO
ALTER TABLE [dbo].[ZohoKardex] WITH NOCHECK
    ADD CONSTRAINT [CK_ZohoKardex_ValidacionFinanzas] CHECK ([ValidacionFinanzas] IS NULL OR ([ValidacionFinanzas]=N'LIBERADO' OR [ValidacionFinanzas]=N'PENDIENTE LIBERACION'));


GO


GO
ALTER TABLE [dbo].[ZohoKardex] WITH NOCHECK
    ADD CONSTRAINT [CK_ZohoKardex_EstatusGeneralTrabajador] CHECK ([EstatusGeneralTrabajador] IS NULL OR ([EstatusGeneralTrabajador]=N'INACTIVO' OR [EstatusGeneralTrabajador]=N'ACTIVO'));


GO


GO
ALTER TABLE [dbo].[ZohoKardexDetalle] WITH NOCHECK
    ADD CONSTRAINT [CK_ZohoKardexDetalle_EstatusActivo] CHECK ([EstatusActivo]=N'DESCONOCIDO' OR [EstatusActivo]=N'CAMBIO' OR [EstatusActivo]=N'BAJA' OR [EstatusActivo]=N'DESASIGNADO TEMPORAL' OR [EstatusActivo]=N'ASIGNADO TEMPORAL' OR [EstatusActivo]=N'DESASIGNADO' OR [EstatusActivo]=N'ASIGNADO');


GO


GO
CREATE VIEW vw_Solicitudes_Vacaciones_Limpio AS
SELECT 
    s.*,
    CASE 
        WHEN s.StartDate < e.HireDate THEN 'Historica'
        ELSE 'Actual'
    END AS TipoSolicitud
FROM Solicitudes_Vacaciones s
INNER JOIN Empleados e ON s.EmployeeID = e.EmployeeID;
GO


GO


GO
ALTER TABLE [dbo].[Acuerdos_Compra] WITH CHECK CHECK CONSTRAINT [FK_Compras_Movimiento];

ALTER TABLE [dbo].[Acuerdos_Compra] WITH CHECK CHECK CONSTRAINT [FK_Compras_Empleado];

ALTER TABLE [dbo].[CesadoProcesoActivos] WITH CHECK CHECK CONSTRAINT [FK_CesadoProcesoActivos_Traslado];

ALTER TABLE [dbo].[CesadoProcesoActivos] WITH CHECK CHECK CONSTRAINT [FK_CesadoProcesoActivos_Kardex];

ALTER TABLE [dbo].[CesadoProcesoActivos] WITH CHECK CHECK CONSTRAINT [FK_CesadoProcesoActivos_Cesado];

ALTER TABLE [dbo].[CesadoProcesoActivos] WITH CHECK CHECK CONSTRAINT [FK_CesadoProcesoActivos_KardexDetalle];

ALTER TABLE [dbo].[CesadoProcesoHistorial] WITH CHECK CHECK CONSTRAINT [FK_CesadoProcesoHistorial_Cesado];

ALTER TABLE [dbo].[Convenios_Acumulacion] WITH CHECK CHECK CONSTRAINT [FK_Convenios_Movimiento];

ALTER TABLE [dbo].[Convenios_Acumulacion] WITH CHECK CHECK CONSTRAINT [FK_Convenios_Empleado];

ALTER TABLE [dbo].[EmpleadoPeriodos] WITH CHECK CHECK CONSTRAINT [FK_EmpleadoPeriodos_Empleado];

ALTER TABLE [dbo].[EmpleadoPeriodos] WITH CHECK CHECK CONSTRAINT [FK_EmpleadoPeriodos_Company];

ALTER TABLE [dbo].[EmpleadoPeriodos] WITH CHECK CHECK CONSTRAINT [FK_EmpleadoPeriodos_CesadoProceso];

ALTER TABLE [dbo].[Empleados] WITH NOCHECK CHECK CONSTRAINT [FK_Empleados_BossMap];

ALTER TABLE [dbo].[Indicadores_Ciclo_Excepcion] WITH CHECK CHECK CONSTRAINT [FK_Indicadores_Excepcion_Empleado];

ALTER TABLE [dbo].[Indicadores_Ciclo_Excepcion] WITH CHECK CHECK CONSTRAINT [FK_Indicadores_Excepcion_Captura];

ALTER TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] WITH CHECK CHECK CONSTRAINT [FK_Indicadores_Necesidad_Empleado];

ALTER TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] WITH CHECK CHECK CONSTRAINT [FK_Indicadores_Necesidad_Snapshot];

ALTER TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] WITH CHECK CHECK CONSTRAINT [FK_Indicadores_Necesidad_Ledger];

ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual] WITH CHECK CHECK CONSTRAINT [FK_Indicadores_Empleado];

ALTER TABLE [dbo].[IntegrationEndpoints] WITH CHECK CHECK CONSTRAINT [FK_IntegrationEndpoints_Connections];

ALTER TABLE [dbo].[IntegrationFlowRuns] WITH CHECK CHECK CONSTRAINT [FK_IntegrationFlowRuns_Users];

ALTER TABLE [dbo].[IntegrationFlowRuns] WITH CHECK CHECK CONSTRAINT [FK_IntegrationFlowRuns_Flows];

ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH CHECK CHECK CONSTRAINT [FK_IntegrationFlowRunSteps_IntegrationRuns];

ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH CHECK CHECK CONSTRAINT [FK_IntegrationFlowRunSteps_FlowSteps];

ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH CHECK CHECK CONSTRAINT [FK_IntegrationFlowRunSteps_Endpoints];

ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH CHECK CHECK CONSTRAINT [FK_IntegrationFlowRunSteps_Runs];

ALTER TABLE [dbo].[IntegrationFlowSteps] WITH CHECK CHECK CONSTRAINT [FK_IntegrationFlowSteps_Endpoints];

ALTER TABLE [dbo].[IntegrationFlowSteps] WITH CHECK CHECK CONSTRAINT [FK_IntegrationFlowSteps_DependsOn];

ALTER TABLE [dbo].[IntegrationFlowSteps] WITH CHECK CHECK CONSTRAINT [FK_IntegrationFlowSteps_Flows];

ALTER TABLE [dbo].[IntegrationRuns] WITH CHECK CHECK CONSTRAINT [FK_IntegrationRuns_Users];

ALTER TABLE [dbo].[IntegrationRuns] WITH CHECK CHECK CONSTRAINT [FK_IntegrationRuns_Endpoints];

ALTER TABLE [dbo].[MPAV_Bloques] WITH CHECK CHECK CONSTRAINT [FK_MPAV_Bloques_Periodos];

ALTER TABLE [dbo].[MPAV_Periodos] WITH CHECK CHECK CONSTRAINT [FK_MPAV_Periodos_Empleados];

ALTER TABLE [dbo].[Planificacion_Conciliacion_Log] WITH CHECK CHECK CONSTRAINT [FK_Planificacion_Conciliacion_Log_Empleado];

ALTER TABLE [dbo].[Planificacion_Conciliacion_Log] WITH CHECK CHECK CONSTRAINT [FK_Planificacion_Conciliacion_Log_Usuario];

ALTER TABLE [dbo].[Planificacion_Envios] WITH CHECK CHECK CONSTRAINT [FK_Planificacion_Envios_Usuario];

ALTER TABLE [dbo].[Planificacion_Envios] WITH CHECK CHECK CONSTRAINT [FK_Planificacion_Envios_Empleado];

ALTER TABLE [dbo].[Planificacion_Envios_Detalle] WITH CHECK CHECK CONSTRAINT [FK_Planificacion_Envios_Detalle_Plan];

ALTER TABLE [dbo].[Planificacion_Envios_Detalle] WITH CHECK CHECK CONSTRAINT [FK_Planificacion_Envios_Detalle_Envio];

ALTER TABLE [dbo].[PortalExternoConsultaLog] WITH CHECK CHECK CONSTRAINT [FK_PortalExternoConsultaLog_Cesado];

ALTER TABLE [dbo].[PortalExternoConsultaLog] WITH CHECK CHECK CONSTRAINT [FK_PortalExternoConsultaLog_Acceso];

ALTER TABLE [dbo].[PortalSections] WITH CHECK CHECK CONSTRAINT [FK_PortalSections_Portals];

ALTER TABLE [dbo].[Remuneraciones_Historico_Auditoria] WITH CHECK CHECK CONSTRAINT [FK_Hist_Audit_Empleado];

ALTER TABLE [dbo].[Solicitud_Asignaciones] WITH CHECK CHECK CONSTRAINT [FK_Asig_Movimiento];

ALTER TABLE [dbo].[Solicitud_Asignaciones] WITH CHECK CHECK CONSTRAINT [FK_Asig_Solicitud];

ALTER TABLE [dbo].[UserPortals] WITH CHECK CHECK CONSTRAINT [FK_UserPortals_Portals];

ALTER TABLE [dbo].[UserPortals] WITH CHECK CHECK CONSTRAINT [FK_UserPortals_Users];

ALTER TABLE [dbo].[Vacaciones_Alertas] WITH CHECK CHECK CONSTRAINT [FK_Vacaciones_Alertas_Gerente];

ALTER TABLE [dbo].[Vacaciones_Alertas] WITH CHECK CHECK CONSTRAINT [FK_Vacaciones_Alertas_AprobadorOriginal];

ALTER TABLE [dbo].[Vacaciones_Alertas] WITH CHECK CHECK CONSTRAINT [FK_Vacaciones_Alertas_Aprobador];

ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle] WITH CHECK CHECK CONSTRAINT [FK_Vacaciones_Alertas_Detalle_Alerta];

ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle] WITH CHECK CHECK CONSTRAINT [FK_Vacaciones_Alertas_Detalle_Boss];

ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle] WITH CHECK CHECK CONSTRAINT [FK_Vacaciones_Alertas_Detalle_Empleado];

ALTER TABLE [dbo].[Vacaciones_ApiBuk] WITH CHECK CHECK CONSTRAINT [FK_ApiBuk_Empleados];

ALTER TABLE [dbo].[Vacaciones_Cierres] WITH CHECK CHECK CONSTRAINT [FK_Cierre_EmpleadoPeriodo];

ALTER TABLE [dbo].[Vacaciones_Cierres] WITH CHECK CHECK CONSTRAINT [FK_Cierre_Movimiento];

ALTER TABLE [dbo].[Vacaciones_Cierres] WITH CHECK CHECK CONSTRAINT [FK_Cierre_Empleados];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] WITH CHECK CHECK CONSTRAINT [FK_VacConsolidacionEvidencia_Seguimiento];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] WITH CHECK CHECK CONSTRAINT [FK_VacConsolidacionEvidencia_Empleado];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] WITH CHECK CHECK CONSTRAINT [FK_VacConsolidacionEvidencia_IntegrationRun];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH CHECK CHECK CONSTRAINT [FK_VacConsolidacionSeguimiento_EvidenciaAceptada];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH CHECK CHECK CONSTRAINT [FK_VacConsolidacionSeguimiento_UltimaEvidencia];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH CHECK CHECK CONSTRAINT [FK_VacConsolidacionSeguimiento_Cierre];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH CHECK CHECK CONSTRAINT [FK_VacConsolidacionSeguimiento_Empleado];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH CHECK CHECK CONSTRAINT [FK_VacFraccAtribucion_Politica];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica] WITH CHECK CHECK CONSTRAINT [FK_VacFraccPolitica_Empleado];

ALTER TABLE [dbo].[Vacaciones_LedgerFinal] WITH CHECK CHECK CONSTRAINT [FK_Ledger_Empleados];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [FK_Mov_MovimientoAnterior];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [FK_Mov_Reverso];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [FK_Mov_Empleados];

ALTER TABLE [dbo].[Vacaciones_Notificaciones] WITH CHECK CHECK CONSTRAINT [FK_Vacaciones_Notificaciones_Alerta];

ALTER TABLE [dbo].[ZohoKardex] WITH CHECK CHECK CONSTRAINT [FK_ZohoKardex_Empleado];

ALTER TABLE [dbo].[ZohoKardexDetalle] WITH CHECK CHECK CONSTRAINT [FK_ZohoKardexDetalle_Kardex];

ALTER TABLE [dbo].[ZohoKardexHistorial] WITH CHECK CHECK CONSTRAINT [FK_ZohoKardexHistorial_Detalle];

ALTER TABLE [dbo].[ZohoKardexHistorial] WITH CHECK CHECK CONSTRAINT [FK_ZohoKardexHistorial_Kardex];

ALTER TABLE [dbo].[Acuerdos_Compra] WITH CHECK CHECK CONSTRAINT [CK_Compras_EstadoContable];

ALTER TABLE [dbo].[Acuerdos_Compra] WITH CHECK CHECK CONSTRAINT [CK_Compras_Historico_Integridad];

ALTER TABLE [dbo].[CesadoProcesoActivos] WITH CHECK CHECK CONSTRAINT [CK_CesadoProcesoActivos_EstadoVerificacion];

ALTER TABLE [dbo].[CesadoProcesoActivos] WITH CHECK CHECK CONSTRAINT [CK_CesadoProcesoActivos_EstadoActivo];

ALTER TABLE [dbo].[CesadoProcesoActivos] WITH CHECK CHECK CONSTRAINT [CK_CesadoProcesoActivos_OrigenEvidencia];

ALTER TABLE [dbo].[CesadoProcesoHistorial] WITH CHECK CHECK CONSTRAINT [CK_CesadoProcesoHistorial_Origen];

ALTER TABLE [dbo].[Convenios_Acumulacion] WITH CHECK CHECK CONSTRAINT [CK_Convenios_EstadoContable];

ALTER TABLE [dbo].[Convenios_Acumulacion] WITH CHECK CHECK CONSTRAINT [CK_Convenios_Historico_Integridad];

ALTER TABLE [dbo].[Indicadores_Ciclo_Captura] WITH CHECK CHECK CONSTRAINT [CK_Indicadores_Ciclo_Captura_Horizonte];

ALTER TABLE [dbo].[Indicadores_Ciclo_Captura] WITH CHECK CHECK CONSTRAINT [CK_Indicadores_Ciclo_Captura_Conteos];

ALTER TABLE [dbo].[Indicadores_Ciclo_Excepcion] WITH CHECK CHECK CONSTRAINT [CK_Indicadores_Excepcion_Anio];

ALTER TABLE [dbo].[Indicadores_Ciclo_Excepcion] WITH CHECK CHECK CONSTRAINT [CK_Indicadores_Excepcion_Mes];

ALTER TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] WITH CHECK CHECK CONSTRAINT [CK_Indicadores_Necesidad_Clasificacion];

ALTER TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] WITH CHECK CHECK CONSTRAINT [CK_Indicadores_Necesidad_Dias];

ALTER TABLE [dbo].[Indicadores_Ciclo_Necesidad_Detalle] WITH CHECK CHECK CONSTRAINT [CK_Indicadores_Necesidad_Horizonte];

ALTER TABLE [dbo].[Indicadores_Objetivos] WITH CHECK CHECK CONSTRAINT [CK_Indicadores_Objetivos_Rango];

ALTER TABLE [dbo].[Indicadores_PoliticaVencidos] WITH CHECK CHECK CONSTRAINT [CK_Indicadores_Politica_DiaUno];

ALTER TABLE [dbo].[Indicadores_PoliticaVencidos] WITH CHECK CHECK CONSTRAINT [CK_Indicadores_Politica_Codigo];

ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual] WITH CHECK CHECK CONSTRAINT [CK_Indicadores_Anio];

ALTER TABLE [dbo].[Indicadores_Snapshot_Mensual] WITH CHECK CHECK CONSTRAINT [CK_Indicadores_Mes];

ALTER TABLE [dbo].[IntegrationConnections] WITH CHECK CHECK CONSTRAINT [CK_IntegrationConnections_AuthType];

ALTER TABLE [dbo].[IntegrationFlowRuns] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowRuns_Status];

ALTER TABLE [dbo].[IntegrationFlowRuns] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowRuns_Trigger];

ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowRunSteps_Status];

ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowRunSteps_StepOrder];

ALTER TABLE [dbo].[IntegrationFlowRunSteps] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowRunSteps_Attempt];

ALTER TABLE [dbo].[IntegrationFlows] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlows_RetryDelay];

ALTER TABLE [dbo].[IntegrationFlows] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlows_Timeout];

ALTER TABLE [dbo].[IntegrationFlows] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlows_MaxRetries];

ALTER TABLE [dbo].[IntegrationFlows] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlows_RecoveryPolicy];

ALTER TABLE [dbo].[IntegrationFlows] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlows_FailurePolicy];

ALTER TABLE [dbo].[IntegrationFlows] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlows_ContinuationCondition];

ALTER TABLE [dbo].[IntegrationFlowSteps] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowSteps_NoSelfDependency];

ALTER TABLE [dbo].[IntegrationFlowSteps] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowSteps_DependsOnPair];

ALTER TABLE [dbo].[IntegrationFlowSteps] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowSteps_MaxRetries];

ALTER TABLE [dbo].[IntegrationFlowSteps] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowSteps_DependsOnFlow];

ALTER TABLE [dbo].[IntegrationFlowSteps] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowSteps_Timeout];

ALTER TABLE [dbo].[IntegrationFlowSteps] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowSteps_RetryDelay];

ALTER TABLE [dbo].[IntegrationFlowSteps] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowSteps_StepOrder];

ALTER TABLE [dbo].[IntegrationFlowSteps] WITH CHECK CHECK CONSTRAINT [CK_IntegrationFlowSteps_ContinuationCondition];

ALTER TABLE [dbo].[IntegrationRuns] WITH CHECK CHECK CONSTRAINT [CK_IntegrationRuns_Trigger];

ALTER TABLE [dbo].[IntegrationRuns] WITH CHECK CHECK CONSTRAINT [CK_IntegrationRuns_Status];

ALTER TABLE [dbo].[Log_Impersonation] WITH CHECK CHECK CONSTRAINT [CK_Log_Impersonation_CloseReason];

ALTER TABLE [dbo].[Log_Impersonation] WITH CHECK CHECK CONSTRAINT [CK_Log_Impersonation_ResolutionMode];

ALTER TABLE [dbo].[Solicitud_Asignaciones] WITH CHECK CHECK CONSTRAINT [CK_Asig_Dias_Positivo];

ALTER TABLE [dbo].[Solicitud_Asignaciones] WITH CHECK CHECK CONSTRAINT [CK_Asig_Bolsa];

ALTER TABLE [dbo].[SyncBukLog] WITH CHECK CHECK CONSTRAINT [CK_SyncBukLog_Status];

ALTER TABLE [dbo].[Vacaciones_Alertas] WITH CHECK CHECK CONSTRAINT [CK_Vacaciones_Alertas_Etapa];

ALTER TABLE [dbo].[Vacaciones_Alertas] WITH CHECK CHECK CONSTRAINT [CK_Vacaciones_Alertas_Tipo];

ALTER TABLE [dbo].[Vacaciones_Alertas] WITH CHECK CHECK CONSTRAINT [CK_Vacaciones_Alertas_Dias];

ALTER TABLE [dbo].[Vacaciones_Alertas_Detalle] WITH CHECK CHECK CONSTRAINT [CK_Vacaciones_Alertas_Detalle_Dias];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] WITH CHECK CHECK CONSTRAINT [CK_VacConsolidacionEvidencia_Json];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] WITH CHECK CHECK CONSTRAINT [CK_VacConsolidacionEvidencia_Resultado];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Evidencia] WITH CHECK CHECK CONSTRAINT [CK_VacConsolidacionEvidencia_Evaluacion];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH CHECK CHECK CONSTRAINT [CK_VacConsolidacionSeguimiento_Estado];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH CHECK CHECK CONSTRAINT [CK_VacConsolidacionSeguimiento_Intentos];

ALTER TABLE [dbo].[Vacaciones_Consolidacion_Seguimiento] WITH CHECK CHECK CONSTRAINT [CK_VacConsolidacionSeguimiento_Identidad];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH CHECK CHECK CONSTRAINT [CK_VacFraccAtribucion_Bloque];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH CHECK CHECK CONSTRAINT [CK_VacFraccAtribucion_Atribucion];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH CHECK CHECK CONSTRAINT [CK_VacFraccAtribucion_Dias];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH CHECK CHECK CONSTRAINT [CK_VacFraccAtribucion_Json];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH CHECK CHECK CONSTRAINT [CK_VacFraccAtribucion_Compra];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH CHECK CHECK CONSTRAINT [CK_VacFraccAtribucion_Confirmada];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH CHECK CHECK CONSTRAINT [CK_VacFraccAtribucion_Resolucion];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Atribucion] WITH CHECK CHECK CONSTRAINT [CK_VacFraccAtribucion_OrigenTipo];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica] WITH CHECK CHECK CONSTRAINT [CK_VacFraccPolitica_Identidad];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica] WITH CHECK CHECK CONSTRAINT [CK_VacFraccPolitica_Origen];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica] WITH CHECK CHECK CONSTRAINT [CK_VacFraccPolitica_Politica];

ALTER TABLE [dbo].[Vacaciones_Fraccionamiento_Politica] WITH CHECK CHECK CONSTRAINT [CK_VacFraccPolitica_Derecho];

ALTER TABLE [dbo].[Vacaciones_LedgerFinal] WITH CHECK CHECK CONSTRAINT [CK_Ledger_Tipo];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [CK_Mov_Goce_Solicitud];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [CK_Mov_Devengo_Positivo];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [CK_Mov_Estado];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [CK_Mov_Dias_NoCero];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [CK_Mov_Bolsa];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [CK_Mov_Compensacion_Legales];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [CK_Mov_Tipo];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [CK_Mov_Reverso_NoSelf];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [CK_Mov_Traspaso_Referencia];

ALTER TABLE [dbo].[Vacaciones_Movimientos] WITH CHECK CHECK CONSTRAINT [CK_Mov_Anulacion];

ALTER TABLE [dbo].[Vacaciones_Notificaciones] WITH CHECK CHECK CONSTRAINT [CK_Vacaciones_Notificaciones_Intentos];

ALTER TABLE [dbo].[ZohoKardex] WITH CHECK CHECK CONSTRAINT [CK_ZohoKardex_ValidacionFinanzas];

ALTER TABLE [dbo].[ZohoKardex] WITH CHECK CHECK CONSTRAINT [CK_ZohoKardex_EstatusGeneralTrabajador];

ALTER TABLE [dbo].[ZohoKardexDetalle] WITH CHECK CHECK CONSTRAINT [CK_ZohoKardexDetalle_EstatusActivo];


GO
CREATE TABLE [#__checkStatus] (
    id           INT            IDENTITY (1, 1) PRIMARY KEY CLUSTERED,
    [Schema]     NVARCHAR (256),
    [Table]      NVARCHAR (256),
    [Constraint] NVARCHAR (256)
);

SET NOCOUNT ON;

DECLARE tableconstraintnames CURSOR LOCAL FORWARD_ONLY
    FOR SELECT SCHEMA_NAME([schema_id]),
               OBJECT_NAME([parent_object_id]),
               [name],
               0
        FROM   [sys].[objects]
        WHERE  [parent_object_id] IN (OBJECT_ID(N'dbo.Cargos_Areas'), OBJECT_ID(N'dbo.CesadoProceso'), OBJECT_ID(N'dbo.Notificaciones_Log'), OBJECT_ID(N'dbo.Planificacion_Vacaciones'), OBJECT_ID(N'dbo.PortalExternoAcceso'), OBJECT_ID(N'dbo.Solicitudes_Vacaciones'), OBJECT_ID(N'dbo.TrasladoActivos'), OBJECT_ID(N'dbo.TrasladoActivosHistorial'), OBJECT_ID(N'dbo.Usuarios'), OBJECT_ID(N'dbo.Usuarios_Roles'))
               AND [type] IN (N'F', N'C')
                   AND [object_id] IN (SELECT [object_id]
                                       FROM   [sys].[check_constraints]
                                       WHERE  [is_not_trusted] <> 0
                                              AND [is_disabled] = 0
                                       UNION
                                       SELECT [object_id]
                                       FROM   [sys].[foreign_keys]
                                       WHERE  [is_not_trusted] <> 0
                                              AND [is_disabled] = 0);

DECLARE @schemaname AS NVARCHAR (256);

DECLARE @tablename AS NVARCHAR (256);

DECLARE @checkname AS NVARCHAR (256);

DECLARE @is_not_trusted AS INT;

DECLARE @statement AS NVARCHAR (1024);

BEGIN TRY
    OPEN tableconstraintnames;
    FETCH tableconstraintnames INTO @schemaname, @tablename, @checkname, @is_not_trusted;
    WHILE @@fetch_status = 0
        BEGIN
            SET @statement = N'ALTER TABLE [' + @schemaname + N'].[' + @tablename + N'] WITH ' + CASE @is_not_trusted WHEN 0 THEN N'CHECK' ELSE N'NOCHECK' END + N' CHECK CONSTRAINT [' + @checkname + N']';
            BEGIN TRY
                EXECUTE [sp_executesql] @statement;
            END TRY
            BEGIN CATCH
                INSERT  [#__checkStatus] ([Schema], [Table], [Constraint])
                VALUES                   (@schemaname, @tablename, @checkname);
            END CATCH
            FETCH tableconstraintnames INTO @schemaname, @tablename, @checkname, @is_not_trusted;
        END
END TRY
BEGIN CATCH
    PRINT ERROR_MESSAGE();
END CATCH

IF CURSOR_STATUS(N'LOCAL', N'tableconstraintnames') >= 0
    CLOSE tableconstraintnames;

IF CURSOR_STATUS(N'LOCAL', N'tableconstraintnames') = -1
    DEALLOCATE tableconstraintnames;

SELECT N'Error de comprobación de restricción:' + [Schema] + N'.' + [Table] + N',' + [Constraint]
FROM   [#__checkStatus];

IF @@ROWCOUNT > 0
    BEGIN
        DROP TABLE [#__checkStatus];
        RAISERROR (N'Error al comprobar las restricciones', 16, 127);
    END

SET NOCOUNT OFF;

DROP TABLE [#__checkStatus];


GO


GO

GO
DECLARE @BaselineChecksum nvarchar(128) = LOWER(LTRIM(RTRIM(N'$(BaselineChecksumSha256)')));
IF LEN(@BaselineChecksum) <> 64 OR @BaselineChecksum LIKE N'%[^0-9a-f]%'
    THROW 51307, 'Debes pasar -v BaselineChecksumSha256=<SHA-256 hexadecimal de 64 caracteres del archivo definitivo>.', 1;
IF OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SchemaMigrations
    (
        Version                       INT           NOT NULL,
        ScriptName                    NVARCHAR(260) NOT NULL,
        Kind                          VARCHAR(20)   NOT NULL,
        ChecksumSha256                CHAR(64)      NOT NULL,
        AppliedAtUtc                  DATETIME2(7)  NOT NULL CONSTRAINT DF_SchemaMigrations_AppliedAt DEFAULT (SYSUTCDATETIME()),
        AppliedBy                     NVARCHAR(128) NOT NULL CONSTRAINT DF_SchemaMigrations_AppliedBy DEFAULT (SUSER_SNAME()),
        Notes                         NVARCHAR(500) NULL,
        ReferenceDataVersion          INT           NULL,
        ReferenceDataInitializedAtUtc DATETIME2(7)  NULL,
        ReferenceDataInitializedBy    NVARCHAR(128) NULL,
        CONSTRAINT PK_SchemaMigrations PRIMARY KEY CLUSTERED (Version),
        CONSTRAINT CK_SchemaMigrations_Version CHECK (Version > 0),
        CONSTRAINT CK_SchemaMigrations_Kind CHECK (Kind IN ('BASELINE','ADOPTION','INCREMENTAL')),
        CONSTRAINT CK_SchemaMigrations_Checksum CHECK (LEN(ChecksumSha256) = 64 AND ChecksumSha256 NOT LIKE '%[^0-9a-f]%'),
        CONSTRAINT CK_SchemaMigrations_RefData CHECK
        (
            (ReferenceDataVersion IS NULL AND ReferenceDataInitializedAtUtc IS NULL AND ReferenceDataInitializedBy IS NULL)
            OR (ReferenceDataVersion > 0 AND ReferenceDataInitializedAtUtc IS NOT NULL AND ReferenceDataInitializedBy IS NOT NULL)
        )
    );
END;
IF EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE Version = 101)
    THROW 51302, 'La version 101 ya existe en SchemaMigrations. Baseline duplicado abortado.', 1;
INSERT dbo.SchemaMigrations (Version, ScriptName, Kind, ChecksumSha256, Notes)
VALUES (101, N'00_baseline_schema_101.sql', 'BASELINE', CONVERT(char(64), @BaselineChecksum),
        N'Baseline consolidado de migraciones historicas 001-101; 70 tablas de negocio + vista + registro.');
IF (SELECT COUNT(*) FROM sys.tables t INNER JOIN sys.schemas s ON s.schema_id = t.schema_id
    WHERE t.is_ms_shipped = 0 AND s.name = N'dbo' AND t.name <> N'SchemaMigrations') <> 70
    THROW 51303, 'Postvalidacion del baseline: se esperaban 70 tablas de negocio.', 1;
IF OBJECT_ID(N'dbo.vw_Solicitudes_Vacaciones_Limpio', N'V') IS NULL
    THROW 51304, 'Postvalidacion del baseline: falta la vista vw_Solicitudes_Vacaciones_Limpio.', 1;
IF (SELECT COUNT(*) FROM dbo.SchemaMigrations WHERE Version = 101 AND Kind = 'BASELINE'
    AND ChecksumSha256 = CONVERT(char(64), @BaselineChecksum)) <> 1
    THROW 51305, 'Postvalidacion del baseline: version 101 no registrada o checksum inconsistente.', 1;
COMMIT TRANSACTION;
PRINT N'BASELINE 101 OK: 70 tablas de negocio + vista + SchemaMigrations(101).';
GO
