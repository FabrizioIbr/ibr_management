/* ============================================================================
   09 - Medicion unificada de almacenamiento por tabla (SOLO LECTURA)
   ----------------------------------------------------------------------------
   Metodologia unica para inventarios y comparativas antes/despues:
     - Filas: SUM(p.rows) de sys.partitions (index_id 0/1), SIN unir con
       sys.allocation_units (la union por allocation unit multiplica filas en
       tablas con LOB/row-overflow).
     - Paginas: se agregan los allocation units por partition_id en una
       subconsulta (LEFT JOIN a AU agrupado) para no multiplicar filas ni
       paginas. data_pages, used_pages y total_pages viven en allocation_units.
     - MB = paginas * 8 / 1024.
     - Para validacion exacta contractual usar COUNT_BIG(*) (documento 16).
   No modifica datos ni esquema.
   ========================================================================== */
SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

;WITH Part AS
(
    SELECT t.object_id, p.partition_id, p.index_id, p.rows
    FROM sys.tables t
    JOIN sys.schemas s ON s.schema_id = t.schema_id
    JOIN sys.partitions p ON p.object_id = t.object_id
    WHERE t.is_ms_shipped = 0
      AND s.name = N'dbo'
),
Au AS
(
    SELECT a.container_id,
           SUM(a.data_pages) AS data_pages,
           SUM(a.used_pages) AS used_pages,
           SUM(a.total_pages) AS total_pages
    FROM sys.allocation_units a
    GROUP BY a.container_id
),
Agg AS
(
    SELECT p.object_id,
           SUM(CASE WHEN p.index_id IN (0, 1) THEN p.rows ELSE 0 END) AS [Rows],
           SUM(CASE WHEN p.index_id IN (0, 1) THEN ISNULL(au.data_pages, 0) ELSE 0 END) * 8.0 / 1024 AS DataMB,
           SUM(CASE WHEN p.index_id > 1 THEN ISNULL(au.used_pages, 0) ELSE 0 END) * 8.0 / 1024 AS IndexMB,
           SUM(ISNULL(au.used_pages, 0)) * 8.0 / 1024 AS UsedMB,
           SUM(ISNULL(au.total_pages, 0)) * 8.0 / 1024 AS ReservedMB
    FROM Part p
    LEFT JOIN Au au ON au.container_id = p.partition_id
    GROUP BY p.object_id
)
SELECT
    t.name AS Tabla,
    a.[Rows] AS Filas,
    CAST(a.DataMB AS decimal(18, 2)) AS DataMB,
    CAST(a.IndexMB AS decimal(18, 2)) AS IndiceMB,
    CAST(a.UsedMB AS decimal(18, 2)) AS UsadoMB,
    CAST(a.ReservedMB AS decimal(18, 2)) AS ReservadoMB
FROM Agg a
JOIN sys.tables t ON t.object_id = a.object_id
ORDER BY a.ReservedMB DESC, t.name;

;WITH Part AS
(
    SELECT t.object_id, p.partition_id, p.index_id, p.rows
    FROM sys.tables t
    JOIN sys.schemas s ON s.schema_id = t.schema_id
    JOIN sys.partitions p ON p.object_id = t.object_id
    WHERE t.is_ms_shipped = 0
      AND s.name = N'dbo'
),
Au AS
(
    SELECT a.container_id,
           SUM(a.data_pages) AS data_pages,
           SUM(a.used_pages) AS used_pages,
           SUM(a.total_pages) AS total_pages
    FROM sys.allocation_units a
    GROUP BY a.container_id
),
Agg AS
(
    SELECT p.object_id,
           SUM(CASE WHEN p.index_id IN (0, 1) THEN p.rows ELSE 0 END) AS [Rows],
           SUM(ISNULL(au.used_pages, 0)) * 8.0 / 1024 AS UsedMB,
           SUM(ISNULL(au.total_pages, 0)) * 8.0 / 1024 AS ReservedMB
    FROM Part p
    LEFT JOIN Au au ON au.container_id = p.partition_id
    GROUP BY p.object_id
)
SELECT
    COUNT(*) AS TablasUsuario,
    CAST(SUM(a.ReservedMB) AS decimal(18, 2)) AS ReservadoMB,
    CAST(SUM(a.UsedMB) AS decimal(18, 2)) AS UsadoMB
FROM Agg a;
