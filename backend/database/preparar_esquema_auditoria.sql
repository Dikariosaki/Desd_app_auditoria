-- Ejecutar sobre la copia antes de 01_expansion.sql.
USE [Desd_app_Pruebas];
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_NAME() <> N'Desd_app_Pruebas'
    THROW 51088, N'Selecciona Desd_app_Pruebas antes de preparar el esquema de auditoría.', 1;

IF OBJECT_ID(N'dbo.[result]', N'U') IS NULL OR OBJECT_ID(N'dbo.result_status', N'U') IS NULL
   OR OBJECT_ID(N'dbo.result_file', N'U') IS NULL OR OBJECT_ID(N'dbo.result_item', N'U') IS NULL
    THROW 51082, N'Faltan las tablas de origen de auditoría. Revisa el respaldo restaurado.', 1;

IF OBJECT_ID(N'dbo.empresa', N'U') IS NOT NULL
   AND (COL_LENGTH(N'dbo.result_prediction', N'result_file_id') IS NULL
        OR COL_LENGTH(N'dbo.result_duplicate', N'id') IS NULL
        OR COL_LENGTH(N'dbo.result_item', N'result_file_id') IS NULL
        OR OBJECT_ID(N'dbo.activity_event', N'U') IS NULL)
    THROW 51083, N'Esta copia ya tiene tenants pero carece del esquema de auditoría. Usa el respaldo multitenant completo para conservar sus datos.', 1;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.result', N'deleted_at') IS NULL
    ALTER TABLE dbo.[result] ADD deleted_at datetime2(6) NULL;

IF COL_LENGTH(N'dbo.result_file', N'file_format') IS NULL
    ALTER TABLE dbo.result_file ADD file_format varchar(16) NULL;
IF COL_LENGTH(N'dbo.result_file', N'dpi_x') IS NULL
    ALTER TABLE dbo.result_file ADD dpi_x float NULL;
IF COL_LENGTH(N'dbo.result_file', N'dpi_y') IS NULL
    ALTER TABLE dbo.result_file ADD dpi_y float NULL;
IF COL_LENGTH(N'dbo.result_file', N'has_ocr') IS NULL
    ALTER TABLE dbo.result_file ADD has_ocr bit NULL;
IF COL_LENGTH(N'dbo.result_file', N'compression') IS NULL
    ALTER TABLE dbo.result_file ADD compression varchar(64) NULL;

