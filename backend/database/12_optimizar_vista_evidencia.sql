/*
  12_optimizar_vista_evidencia.sql
  Rendimiento: dbo.production_load_evidence interpretaba con OPENJSON las ~284 mil filas de result_item
  (una por prediccion de pagina) para obtener unos cientos de nombres de archivo. Ahora interpreta un
  item por (result_id, result_file_id) y todos los items sin archivo. Resultado identico, ~10x mas rapido.
  Idempotente. Objetivo: Desd_app_Pruebas. Requiere haber aplicado tenant/07_seguimiento_cargas.sql.
*/
SET NOCOUNT ON;
GO

-- Proteccion del supuesto: todos los items de un archivo deben compartir los valores de enlace.
-- Si alguno varia, la reescritura perderia filas de evidencia: se aborta la migracion.
IF EXISTS (
    SELECT 1
    FROM dbo.result_item
    WHERE result_file_id IS NOT NULL AND ISJSON([data]) = 1
    GROUP BY result_id, result_file_id
    HAVING COUNT(DISTINCT CONCAT(JSON_VALUE([data], '$.filename'), N'|', JSON_VALUE([data], '$.nombre_archivo'),
                                 N'|', JSON_VALUE([data], '$.production_record_id'))) > 1)
    THROW 51000, N'result_item tiene archivos con valores de enlace distintos entre sus items: no se puede optimizar la vista.', 1;
GO

