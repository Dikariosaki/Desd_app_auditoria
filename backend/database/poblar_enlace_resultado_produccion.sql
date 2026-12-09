-- SQL Server. Primero ejecuta con @Aplicar = 0 y revisa los candidatos.
-- Indica un resultado concreto o un intervalo de hasta siete días en UTC.
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @BaseEsperada sysname = N'Desd_app_Pruebas';
DECLARE @EmpresaId int = 2;
DECLARE @ResultId int = NULL; -- ID numérico de dbo.result, no el nombre de colección.
-- Rango de ejemplo que cubre los resultados compartidos del 2 al 7 de diciembre.
-- Para consultar solo @ResultId sin filtro de fecha, pon ambas fechas en NULL.
DECLARE @DesdeUtc datetime2(6) = '2026-12-02T00:00:00';
DECLARE @HastaUtc datetime2(6) = '2026-12-08T00:00:00'; -- Límite exclusivo.
DECLARE @CampoIdItem nvarchar(4000) = NULL; -- Solo si se conoce el campo JSON exacto.
DECLARE @Aplicar bit = 0;

IF DB_NAME() <> @BaseEsperada
    THROW 51063, N'Selecciona la base configurada en @BaseEsperada.', 1;

IF OBJECT_ID(N'dbo.production_record_result', N'U') IS NULL
    THROW 51064, N'Primero crea dbo.production_record_result.', 1;

IF @EmpresaId IS NULL OR @EmpresaId <= 0 OR @ResultId <= 0
    THROW 51065, N'Indica una empresa válida y, si lo usas, un resultado válido.', 1;

IF (@ResultId IS NULL AND (@DesdeUtc IS NULL OR @HastaUtc IS NULL))
    OR (@DesdeUtc IS NULL AND @HastaUtc IS NOT NULL)
    OR (@DesdeUtc IS NOT NULL AND @HastaUtc IS NULL)
    OR @DesdeUtc >= @HastaUtc
    OR DATEDIFF_BIG(SECOND, @DesdeUtc, @HastaUtc) > 604800
    THROW 51066, N'Indica @ResultId o un intervalo UTC válido de hasta siete días.', 1;

DROP TABLE IF EXISTS #EnlacesProduccionCandidatos;

;WITH Resultados AS
(
    SELECT empresa_id, id, collection_id
    FROM dbo.[result]
    WHERE empresa_id = @EmpresaId
      AND deleted_at IS NULL
      AND (@ResultId IS NULL OR id = @ResultId)
      AND (@DesdeUtc IS NULL OR created_at >= @DesdeUtc)
      AND (@HastaUtc IS NULL OR created_at < @HastaUtc)
),
Elementos AS
(
    SELECT r.empresa_id, r.id AS result_id, i.id AS item_id, i.[data]
    FROM Resultados AS r
    INNER JOIN dbo.result_item AS i ON i.empresa_id = r.empresa_id AND i.result_id = r.id
    LEFT JOIN dbo.result_file AS f
        ON f.empresa_id = i.empresa_id AND f.id = i.result_file_id
    WHERE i.result_file_id IS NULL OR f.result_id = r.id
    UNION ALL
    SELECT r.empresa_id, r.id, i.id, i.[data]
    FROM Resultados AS r
    INNER JOIN dbo.result_file AS f ON f.empresa_id = r.empresa_id AND f.result_id = r.id
    INNER JOIN dbo.result_item AS i ON i.empresa_id = f.empresa_id AND i.result_file_id = f.id
    WHERE i.result_id IS NULL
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
           NULLIF(TRIM(prefijo.nombre), N'') AS referencia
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
    WHERE s.es_id_explicito = 1 OR UPPER(LEFT(prefijo.nombre, 4)) <> N'CAJA'
)
SELECT ref.empresa_id, p.id AS production_record_id, ref.result_id,
       ref.origen, ref.origen_id, ref.valor AS evidencia
INTO #EnlacesProduccionCandidatos
FROM Referencias AS ref
INNER JOIN dbo.production_record AS p
    ON p.empresa_id = ref.empresa_id
   AND p.id COLLATE Latin1_General_100_BIN2 = ref.referencia
OPTION (RECOMPILE);

IF ISNULL(@Aplicar, 0) = 0
BEGIN
    SELECT c.empresa_id, c.production_record_id, c.result_id, r.collection_id,
           c.origen, c.origen_id, c.evidencia,
           CASE WHEN l.result_id IS NULL THEN N'Pendiente de insertar' ELSE N'Ya vinculado' END AS accion
    FROM #EnlacesProduccionCandidatos AS c
    INNER JOIN dbo.[result] AS r ON r.empresa_id = c.empresa_id AND r.id = c.result_id
    LEFT JOIN dbo.production_record_result AS l
        ON l.empresa_id = c.empresa_id AND l.production_record_id = c.production_record_id AND l.result_id = c.result_id
    ORDER BY c.result_id, c.production_record_id, c.origen, c.origen_id;
END
ELSE
BEGIN
    DECLARE @Insertados int;

    BEGIN TRY
        BEGIN TRANSACTION;

        INSERT INTO dbo.production_record_result (empresa_id, production_record_id, result_id, link_source)
        SELECT DISTINCT c.empresa_id, c.production_record_id, c.result_id, 'manual'
        FROM #EnlacesProduccionCandidatos AS c
        INNER JOIN dbo.[result] AS r
            ON r.empresa_id = c.empresa_id AND r.id = c.result_id AND r.deleted_at IS NULL
        WHERE NOT EXISTS
        (
            SELECT 1
            FROM dbo.production_record_result AS l WITH (UPDLOCK, HOLDLOCK)
            WHERE l.empresa_id = c.empresa_id
              AND l.production_record_id = c.production_record_id
              AND l.result_id = c.result_id
        );

        SET @Insertados = @@ROWCOUNT;
        COMMIT TRANSACTION;
        SELECT @Insertados AS vinculos_insertados;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;

DROP TABLE #EnlacesProduccionCandidatos;