IF COL_LENGTH(N'dbo.result_item', N'result_file_id') IS NULL
BEGIN
    ALTER TABLE dbo.result_item ADD result_file_id int NULL;
    EXEC(N'
        WITH FileCandidates AS (
            SELECT i.id AS item_id, MIN(f.id) AS file_id, MIN(f.result_id) AS result_id
            FROM dbo.result_item i
            OUTER APPLY OPENJSON(CASE WHEN ISJSON(i.data) = 1 THEN i.data ELSE N''{}'' END)
                WITH (nombre_archivo nvarchar(500), filename nvarchar(500)) payload
            CROSS APPLY (VALUES (NULLIF(TRIM(COALESCE(payload.nombre_archivo, payload.filename)), N''''))) AS name_hint(value)
            JOIN dbo.result_file f ON (i.result_id IS NULL OR f.result_id = i.result_id)
                AND (
                    (name_hint.value IS NULL AND i.task_id = f.task_id)
                    OR (name_hint.value IS NOT NULL AND name_hint.value COLLATE Latin1_General_100_BIN2 = f.filename
                        AND (i.result_id IS NOT NULL OR i.task_id = f.task_id))
                )
            GROUP BY i.id
            HAVING COUNT(DISTINCT f.id) = 1
        )
        UPDATE i SET result_file_id = c.file_id, result_id = COALESCE(i.result_id, c.result_id)
        FROM dbo.result_item i
        JOIN FileCandidates c ON c.item_id = i.id
        WHERE i.result_file_id IS NULL;');
END;

-- Conservar físicamente las filas del formato anterior. El poblado reconstruye las tablas actuales desde result_item.
IF OBJECT_ID(N'dbo.result_prediction', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.result_prediction', N'result_file_id') IS NULL
BEGIN
    IF OBJECT_ID(N'dbo.result_prediction_legacy', N'U') IS NOT NULL
        THROW 51084, N'Ya existe una tabla histórica de predicciones. Revisa ambas antes de continuar.', 1;
    EXEC sys.sp_rename N'dbo.result_prediction', N'result_prediction_legacy';
END;

IF OBJECT_ID(N'dbo.result_duplicate', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.result_duplicate', N'id') IS NULL
BEGIN
    IF OBJECT_ID(N'dbo.result_duplicate_legacy', N'U') IS NOT NULL
        THROW 51085, N'Ya existe una tabla histórica de duplicados. Revisa ambas antes de continuar.', 1;
    EXEC sys.sp_rename N'dbo.result_duplicate', N'result_duplicate_legacy';
END;

IF OBJECT_ID(N'dbo.result_prediction', N'U') IS NULL
    CREATE TABLE dbo.result_prediction (
        id bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
        result_id int NOT NULL,
        result_file_id int NOT NULL,
        pagina int NOT NULL,
        rotacion bit NOT NULL DEFAULT (0),
        rotacion_confianza_pct decimal(19,8) NULL,
        inclinacion bit NOT NULL DEFAULT (0),
        inclinacion_confianza_pct decimal(19,8) NULL,
        corte bit NOT NULL DEFAULT (0),
        corte_confianza_pct decimal(19,8) NULL,
        legibilidad bit NOT NULL DEFAULT (0),
        legibilidad_confianza_pct decimal(19,8) NULL,
        tiempo_inferencia decimal(19,8) NULL,
        blanco bit NOT NULL DEFAULT (0),
        blanco_confianza_pct decimal(19,8) NULL,
        UNIQUE (result_id, result_file_id, pagina),
        FOREIGN KEY (result_id) REFERENCES dbo.[result](id),
        FOREIGN KEY (result_file_id) REFERENCES dbo.result_file(id)
    );

IF OBJECT_ID(N'dbo.result_duplicate', N'U') IS NULL
    CREATE TABLE dbo.result_duplicate (
        id bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
        result_item_id int NOT NULL UNIQUE REFERENCES dbo.result_item(id) ON DELETE CASCADE,
        filename nvarchar(max) NOT NULL,
        pagina1 int NULL,
        pagina2 int NULL,
        similitud decimal(19,8) NULL,
        message nvarchar(max) NULL
    );

IF OBJECT_ID(N'dbo.activity_event', N'U') IS NULL
    CREATE TABLE dbo.activity_event (
        id bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
        occurred_at datetime2(6) NOT NULL DEFAULT SYSUTCDATETIME(),
        actor_id int NOT NULL,
        actor_name nvarchar(250) NOT NULL,
        action varchar(40) NOT NULL,
        target_id nvarchar(250) NOT NULL DEFAULT (''),
        http_status smallint NULL,
        event_source varchar(16) NOT NULL DEFAULT ('HTTP'),
        result_id int NULL,
        result_file_id int NULL,
        page_number int NULL,
        model_name nvarchar(64) NULL,
        processing_stage nvarchar(32) NULL,
        attempt_number int NULL,
        message_id nvarchar(250) NULL,
        error_code nvarchar(64) NULL
    );
ELSE IF COL_LENGTH(N'dbo.activity_event', N'event_source') IS NULL
BEGIN
    ALTER TABLE dbo.activity_event ALTER COLUMN http_status smallint NULL;
    ALTER TABLE dbo.activity_event ADD
        event_source varchar(16) NOT NULL DEFAULT ('HTTP'),
        result_id int NULL,
        result_file_id int NULL,
        page_number int NULL,
        model_name nvarchar(64) NULL,
        processing_stage nvarchar(32) NULL,
        attempt_number int NULL,
        message_id nvarchar(250) NULL,
        error_code nvarchar(64) NULL;
END;

IF OBJECT_ID(N'dbo.desd_prediction_fields', N'IF') IS NULL
    EXEC(N'CREATE FUNCTION dbo.desd_prediction_fields(@data nvarchar(max))
    RETURNS TABLE AS RETURN
    SELECT TRY_CONVERT(int, NULLIF(p.pagina, N'''')) AS pagina, p.modelo,
           TRY_CONVERT(decimal(19,8), CASE WHEN RIGHT(raw.confianza, 1) <> N''%'' AND score.value BETWEEN 0 AND 1
               THEN score.value * 100 ELSE score.value END) AS confianza_pct,
           TRY_CONVERT(decimal(19,8), TRY_CONVERT(float, NULLIF(p.tiempo_inferencia, N''''))) AS tiempo_inferencia
    FROM OPENJSON(CASE WHEN ISJSON(@data) = 1 AND LEFT(LTRIM(@data), 1) = N''{'' THEN @data ELSE N''{}'' END)
        WITH (pagina nvarchar(max), modelo nvarchar(max), confianza nvarchar(max), tiempo_inferencia nvarchar(max)) p
    CROSS APPLY (VALUES (TRIM(p.confianza))) raw(confianza)
    CROSS APPLY (VALUES (TRY_CONVERT(float, NULLIF(TRIM(CASE WHEN RIGHT(raw.confianza, 1) = N''%''
        THEN LEFT(raw.confianza, LEN(raw.confianza) - 1) ELSE raw.confianza END), N'''')))) score(value)
    WHERE p.modelo IN (N''rode'', N''tilde'', N''cude'', N''legibility'', N''blanco'')
      AND TRY_CONVERT(int, NULLIF(p.pagina, N'''')) IS NOT NULL;');

IF OBJECT_ID(N'dbo.desd_duplicate_fields', N'IF') IS NULL
    EXEC(N'CREATE FUNCTION dbo.desd_duplicate_fields(@data nvarchar(max))
    RETURNS TABLE AS RETURN
    SELECT p.filename,
           TRY_CONVERT(int, NULLIF(p.pagina1, N'''')) AS pagina1,
           TRY_CONVERT(int, NULLIF(p.pagina2, N'''')) AS pagina2,
           TRY_CONVERT(decimal(19,8), TRY_CONVERT(float, NULLIF(p.similitud, N''''))) AS similitud,
           p.message
    FROM OPENJSON(CASE WHEN ISJSON(@data) = 1 AND LEFT(LTRIM(@data), 1) = N''{'' THEN @data ELSE N''{}'' END)
        WITH (filename nvarchar(max), nombre_archivo nvarchar(max), pagina1 nvarchar(max),
              pagina2 nvarchar(max), similitud nvarchar(max), message nvarchar(max)) p
    WHERE p.filename IS NOT NULL AND p.nombre_archivo IS NULL;');

COMMIT TRANSACTION;
