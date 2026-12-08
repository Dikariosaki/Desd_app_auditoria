IF COL_LENGTH(N'dbo.production_record', N'assigned_at') IS NULL
    ALTER TABLE dbo.production_record ADD assigned_at datetimeoffset NULL;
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
    SELECT DISTINCT i.empresa_id, COALESCE(i.result_id, f.result_id),
           v.valor COLLATE Latin1_General_100_BIN2, 1 - v.explicito, v.explicito
    FROM dbo.result_item i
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
Intentos AS
(
    SELECT DISTINCT p.empresa_id, p.id AS production_record_id, c.result_id, c.tipo_vinculo,
           r.user_id, COALESCE(s.[status], 'UNKNOWN') AS estado,
           TODATETIMEOFFSET(COALESCE(s.last_updated, r.created_at), '+00:00') AS fecha
    FROM Referencias c
    JOIN Inventario p ON p.empresa_id = c.empresa_id AND p.tipo_vinculo = c.tipo_vinculo AND p.referencia = c.referencia
    JOIN dbo.[result] r ON r.empresa_id = c.empresa_id AND r.id = c.result_id AND r.deleted_at IS NULL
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
        ORDER BY CASE WHEN estado = 'COMPLETED' THEN 0 ELSE 1 END,
                 CASE WHEN estado = 'COMPLETED' THEN fecha END ASC,
                 fecha DESC, result_id, tipo_vinculo
    ) AS posicion
    FROM Intentos
)
SELECT o.empresa_id AS EmpresaId, o.production_record_id AS RecordId, o.result_id AS ResultId,
       o.tipo_vinculo AS MatchType, o.user_id AS UserId, u.username AS Username,
       o.estado AS Status, o.fecha AS RecordedAt
FROM Ordenados o
LEFT JOIN dbo.[user] u ON u.id = o.user_id
WHERE o.posicion = 1;
