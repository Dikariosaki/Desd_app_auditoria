-- SQL Server. Selecciona la base multitenant en SSMS antes de ejecutar.
-- Consulta de solo lectura para cargas históricas y nuevas.
DECLARE @EmpresaId int = 1;
DECLARE @DesdeUtc datetime2(6) = NULL;
DECLARE @HastaUtc datetime2(6) = NULL; -- Límite exclusivo.
-- Configurar solo si el cargador guarda un ID de producción en una propiedad JSON de nivel raíz.
DECLARE @CampoIdItem nvarchar(4000) = N'production_record_id';

IF @EmpresaId IS NULL OR @EmpresaId <= 0
    THROW 51060, N'Indica el ID de la empresa que quieres consultar.', 1;

;WITH Resultados AS
(
    SELECT empresa_id, id, collection_id, user_id, created_at
    FROM dbo.[result]
    WHERE empresa_id = @EmpresaId
      AND deleted_at IS NULL
      AND (@DesdeUtc IS NULL OR created_at >= @DesdeUtc)
      AND (@HastaUtc IS NULL OR created_at < @HastaUtc)
),
Elementos AS
(
    SELECT r.empresa_id, r.id AS result_id, i.id AS item_id, i.[data]
    FROM dbo.result_item AS i
    LEFT JOIN dbo.result_file AS f
        ON f.empresa_id = i.empresa_id AND f.id = i.result_file_id
    INNER JOIN Resultados AS r
        ON r.empresa_id = i.empresa_id AND r.id = COALESCE(i.result_id, f.result_id)
    WHERE i.result_file_id IS NULL OR f.result_id = r.id
),
Fuentes AS
(
    SELECT r.empresa_id, r.id AS result_id, N'Colección' AS origen, r.id AS origen_id,
           CONVERT(nvarchar(4000), r.collection_id) COLLATE Latin1_General_100_BIN2 AS valor,
           0 AS es_archivo, 0 AS es_id_explicito
    FROM Resultados AS r
    UNION ALL
    SELECT r.empresa_id, r.id, N'Archivo', f.id, f.filename COLLATE Latin1_General_100_BIN2, 1, 0
    FROM Resultados AS r
    INNER JOIN dbo.result_file AS f ON f.empresa_id = r.empresa_id AND f.result_id = r.id
    UNION ALL
    SELECT e.empresa_id, e.result_id, N'Ítem', e.item_id,
           j.[value] COLLATE Latin1_General_100_BIN2,
           CASE WHEN j.[key] COLLATE Latin1_General_100_BIN2 = @CampoIdItem THEN 0 ELSE 1 END,
           CASE WHEN j.[key] COLLATE Latin1_General_100_BIN2 = @CampoIdItem THEN 1 ELSE 0 END
    FROM Elementos AS e
    CROSS APPLY OPENJSON(CASE WHEN ISJSON(e.[data]) = 1 THEN e.[data] ELSE N'{}' END) AS j
    WHERE j.[type] = 1
      AND LEN(j.[value]) <= 4000
      AND j.[key] COLLATE Latin1_General_100_BIN2 IN (N'filename', N'nombre_archivo', @CampoIdItem)
),
Referencias AS
(
    SELECT s.empresa_id, s.result_id, s.origen, s.origen_id, s.valor,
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
Coincidencias AS
(
    SELECT ref.*, p.id AS production_record_id, p.processing_box AS caja_proc
    FROM Referencias AS ref
    INNER JOIN dbo.production_record AS p
        ON p.empresa_id = ref.empresa_id
       AND p.id COLLATE Latin1_General_100_BIN2 = ref.referencia
    WHERE ref.tipo_vinculo = N'ID'
    UNION ALL
    SELECT ref.*, p.id, p.processing_box
    FROM Referencias AS ref
    INNER JOIN dbo.production_record AS p
        ON p.empresa_id = ref.empresa_id
       AND TRIM(p.processing_box) COLLATE Latin1_General_100_BIN2 = ref.referencia
    WHERE ref.tipo_vinculo = N'Caja PROC'
)
SELECT r.empresa_id, r.id AS result_id, r.collection_id, r.user_id, r.created_at,
       s.[status] AS estado_resultado,
       CASE s.[status]
           WHEN 'COMPLETED' THEN N'Completado'
           WHEN 'FAILED' THEN N'Fallido'
           WHEN 'UPLOADING' THEN N'En curso'
           WHEN 'PENDING' THEN N'En curso'
           WHEN 'RUNNING' THEN N'En curso'
           ELSE N'Intento sin estado confirmado'
       END AS estado_intento,
       c.production_record_id, c.caja_proc,
       COALESCE(c.tipo_vinculo, N'Sin vínculo detectable') AS tipo_vinculo,
       c.origen, c.origen_id, c.valor AS evidencia, c.referencia
FROM Resultados AS r
LEFT JOIN dbo.result_status AS s ON s.empresa_id = r.empresa_id AND s.result_id = r.id
LEFT JOIN Coincidencias AS c ON c.empresa_id = r.empresa_id AND c.result_id = r.id
ORDER BY r.created_at DESC, r.id DESC, c.production_record_id, c.tipo_vinculo, c.origen, c.origen_id;