CREATE OR ALTER VIEW dbo.production_load_evidence AS
WITH Fuentes AS
(
    SELECT r.empresa_id, r.id AS result_id, CONVERT(nvarchar(4000), r.collection_id)
           COLLATE Latin1_General_100_BIN2 AS valor, 0 AS es_archivo, 0 AS es_id_explicito
    FROM dbo.[result] r
    UNION ALL
    SELECT f.empresa_id, f.result_id, f.filename COLLATE Latin1_General_100_BIN2, 1, 0
    FROM dbo.result_file f
    UNION ALL
    -- Rendimiento: result_item guarda una fila por prediccion de pagina (cientos por archivo) y todas
    -- comparten nombre_archivo/production_record_id. Se interpreta el JSON de un solo item por
    -- (result_id, result_file_id) usando ix_result_item_file, y de todos los items sin archivo
    -- (que si pueden traer nombres distintos). Ver 12_optimizar_vista_evidencia.sql.
    SELECT DISTINCT i.empresa_id, COALESCE(i.result_id, f.result_id),
           v.valor COLLATE Latin1_General_100_BIN2, 1 - v.explicito, v.explicito
    FROM (
        SELECT it.empresa_id, it.result_id, it.result_file_id, it.[data]
        FROM (SELECT result_id, result_file_id, MIN(id) AS id FROM dbo.result_item
              WHERE result_file_id IS NOT NULL GROUP BY result_id, result_file_id) first_item
        JOIN dbo.result_item it ON it.id = first_item.id
        UNION ALL
        SELECT it.empresa_id, it.result_id, it.result_file_id, it.[data]
        FROM dbo.result_item it WHERE it.result_file_id IS NULL
    ) i
    LEFT JOIN dbo.result_file f ON f.empresa_id = i.empresa_id AND f.id = i.result_file_id
    CROSS APPLY OPENJSON(CASE WHEN ISJSON(i.[data]) = 1 THEN i.[data] ELSE N'{}' END)
        WITH (filename nvarchar(4000), nombre_archivo nvarchar(4000), production_record_id nvarchar(4000)) j
    CROSS APPLY (VALUES (j.filename, 0), (j.nombre_archivo, 0), (j.production_record_id, 1)) v(valor, explicito)
    WHERE v.valor IS NOT NULL
      AND (i.result_file_id IS NULL OR (f.id IS NOT NULL AND (i.result_id IS NULL OR i.result_id = f.result_id)))
),
Referencias AS
(
    SELECT s.empresa_id, s.result_id,
           CASE WHEN tipo.es_caja = 1 THEN N'Caja PROC' ELSE N'ID' END AS tipo_vinculo,
           NULLIF(TRIM(CASE
               WHEN tipo.es_caja = 1 AND SUBSTRING(prefijo.nombre, 5, 1) IN (N'_', N'-', N' ')
                   THEN SUBSTRING(prefijo.nombre, 6, 4000)
               WHEN tipo.es_caja = 1 THEN SUBSTRING(prefijo.nombre, 5, 4000)
               ELSE prefijo.nombre
           END), N'') AS referencia
    FROM Fuentes AS s
    CROSS APPLY (VALUES (TRIM(REPLACE(s.valor, N'\', N'/')))) AS ruta(valor)
    CROSS APPLY (VALUES (CASE WHEN s.es_archivo = 1
        THEN RIGHT(ruta.valor, CHARINDEX(N'/', REVERSE(ruta.valor) + N'/') - 1)
        ELSE TRIM(s.valor) END)) AS archivo(nombre)
    CROSS APPLY (VALUES (CHARINDEX(N'.', REVERSE(archivo.nombre)))) AS ext(posicion)
    CROSS APPLY (VALUES (CASE WHEN s.es_archivo = 1 AND ext.posicion > 1 AND ext.posicion < LEN(archivo.nombre)
        THEN LEFT(archivo.nombre, LEN(archivo.nombre) - ext.posicion)
        ELSE archivo.nombre END)) AS base(nombre)
    CROSS APPLY (VALUES (PATINDEX(
        N'%[_][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][_][0-9][0-9][0-9][0-9][0-9][0-9]%',
        COALESCE(base.nombre, N'') COLLATE Latin1_General_100_BIN2))) AS fecha(posicion)
    CROSS APPLY (VALUES (CASE WHEN s.es_id_explicito = 0 AND fecha.posicion > 0
        THEN LEFT(base.nombre, fecha.posicion - 1) ELSE base.nombre END)) AS prefijo(nombre)
    CROSS APPLY (VALUES (CASE WHEN s.es_id_explicito = 0 AND UPPER(LEFT(prefijo.nombre, 4)) = N'CAJA'
        THEN 1 ELSE 0 END)) AS tipo(es_caja)
),
Inventario AS
(
    SELECT p.empresa_id, p.id, v.tipo_vinculo, v.referencia COLLATE Latin1_General_100_BIN2 AS referencia
    FROM dbo.production_record p
    CROSS APPLY (VALUES (N'ID', p.id), (N'Caja PROC', TRIM(p.processing_box))) v(tipo_vinculo, referencia)
),
Vinculos AS
(
    SELECT p.empresa_id, p.id AS production_record_id, c.result_id, c.tipo_vinculo, 0 AS prioridad
    FROM Referencias c
    JOIN Inventario p ON p.empresa_id = c.empresa_id AND p.tipo_vinculo = c.tipo_vinculo AND p.referencia = c.referencia
    UNION ALL
    SELECT l.empresa_id, l.production_record_id, l.result_id, N'ID', 1
    FROM dbo.production_persisted_links l
    UNION ALL
    SELECT l.empresa_id, l.production_record_id, f.result_id, N'ID', -1
    FROM dbo.production_file_link l
    JOIN dbo.result_file f ON f.empresa_id = l.empresa_id AND f.id = l.result_file_id
    JOIN dbo.production_record p ON p.empresa_id = l.empresa_id AND p.id = l.production_record_id
),
Intentos AS
(
    SELECT DISTINCT v.empresa_id, v.production_record_id, v.result_id, v.tipo_vinculo, v.prioridad,
           r.user_id, COALESCE(s.[status], 'UNKNOWN') AS estado,
           TODATETIMEOFFSET(COALESCE(s.last_updated, r.created_at), '+00:00') AS fecha
    FROM Vinculos v
    JOIN dbo.[result] r ON r.empresa_id = v.empresa_id AND r.id = v.result_id AND r.deleted_at IS NULL
    OUTER APPLY (
        SELECT TOP (1) st.[status], st.last_updated
        FROM dbo.result_status st
        WHERE st.empresa_id = r.empresa_id AND st.result_id = r.id
        ORDER BY st.last_updated DESC, st.id DESC
    ) s
),
Ordenados AS
(
    SELECT *, ROW_NUMBER() OVER (
        PARTITION BY empresa_id, production_record_id
        ORDER BY CASE WHEN prioridad = -1 THEN 0 ELSE 1 END,
                 CASE WHEN estado = 'COMPLETED' THEN 0 ELSE 1 END,
                 CASE WHEN estado = 'COMPLETED' THEN fecha END ASC,
                 fecha DESC, result_id, prioridad, tipo_vinculo
    ) AS posicion
    FROM Intentos
)
SELECT o.empresa_id AS EmpresaId, o.production_record_id AS RecordId, o.result_id AS ResultId,
       o.tipo_vinculo AS MatchType, o.user_id AS UserId, u.username AS Username,
       o.estado AS Status, o.fecha AS RecordedAt
FROM Ordenados o
LEFT JOIN dbo.[user] u ON u.id = o.user_id
WHERE o.posicion = 1;
GO

IF OBJECT_ID(N'dbo.desd_schema_migrations', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.desd_schema_migrations', N'version') IS NOT NULL
   AND COL_LENGTH(N'dbo.desd_schema_migrations', N'applied_at') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM dbo.desd_schema_migrations WHERE version = 12)
    INSERT INTO dbo.desd_schema_migrations(version, applied_at) VALUES (12, SYSUTCDATETIME());
GO
