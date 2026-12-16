SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

-- Dimensiones propias de la vista Días Devengados.
-- DiasNecesarios se conserva como Necesidad de Riesgo.

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'DiasNecesariosDevengo') IS NULL
BEGIN
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD DiasNecesariosDevengo DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Indicadores_NecesidadDevengo DEFAULT (0);
END;

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'DiasSaldoRiesgo') IS NULL
BEGIN
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD DiasSaldoRiesgo DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Indicadores_SaldoRiesgo DEFAULT (0);
END;

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'DiasSaldoDevengo') IS NULL
BEGIN
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD DiasSaldoDevengo DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Indicadores_SaldoDevengo DEFAULT (0);
END;
