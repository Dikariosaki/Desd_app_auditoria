/* 25 - Una sola copia por caja y archivo (idempotente). Crea:
     - dbo.result_file_vigente_t: por cada archivo de una carga viva, su caja, su clave de archivo y si es la copia vigente
       (la de mas paginas procesadas en cargas COMPLETED; empate, la mas reciente; gana el vinculo manual).
     - dbo.refresh_result_file_vigente: recalcula la tabla (~1 s). La API lo ejecuta cada pocos segundos (EvidenceSyncService).
     - dbo.result_file_vigente: vista que usa la API. Une result_file con la tabla (busqueda por indice, milisegundos) y
       excluye cargas borradas. Un archivo que aun no esta en la tabla se considera vigente hasta el siguiente recalculo.
   No modifica result, result_file ni result_page. Para deshacer: DROP VIEW dbo.result_file_vigente; DROP PROCEDURE
   dbo.refresh_result_file_vigente; DROP TABLE dbo.result_file_vigente_t. Correr ANTES de desplegar la API. */
SET NOCOUNT ON;
GO

IF OBJECT_ID(N'dbo.result_file_vigente_t', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.result_file_vigente_t (
        result_file_id int           NOT NULL CONSTRAINT PK_result_file_vigente_t PRIMARY KEY CLUSTERED,
        BoxKey         nvarchar(50)  COLLATE Latin1_General_100_CI_AS NOT NULL,
        FileKey        nvarchar(500) COLLATE Latin1_General_100_CI_AS NOT NULL,
        vigente        bit           NOT NULL
    );
    CREATE INDEX IX_result_file_vigente_t_caja ON dbo.result_file_vigente_t (BoxKey) INCLUDE (vigente);
END
GO

CREATE OR ALTER PROCEDURE dbo.refresh_result_file_vigente
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    SELECT x.id AS result_file_id, x.BoxKey, x.FileKey,
           CAST(CASE WHEN x.Posicion = 1 OR x.EsManual = 1 THEN 1 ELSE 0 END AS bit) AS vigente
    INTO #nuevo
    FROM (SELECT c.*, ROW_NUMBER() OVER (PARTITION BY c.empresa_id, c.BoxKey, c.FileKey
                ORDER BY c.EsManual DESC, c.PaginasProcesadas DESC, c.Completada DESC, c.FechaCarga DESC, c.result_id DESC, c.id DESC) AS Posicion
           FROM (SELECT f.id, f.result_id, f.task_id, f.filename, f.file_path, f.source, f.pages, f.size_bytes, f.created_at,
                        f.file_format, f.dpi_x, f.dpi_y, f.has_ocr, f.compression, f.empresa_id, f.dup_revisado, f.carpeta,
                        f.api_version, f.total_pages, f.sampled_pages, caja.BoxKey,
                        CONVERT(nvarchar(500), CASE WHEN f.filename NOT LIKE N'%[\/]%' AND f.filename NOT LIKE N'%[_]%'
                                     AND CHARINDEX(N'.', f.filename) > 1 AND RIGHT(f.filename, 1) <> N'.'
                            THEN TRIM(LEFT(f.filename, LEN(f.filename) - CHARINDEX(N'.', REVERSE(f.filename))))
                            ELSE archivo.FileKey END) COLLATE Latin1_General_100_CI_AS AS FileKey,
                        CASE WHEN l.es_manual = 1 THEN 1 ELSE 0 END AS EsManual,
                        CASE WHEN s.[status] = 'COMPLETED' THEN f.pages ELSE 0 END AS PaginasProcesadas,
                        CASE WHEN s.[status] = 'COMPLETED' THEN 1 ELSE 0 END AS Completada,
                        COALESCE(s.last_updated, r.created_at) AS FechaCarga
                 FROM dbo.result_file f
                 JOIN dbo.[result] r ON r.id = f.result_id AND r.empresa_id = f.empresa_id AND r.deleted_at IS NULL
                 LEFT JOIN dbo.result_status s ON s.result_id = r.id AND s.empresa_id = r.empresa_id
                 LEFT JOIN dbo.production_file_link l ON l.result_file_id = f.id
                 LEFT JOIN dbo.production_record lr ON lr.id = l.record_id
                 LEFT JOIN dbo.production_box lb ON lb.id = COALESCE(lr.box_id, l.box_id)
                 CROSS APPLY (VALUES (NULLIF(TRIM(CONVERT(nvarchar(50), f.carpeta)), N''))) c0(v)
                 CROSS APPLY (VALUES (CASE WHEN UPPER(LEFT(c0.v, 5)) = N'CAJA ' THEN NULLIF(TRIM(SUBSTRING(c0.v, 6, 50)), N'')
                                           ELSE c0.v END)) carpeta(v)
                 CROSS APPLY (VALUES (CASE
                         WHEN l.es_manual = 1 AND lb.id IS NOT NULL THEN CONVERT(nvarchar(50), TRIM(lb.codigo)) COLLATE Latin1_General_100_CI_AS
                         WHEN carpeta.v IS NOT NULL THEN carpeta.v COLLATE Latin1_General_100_CI_AS
                         WHEN lb.id IS NOT NULL THEN CONVERT(nvarchar(50), TRIM(lb.codigo)) COLLATE Latin1_General_100_CI_AS
                         ELSE CONVERT(nvarchar(50), CONCAT(N'#', f.id)) COLLATE Latin1_General_100_CI_AS END)) caja(BoxKey)
                 CROSS APPLY (VALUES (TRIM(REPLACE(f.filename, N'\', N'/')))) ruta(v)
                 CROSS APPLY (VALUES (RIGHT(ruta.v, CHARINDEX(N'/', REVERSE(ruta.v) + N'/') - 1))) hoja(v)
                 CROSS APPLY (VALUES (CHARINDEX(N'.', REVERSE(hoja.v)))) ext(p)
                 CROSS APPLY (VALUES (CASE WHEN ext.p > 1 AND ext.p < LEN(hoja.v) THEN LEFT(hoja.v, LEN(hoja.v) - ext.p) ELSE hoja.v END)) base(v)
                 CROSS APPLY (VALUES (PATINDEX(N'%[_][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][_][0-9][0-9][0-9][0-9][0-9][0-9]%',
                                      base.v COLLATE Latin1_General_100_BIN2))) suf(p)
                 CROSS APPLY (VALUES (CONVERT(nvarchar(500), COALESCE(NULLIF(TRIM(CASE WHEN suf.p > 0 THEN LEFT(base.v, suf.p - 1) ELSE base.v END), N''),
                                      CONCAT(N'#', f.id))) COLLATE Latin1_General_100_CI_AS)) archivo(FileKey)) c) x;

    CREATE UNIQUE CLUSTERED INDEX IX_nuevo ON #nuevo (result_file_id);

    BEGIN TRANSACTION;
    DELETE t FROM dbo.result_file_vigente_t t WHERE NOT EXISTS (SELECT 1 FROM #nuevo n WHERE n.result_file_id = t.result_file_id);

    UPDATE t SET BoxKey = n.BoxKey, FileKey = n.FileKey, vigente = n.vigente
    FROM dbo.result_file_vigente_t t JOIN #nuevo n ON n.result_file_id = t.result_file_id
    WHERE t.BoxKey <> n.BoxKey OR t.FileKey <> n.FileKey OR t.vigente <> n.vigente;

    INSERT dbo.result_file_vigente_t (result_file_id, BoxKey, FileKey, vigente)
    SELECT n.result_file_id, n.BoxKey, n.FileKey, n.vigente FROM #nuevo n
    WHERE NOT EXISTS (SELECT 1 FROM dbo.result_file_vigente_t t WHERE t.result_file_id = n.result_file_id);
    COMMIT TRANSACTION;
END
GO

CREATE OR ALTER VIEW dbo.result_file_vigente
AS
SELECT f.id, f.result_id, f.task_id, f.filename, f.file_path, f.source, f.pages, f.size_bytes, f.created_at, f.file_format,
       f.dpi_x, f.dpi_y, f.has_ocr, f.compression, f.empresa_id, f.dup_revisado, f.carpeta, f.api_version, f.total_pages,
       f.sampled_pages,
       COALESCE(t.BoxKey, CONVERT(nvarchar(50), CONCAT(N'#', f.id)) COLLATE Latin1_General_100_CI_AS) AS BoxKey,
       COALESCE(t.FileKey, CONVERT(nvarchar(500), CONCAT(N'#', f.id)) COLLATE Latin1_General_100_CI_AS) AS FileKey
FROM dbo.result_file f
JOIN dbo.[result] r ON r.id = f.result_id AND r.empresa_id = f.empresa_id AND r.deleted_at IS NULL
LEFT JOIN dbo.result_file_vigente_t t ON t.result_file_id = f.id
WHERE COALESCE(t.vigente, 1) = 1;
GO

EXEC dbo.refresh_result_file_vigente;
SELECT COUNT(*) AS ArchivosEnTabla, SUM(CAST(vigente AS int)) AS Vigentes FROM dbo.result_file_vigente_t;
SELECT COUNT(*) AS ArchivosEnLaVista FROM dbo.result_file_vigente;
