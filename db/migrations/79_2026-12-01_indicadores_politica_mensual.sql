-- 79 · Indicadores: política mensual Carry/Freeze y columnas de auditoría del snapshot.
-- Idempotente. No elimina snapshots ni datos de noviembre 2026.
-- La política es global para IBR y cambia únicamente el primer día de un mes.

IF OBJECT_ID(N'Indicadores_PoliticaVencidos', N'U') IS NULL
BEGIN
    CREATE TABLE Indicadores_PoliticaVencidos
    (
        PoliticaID   INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_Indicadores_PoliticaVencidos PRIMARY KEY,
        VigenteDesde DATE           NOT NULL,
        Politica     CHAR(1)        NOT NULL,
        CreadoEl     DATETIME2(0)   NOT NULL CONSTRAINT DF_Indicadores_Politica_CreadoEl DEFAULT (SYSUTCDATETIME()),
        CreadoPor    NVARCHAR(150)  NULL,
        Nota         NVARCHAR(300)  NULL,
        CONSTRAINT CK_Indicadores_Politica_Codigo CHECK (Politica IN ('C','F')),
        CONSTRAINT CK_Indicadores_Politica_DiaUno CHECK (DAY(VigenteDesde) = 1)
    );

    CREATE UNIQUE INDEX UX_Indicadores_Politica_VigenteDesde
        ON Indicadores_PoliticaVencidos (VigenteDesde);
END;

IF NOT EXISTS (SELECT 1 FROM Indicadores_PoliticaVencidos WHERE VigenteDesde = '2026-12-01')
BEGIN
    INSERT INTO Indicadores_PoliticaVencidos (VigenteDesde, Politica, CreadoPor, Nota)
    VALUES ('2026-12-01', 'C', 'migracion', 'Política inicial Carry para diciembre 2026.');
END;

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'PoliticaVencidos') IS NULL
BEGIN
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD PoliticaVencidos CHAR(1) NULL;
END;

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'DiasExcluidosPolitica') IS NULL
BEGIN
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD DiasExcluidosPolitica DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Indicadores_DiasExcluidosPolitica DEFAULT (0);
END;

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'DiasTruncosExcluidos') IS NULL
BEGIN
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD DiasTruncosExcluidos DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Indicadores_DiasTruncosExcluidos DEFAULT (0);
END;

-- La política vigente al momento de esta migración es Carry. Se conserva en los snapshots
-- históricos desde diciembre 2026; noviembre queda como legado sin tocar.
UPDATE Indicadores_Snapshot_Mensual
SET PoliticaVencidos = 'C'
WHERE PoliticaVencidos IS NULL
  AND (Anio > 2026 OR (Anio = 2026 AND Mes >= 12));
