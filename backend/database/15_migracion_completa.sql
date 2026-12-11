/* =====================================================================================================
   15_migracion_completa.sql      (SQL Server 2017+)

   UN SOLO SCRIPT: lleva una COPIA de Desd_app (la base de la otra aplicacion, con o sin tablas de tenant)
   directo a la arquitectura final de la API (comparacion_db.dbml). Reemplaza, en orden:
     Schema.sql, preparar_esquema_auditoria.sql, tenant/01, 02, 04, 08, 09, 11 (parte empresa/actividad)
     y 14_arquitectura_dbml.sql.
   Ya no hace falta ejecutar: 05, 06, 07, 10, 12, 13, crear_enlace_resultado_produccion.sql
     (la nueva arquitectura los vuelve innecesarios: llaves por empresa, historial como production_event,
      coordinador en production_record, vinculos en production_file_link y vista de evidencia nueva).

   USO
     1) Restaura/clona Desd_app en una base NUEVA (ej. Desd_app_V3). NUNCA sobre Desd_app ni Desd_app_Pruebas.
     2) Cambia el USE [...] y el bloque #cfg. Pon confirmo_copia = 1.
     3) Ejecuta COMPLETO. Es UNA transaccion: si algo falla se revierte todo y puedes corregir y repetir.
     4) Las tablas viejas de produccion quedan como production_*_old para comparar (el bloque final comentado las borra).
   ESTADO: sin ejecutar contra un servidor. Probar primero en una copia.
   ===================================================================================================== */

USE [Desd_app_V3];     -- <<< CAMBIA al nombre de tu copia
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON; SET QUOTED_IDENTIFIER ON; SET NUMERIC_ROUNDABORT OFF;

IF OBJECT_ID('tempdb..#cfg') IS NOT NULL DROP TABLE #cfg;
CREATE TABLE #cfg (
    empresa_id           int NULL,              -- NULL = usa la unica empresa existente (o crea la de abajo si no hay ninguna)
    empresa_codigo       nvarchar(80)  COLLATE DATABASE_DEFAULT NOT NULL, -- solo se usa si hay que crear la empresa
    empresa_nombre       nvarchar(250) COLLATE DATABASE_DEFAULT NOT NULL,
    super_admin          nvarchar(250) COLLATE DATABASE_DEFAULT NOT NULL, -- cuenta activa que queda como super administrador
    quitar_dpi           bit NOT NULL,
    permitir_perdida_dpi bit NOT NULL,
    usar_json            bit NOT NULL,
    confirmo_copia       bit NOT NULL
);
INSERT #cfg VALUES (NULL, N'PROCURADURIA', N'Procuraduria', N'admin', 1, 0, 1, 0);   -- <<< ultimo valor: confirmo_copia
GO

/* A1. Guardas y transaccion unica */
SET XACT_ABORT ON;
IF (SELECT confirmo_copia FROM #cfg) <> 1
    THROW 51001, N'Pon confirmo_copia = 1 en #cfg (solo si esta base es una COPIA).', 1;
IF DB_NAME() IN (N'Desd_app', N'Desd_app_Pruebas')
    THROW 51002, N'Esta base parece la real. Clona con otro nombre y corre el script ahi.', 1;
IF COL_LENGTH(N'dbo.production_record', N'codigo') IS NOT NULL OR OBJECT_ID(N'dbo.production_record_old', N'U') IS NOT NULL
    THROW 51003, N'Esta base ya fue convertida (production_record ya tiene codigo o existe production_record_old).', 1;
IF OBJECT_ID(N'dbo.[user]', N'U') IS NULL OR OBJECT_ID(N'dbo.encargado_users', N'U') IS NULL
   OR OBJECT_ID(N'dbo.[result]', N'U') IS NULL OR OBJECT_ID(N'dbo.result_status', N'U') IS NULL
   OR OBJECT_ID(N'dbo.result_file', N'U') IS NULL OR OBJECT_ID(N'dbo.result_item', N'U') IS NULL
    THROW 51004, N'Faltan tablas base de la otra aplicacion (user, encargado_users, result, result_status, result_file, result_item).', 1;
BEGIN TRAN;
PRINT N'Transaccion abierta.';
GO

/* A2. Tablas de Produccion que faltan (contenido de Schema.sql) */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;
IF OBJECT_ID(N'dbo.[user]', N'U') IS NULL
    THROW 50001, 'La tabla dbo.user del sistema actual no existe.', 1;
IF OBJECT_ID(N'dbo.encargado_users', N'U') IS NULL
    THROW 50002, 'La tabla dbo.encargado_users del sistema actual no existe.', 1;

IF OBJECT_ID(N'dbo.production_import', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.production_import (
        id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_production_import PRIMARY KEY,
        kind nvarchar(32) NOT NULL,
        file_name nvarchar(260) NOT NULL,
        imported_at datetimeoffset NOT NULL,
        imported_by_user_id int NOT NULL,
        accepted_rows int NOT NULL,
        rejected_rows int NOT NULL,
        CONSTRAINT FK_production_import_user FOREIGN KEY (imported_by_user_id) REFERENCES dbo.[user](id)
    );
END;

IF OBJECT_ID(N'dbo.production_record', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.production_record (
        id nvarchar(250) NOT NULL CONSTRAINT PK_production_record PRIMARY KEY,
        reception_date_raw nvarchar(4000) NOT NULL,
        reception_date date NULL,
        pys_box nvarchar(4000) NOT NULL,
        processing_box nvarchar(4000) NOT NULL,
        series_or_subseries nvarchar(4000) NOT NULL,
        storage_unit nvarchar(4000) NOT NULL,
        record_type nvarchar(4000) NOT NULL,
        record_number nvarchar(4000) NOT NULL,
        observations nvarchar(4000) NOT NULL,
        additional nvarchar(4000) NOT NULL,
        leader_name nvarchar(4000) NOT NULL,
        assigned_user_id int NULL,
        imported_at datetimeoffset NOT NULL,
        imported_by_user_id int NOT NULL,
        import_batch_id int NOT NULL,
        work_started_at datetimeoffset NULL,
        work_completed_at datetimeoffset NULL,
        work_completed_by_user_id int NULL,
        concurrency_token rowversion NOT NULL,
        CONSTRAINT FK_production_record_import FOREIGN KEY (import_batch_id) REFERENCES dbo.production_import(id),
        CONSTRAINT FK_production_record_importer FOREIGN KEY (imported_by_user_id) REFERENCES dbo.[user](id),
        CONSTRAINT FK_production_record_assigned_user FOREIGN KEY (assigned_user_id) REFERENCES dbo.[user](id),
        CONSTRAINT FK_production_record_completed_by FOREIGN KEY (work_completed_by_user_id) REFERENCES dbo.[user](id)
    );
    CREATE INDEX IX_production_record_assigned_user_id ON dbo.production_record(assigned_user_id);
    CREATE INDEX IX_production_record_work_completed_at ON dbo.production_record(work_completed_at);
    CREATE INDEX IX_production_record_reception_date ON dbo.production_record(reception_date);
END;

IF COL_LENGTH(N'dbo.production_record', N'reception_date_raw') = 500
    ALTER TABLE dbo.production_record ALTER COLUMN reception_date_raw nvarchar(4000) NOT NULL;
IF COL_LENGTH(N'dbo.production_record', N'pys_box') = 500
    ALTER TABLE dbo.production_record ALTER COLUMN pys_box nvarchar(4000) NOT NULL;
IF COL_LENGTH(N'dbo.production_record', N'processing_box') = 500
    ALTER TABLE dbo.production_record ALTER COLUMN processing_box nvarchar(4000) NOT NULL;
IF COL_LENGTH(N'dbo.production_record', N'record_number') = 500
    ALTER TABLE dbo.production_record ALTER COLUMN record_number nvarchar(4000) NOT NULL;
IF COL_LENGTH(N'dbo.production_record', N'leader_name') = 500
    ALTER TABLE dbo.production_record ALTER COLUMN leader_name nvarchar(4000) NOT NULL;

IF OBJECT_ID(N'dbo.production_note', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.production_note (
        id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_production_note PRIMARY KEY,
        reference_id nvarchar(250) NOT NULL,
        kind nvarchar(32) NOT NULL,
        note nvarchar(4000) NOT NULL,
        created_at datetimeoffset NOT NULL,
        created_by_user_id int NOT NULL,
        import_batch_id int NULL,
        CONSTRAINT FK_production_note_user FOREIGN KEY (created_by_user_id) REFERENCES dbo.[user](id),
        CONSTRAINT FK_production_note_import FOREIGN KEY (import_batch_id) REFERENCES dbo.production_import(id)
    );
    CREATE INDEX IX_production_note_reference_created ON dbo.production_note(reference_id, created_at);
END;

IF OBJECT_ID(N'dbo.production_leader_user', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.production_leader_user (
        leader_key nvarchar(250) NOT NULL CONSTRAINT PK_production_leader_user PRIMARY KEY,
        leader_name nvarchar(250) NOT NULL,
        user_id int NOT NULL,
        CONSTRAINT FK_production_leader_user_user FOREIGN KEY (user_id) REFERENCES dbo.[user](id) ON DELETE CASCADE
    );
END;

GO

/* A3. Esquema de auditoria (preparar_esquema_auditoria.sql) */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

IF COL_LENGTH(N'dbo.result', N'deleted_at') IS NULL
    ALTER TABLE dbo.[result] ADD deleted_at datetime2(6) NULL;
IF COL_LENGTH(N'dbo.result_file', N'file_format') IS NULL ALTER TABLE dbo.result_file ADD file_format varchar(16) NULL;
IF COL_LENGTH(N'dbo.result_file', N'dpi_x') IS NULL ALTER TABLE dbo.result_file ADD dpi_x float NULL;
IF COL_LENGTH(N'dbo.result_file', N'dpi_y') IS NULL ALTER TABLE dbo.result_file ADD dpi_y float NULL;
IF COL_LENGTH(N'dbo.result_file', N'has_ocr') IS NULL ALTER TABLE dbo.result_file ADD has_ocr bit NULL;
IF COL_LENGTH(N'dbo.result_file', N'compression') IS NULL ALTER TABLE dbo.result_file ADD compression varchar(64) NULL;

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

IF OBJECT_ID(N'dbo.result_prediction', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.result_prediction', N'result_file_id') IS NULL
BEGIN
    IF OBJECT_ID(N'dbo.result_prediction_legacy', N'U') IS NOT NULL
        THROW 51084, N'Ya existe una tabla historica de predicciones. Revisa ambas antes de continuar.', 1;
    EXEC sys.sp_rename N'dbo.result_prediction', N'result_prediction_legacy';
END;
IF OBJECT_ID(N'dbo.result_duplicate', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.result_duplicate', N'id') IS NULL
BEGIN
    IF OBJECT_ID(N'dbo.result_duplicate_legacy', N'U') IS NOT NULL
        THROW 51085, N'Ya existe una tabla historica de duplicados. Revisa ambas antes de continuar.', 1;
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
GO

/* A4. Empresas y usuarios (tenant/01 + 08): tablas, columnas empresa_id, configuracion y min_dpi */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

IF OBJECT_ID(N'dbo.empresa', N'U') IS NULL
    CREATE TABLE dbo.empresa (
        id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_empresa PRIMARY KEY,
        codigo nvarchar(80) NOT NULL,
        nombre nvarchar(250) NOT NULL,
        is_active bit NOT NULL CONSTRAINT DF_empresa_is_active DEFAULT (1),
        created_at datetime2(6) NOT NULL CONSTRAINT DF_empresa_created_at DEFAULT (sysutcdatetime()),
        CONSTRAINT UQ_empresa_codigo UNIQUE (codigo)
    );

IF COL_LENGTH(N'dbo.[user]', N'is_super_admin') IS NULL
    ALTER TABLE dbo.[user] ADD is_super_admin bit NOT NULL CONSTRAINT DF_user_is_super_admin DEFAULT (0) WITH VALUES;

IF OBJECT_ID(N'dbo.empresa_usuario', N'U') IS NULL
    CREATE TABLE dbo.empresa_usuario (
        empresa_id int NOT NULL,
        user_id int NOT NULL,
        role varchar(50) NOT NULL,
        is_active bit NOT NULL CONSTRAINT DF_empresa_usuario_is_active DEFAULT (1),
        created_at datetime2(6) NOT NULL CONSTRAINT DF_empresa_usuario_created_at DEFAULT (sysutcdatetime()),
        CONSTRAINT PK_empresa_usuario PRIMARY KEY (empresa_id, user_id),
        CONSTRAINT FK_empresa_usuario_empresa FOREIGN KEY (empresa_id) REFERENCES dbo.empresa(id),
        CONSTRAINT FK_empresa_usuario_user FOREIGN KEY (user_id) REFERENCES dbo.[user](id)
    );

IF COL_LENGTH(N'dbo.empresa', N'codigo_visible') IS NULL
BEGIN
    IF EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'UQ_empresa_codigo' AND parent_object_id = OBJECT_ID(N'dbo.empresa'))
        ALTER TABLE dbo.empresa DROP CONSTRAINT UQ_empresa_codigo;
    ALTER TABLE dbo.empresa ALTER COLUMN codigo nvarchar(80) NULL;
    ALTER TABLE dbo.empresa ADD codigo_visible nvarchar(100) NULL;
    EXEC (N'UPDATE dbo.empresa SET codigo_visible = ISNULL([codigo], N''EMP:'' + CONVERT(nvarchar(11), [id]))');
    EXEC (N'ALTER TABLE dbo.empresa ALTER COLUMN codigo_visible nvarchar(100) NOT NULL');
END;
-- Cliente (usuario) asignado al producto.
IF COL_LENGTH(N'dbo.empresa', N'cliente_user_id') IS NULL
BEGIN
    ALTER TABLE dbo.empresa ADD cliente_user_id int NULL;
    EXEC (N'ALTER TABLE dbo.empresa ADD CONSTRAINT FK_empresa_cliente_user FOREIGN KEY (cliente_user_id) REFERENCES dbo.[user](id)');
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.empresa') AND name = N'UX_empresa_codigo_visible')
    EXEC(N'CREATE UNIQUE INDEX UX_empresa_codigo_visible ON dbo.empresa (codigo_visible);');
IF COL_LENGTH(N'dbo.empresa', N'nombre_producto') IS NULL ALTER TABLE dbo.empresa ADD nombre_producto nvarchar(250) NULL;
IF COL_LENGTH(N'dbo.empresa', N'descripcion') IS NULL ALTER TABLE dbo.empresa ADD descripcion nvarchar(1000) NULL;
IF COL_LENGTH(N'dbo.empresa', N'nivel_confianza') IS NULL
    ALTER TABLE dbo.empresa ADD nivel_confianza int NOT NULL CONSTRAINT DF_empresa_nivel_confianza DEFAULT (60) WITH VALUES;
IF COL_LENGTH(N'dbo.empresa', N'min_dpi') IS NULL ALTER TABLE dbo.empresa ADD min_dpi int NULL;
-- En la base de la otra aplicacion nivel_confianza es NULL: la API lo lee como int obligatorio.
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.empresa') AND name = N'nivel_confianza' AND is_nullable = 1)
BEGIN
    EXEC (N'UPDATE dbo.empresa SET nivel_confianza = 60 WHERE nivel_confianza IS NULL');
    EXEC (N'ALTER TABLE dbo.empresa ALTER COLUMN nivel_confianza int NOT NULL');
END;
IF NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.empresa')
               AND parent_column_id = COLUMNPROPERTYEX(OBJECT_ID(N'dbo.empresa'), N'nivel_confianza', 'ColumnId'))
    EXEC (N'ALTER TABLE dbo.empresa ADD CONSTRAINT DF_empresa_nivel_confianza DEFAULT (60) FOR nivel_confianza');

-- Columna empresa_id (NULL por ahora) en todas las tablas que la usan.
DECLARE @t sysname, @s nvarchar(max);
DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT n FROM (VALUES
    (N'encargado_users'), (N'production_import'), (N'production_record'), (N'production_note'), (N'production_leader_user'),
    (N'result'), (N'result_file'), (N'result_item'), (N'result_status'), (N'result_prediction'), (N'result_duplicate'),
    (N'activity_event')) v(n);
OPEN c; FETCH NEXT FROM c INTO @t;
WHILE @@FETCH_STATUS = 0
BEGIN
    IF OBJECT_ID(N'dbo.' + QUOTENAME(@t), N'U') IS NOT NULL AND COL_LENGTH(N'dbo.' + @t, N'empresa_id') IS NULL
    BEGIN SET @s = N'ALTER TABLE dbo.' + QUOTENAME(@t) + N' ADD empresa_id int NULL;'; EXEC (@s); END
    FETCH NEXT FROM c INTO @t;
END
CLOSE c; DEALLOCATE c;

-- Columnas de trazabilidad en activity_event (tenant/11)
IF COL_LENGTH(N'dbo.activity_event', N'box_code') IS NULL ALTER TABLE dbo.activity_event ADD box_code nvarchar(250) NULL;
IF COL_LENGTH(N'dbo.activity_event', N'production_record_id') IS NULL ALTER TABLE dbo.activity_event ADD production_record_id nvarchar(250) NULL;
GO

/* A5. Empresa inicial, super administrador, membresias y relleno de empresa_id (tenant/02) */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

DECLARE @e int = (SELECT empresa_id FROM #cfg);
IF @e IS NULL AND (SELECT COUNT(*) FROM dbo.empresa) = 1 SET @e = (SELECT TOP (1) id FROM dbo.empresa);
IF @e IS NULL AND (SELECT COUNT(*) FROM dbo.empresa) > 1
    THROW 51005, N'Hay varias empresas: pon el id en #cfg.empresa_id.', 1;
IF @e IS NULL
BEGIN
    IF COL_LENGTH(N'dbo.empresa', N'codigo') IS NOT NULL
        EXEC (N'INSERT dbo.empresa (codigo, codigo_visible, nombre) SELECT empresa_codigo, empresa_codigo, empresa_nombre FROM #cfg');
    ELSE
        EXEC (N'INSERT dbo.empresa (codigo_visible, nombre) SELECT empresa_codigo, empresa_nombre FROM #cfg');
    SET @e = SCOPE_IDENTITY();
END
IF NOT EXISTS (SELECT 1 FROM dbo.empresa WHERE id = @e) THROW 51005, N'#cfg.empresa_id no existe en dbo.empresa.', 1;
UPDATE #cfg SET empresa_id = @e;

UPDATE u SET is_super_admin = 1 FROM dbo.[user] u WHERE u.username = (SELECT super_admin FROM #cfg) COLLATE DATABASE_DEFAULT AND u.is_active = 1;
IF @@ROWCOUNT = 0 THROW 51007, N'La cuenta de #cfg.super_admin no existe o esta inactiva.', 1;

INSERT dbo.empresa_usuario (empresa_id, user_id, role)
SELECT @e, u.id, CASE WHEN u.is_admin = 1 OR LOWER(u.role) IN ('admin', 'encargado', 'manager') THEN 'admin' ELSE 'user' END
FROM dbo.[user] u
WHERE NOT EXISTS (SELECT 1 FROM dbo.empresa_usuario eu WHERE eu.empresa_id = @e AND eu.user_id = u.id);

-- Relleno de empresa_id por lotes
DECLARE @t sysname, @s nvarchar(max), @rows int;
DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT n FROM (VALUES
    (N'encargado_users'), (N'production_import'), (N'production_record'), (N'production_note'), (N'production_leader_user'),
    (N'result'), (N'result_file'), (N'result_item'), (N'result_status'), (N'result_prediction'), (N'result_duplicate'),
    (N'activity_event')) v(n);
OPEN c; FETCH NEXT FROM c INTO @t;
WHILE @@FETCH_STATUS = 0
BEGIN
    IF OBJECT_ID(N'dbo.' + QUOTENAME(@t), N'U') IS NOT NULL AND COL_LENGTH(N'dbo.' + @t, N'empresa_id') IS NOT NULL
    BEGIN
        SET @rows = 1;
        WHILE @rows > 0
        BEGIN
            SET @s = N'UPDATE TOP (5000) dbo.' + QUOTENAME(@t) + N' SET empresa_id = @e WHERE empresa_id IS NULL; SET @rows = @@ROWCOUNT;';
            EXEC sys.sp_executesql @s, N'@e int, @rows int OUTPUT', @e, @rows OUTPUT;
        END
    END
    FETCH NEXT FROM c INTO @t;
END
CLOSE c; DEALLOCATE c;
PRINT N'Empresa por defecto: ' + CAST(@e AS nvarchar(20));
GO

/* A6. Endurecer empresa_id en las tablas de la otra aplicacion (tenant/04; las production_* se rehacen en la conversion),
       rol unico Administrador (tenant/09), umbral DPI e indice de actividad (tenant/11) */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

DECLARE @t sysname, @s nvarchar(max), @fk sysname, @ix sysname;
DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT n FROM (VALUES
    (N'encargado_users'), (N'result'), (N'result_file'), (N'result_item'), (N'result_status'),
    (N'result_prediction'), (N'result_duplicate'), (N'activity_event')) v(n);
OPEN c; FETCH NEXT FROM c INTO @t;
WHILE @@FETCH_STATUS = 0
BEGIN
    IF OBJECT_ID(N'dbo.' + QUOTENAME(@t), N'U') IS NOT NULL
    BEGIN
        SET @fk = N'FK_' + @t + N'_empresa'; SET @ix = N'IX_' + @t + N'_empresa_id';
        SET @s = N'IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N''dbo.' + @t + N''')'
            + N' AND referenced_object_id = OBJECT_ID(N''dbo.empresa'') AND name = N''' + @fk + N''')'
            + N' ALTER TABLE dbo.' + QUOTENAME(@t) + N' WITH CHECK ADD CONSTRAINT ' + QUOTENAME(@fk) + N' FOREIGN KEY (empresa_id) REFERENCES dbo.empresa(id);'
            + N' IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N''dbo.' + @t + N''') AND name = N''empresa_id'' AND is_nullable = 1'
            + N' AND NOT EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c2 ON c2.object_id = ic.object_id AND c2.column_id = ic.column_id WHERE ic.object_id = OBJECT_ID(N''dbo.' + @t + N''') AND c2.name = N''empresa_id''))'
            + N' ALTER TABLE dbo.' + QUOTENAME(@t) + N' ALTER COLUMN empresa_id int NOT NULL;'
            + N' IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N''dbo.' + @t + N''') AND name = N''' + @ix + N''')'
            + N' CREATE INDEX ' + QUOTENAME(@ix) + N' ON dbo.' + QUOTENAME(@t) + N'(empresa_id);';
        EXEC (@s);
    END
    FETCH NEXT FROM c INTO @t;
END
CLOSE c; DEALLOCATE c;

UPDATE dbo.empresa_usuario SET role = 'admin' WHERE LOWER(LTRIM(RTRIM(role))) IN ('encargado', 'manager');
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.empresa_usuario') AND name = N'CK_empresa_usuario_role')
    ALTER TABLE dbo.empresa_usuario DROP CONSTRAINT CK_empresa_usuario_role;
ALTER TABLE dbo.empresa_usuario WITH CHECK ADD CONSTRAINT CK_empresa_usuario_role CHECK (role IN ('admin', 'user'));

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.empresa') AND name = N'CK_empresa_min_dpi')
    ALTER TABLE dbo.empresa WITH CHECK ADD CONSTRAINT CK_empresa_min_dpi CHECK (min_dpi IS NULL OR min_dpi >= 0);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.activity_event') AND name = N'IX_activity_event_empresa_box_action')
    EXEC (N'CREATE INDEX IX_activity_event_empresa_box_action ON dbo.activity_event(empresa_id, box_code, action, occurred_at)');
PRINT N'Prerrequisitos de tenant y calidad listos. Sigue la conversion a la arquitectura DBML.';
GO

/* 2. Renombrar tablas viejas a *_old (y sus constraints) y quitar la vista vieja */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

IF OBJECT_ID(N'dbo.production_load_evidence', N'V') IS NOT NULL DROP VIEW dbo.production_load_evidence;

IF OBJECT_ID('tempdb..#ren') IS NOT NULL DROP TABLE #ren;
CREATE TABLE #ren (ord int NOT NULL, cmd nvarchar(600) NOT NULL);

INSERT #ren (ord, cmd)
SELECT 1, N'EXEC sp_rename N''dbo.' + QUOTENAME(o.name) + N''', N''' + o.name + N'_old'', N''OBJECT'';'
FROM sys.objects o
JOIN (VALUES (N'production_import'), (N'production_record'), (N'production_assignment_history'), (N'production_note'),
             (N'production_leader_user'), (N'production_file_link'), (N'production_record_result')) v(n)
  ON o.parent_object_id = OBJECT_ID(N'dbo.' + v.n)
WHERE o.type IN ('PK', 'F', 'UQ', 'C');

INSERT #ren (ord, cmd)
SELECT 2, N'EXEC sp_rename N''dbo.' + v.n + N''', N''' + v.n + N'_old'';'
FROM (VALUES (N'production_import'), (N'production_record'), (N'production_assignment_history'), (N'production_note'),
             (N'production_leader_user'), (N'production_file_link'), (N'production_record_result')) v(n)
WHERE OBJECT_ID(N'dbo.' + v.n, N'U') IS NOT NULL;

DECLARE @cmd nvarchar(600);
DECLARE r CURSOR LOCAL FAST_FORWARD FOR SELECT cmd FROM #ren ORDER BY ord, cmd;
OPEN r; FETCH NEXT FROM r INTO @cmd;
WHILE @@FETCH_STATUS = 0 BEGIN EXEC (@cmd); FETCH NEXT FROM r INTO @cmd; END
CLOSE r; DEALLOCATE r;
PRINT N'Tablas viejas renombradas a *_old.';
GO

/* 3. Normalizar las *_old */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

IF COL_LENGTH(N'dbo.production_import_old', N'empresa_id') IS NULL
    EXEC (N'ALTER TABLE dbo.production_import_old ADD empresa_id int NULL');

IF COL_LENGTH(N'dbo.production_record_old', N'empresa_id') IS NULL
    EXEC (N'ALTER TABLE dbo.production_record_old ADD empresa_id int NULL');
IF COL_LENGTH(N'dbo.production_record_old', N'assigned_at') IS NULL
    EXEC (N'ALTER TABLE dbo.production_record_old ADD assigned_at datetimeoffset NULL');
IF COL_LENGTH(N'dbo.production_record_old', N'work_opened_at') IS NULL
    EXEC (N'ALTER TABLE dbo.production_record_old ADD work_opened_at datetimeoffset NULL');
IF COL_LENGTH(N'dbo.production_record_old', N'work_opened_by_user_id') IS NULL
    EXEC (N'ALTER TABLE dbo.production_record_old ADD work_opened_by_user_id int NULL');
IF COL_LENGTH(N'dbo.production_record_old', N'coordinator_user_id') IS NULL
    EXEC (N'ALTER TABLE dbo.production_record_old ADD coordinator_user_id int NULL');
IF COL_LENGTH(N'dbo.production_record_old', N'coordinator_assigned_at') IS NULL
    EXEC (N'ALTER TABLE dbo.production_record_old ADD coordinator_assigned_at datetimeoffset NULL');
IF COL_LENGTH(N'dbo.production_record_old', N'coordinator_assigned_by_user_id') IS NULL
    EXEC (N'ALTER TABLE dbo.production_record_old ADD coordinator_assigned_by_user_id int NULL');

IF OBJECT_ID(N'dbo.production_assignment_history_old', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.production_assignment_history_old (
        id bigint NOT NULL, empresa_id int NULL, production_record_id nvarchar(250) NOT NULL,
        changed_by_user_id int NOT NULL, new_assigned_user_id int NOT NULL,
        changed_at_utc datetimeoffset NOT NULL, observation nvarchar(500) NULL);
END
ELSE IF COL_LENGTH(N'dbo.production_assignment_history_old', N'empresa_id') IS NULL
BEGIN
    EXEC (N'ALTER TABLE dbo.production_assignment_history_old ADD empresa_id int NULL');
END

IF COL_LENGTH(N'dbo.production_note_old', N'empresa_id') IS NULL
    EXEC (N'ALTER TABLE dbo.production_note_old ADD empresa_id int NULL');

IF COL_LENGTH(N'dbo.production_leader_user_old', N'empresa_id') IS NULL
    EXEC (N'ALTER TABLE dbo.production_leader_user_old ADD empresa_id int NULL');

IF OBJECT_ID(N'dbo.production_file_link_old', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.production_file_link_old (
        empresa_id int NULL, result_file_id int NOT NULL, production_record_id nvarchar(250) NOT NULL,
        linked_by_user_id int NOT NULL);
END
ELSE IF COL_LENGTH(N'dbo.production_file_link_old', N'empresa_id') IS NULL
BEGIN
    EXEC (N'ALTER TABLE dbo.production_file_link_old ADD empresa_id int NULL');
END
GO

/* 4. Completar empresa_id y validar que todo cabe */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

DECLARE @e int = (SELECT empresa_id FROM #cfg);
UPDATE dbo.production_import_old        SET empresa_id = @e WHERE empresa_id IS NULL;
UPDATE dbo.production_record_old        SET empresa_id = @e WHERE empresa_id IS NULL;
UPDATE dbo.production_assignment_history_old SET empresa_id = @e WHERE empresa_id IS NULL;
UPDATE dbo.production_note_old          SET empresa_id = @e WHERE empresa_id IS NULL;
UPDATE dbo.production_leader_user_old   SET empresa_id = @e WHERE empresa_id IS NULL;
UPDATE dbo.production_file_link_old     SET empresa_id = @e WHERE empresa_id IS NULL;

DECLARE @m nvarchar(max) = N'';
SELECT @m = @m + v.col + N' (' + CAST(v.n AS nvarchar(20)) + N' filas); '
FROM (
    SELECT N'production_import.kind > 16' AS col, COUNT(*) AS n FROM dbo.production_import_old WHERE LEN(kind) > 16
    UNION ALL SELECT N'production_record.processing_box > 50',     COUNT(*) FROM dbo.production_record_old WHERE LEN(TRIM(processing_box)) > 50
    UNION ALL SELECT N'production_record.pys_box > 50',            COUNT(*) FROM dbo.production_record_old WHERE LEN(TRIM(pys_box)) > 50
    UNION ALL SELECT N'production_record.id > 100',                COUNT(*) FROM dbo.production_record_old WHERE LEN(id) > 100
    UNION ALL SELECT N'production_record.series_or_subseries > 250', COUNT(*) FROM dbo.production_record_old WHERE LEN(series_or_subseries) > 250
    UNION ALL SELECT N'production_record.storage_unit > 250',      COUNT(*) FROM dbo.production_record_old WHERE LEN(storage_unit) > 250
    UNION ALL SELECT N'production_record.record_type > 50',        COUNT(*) FROM dbo.production_record_old WHERE LEN(record_type) > 50
    UNION ALL SELECT N'production_record.record_number > 50',      COUNT(*) FROM dbo.production_record_old WHERE LEN(record_number) > 50
    UNION ALL SELECT N'production_record.observations > 2000',     COUNT(*) FROM dbo.production_record_old WHERE LEN(observations) > 2000
    UNION ALL SELECT N'production_record.additional > 2000',       COUNT(*) FROM dbo.production_record_old WHERE LEN(additional) > 2000
    UNION ALL SELECT N'production_record.leader_name > 200',       COUNT(*) FROM dbo.production_record_old WHERE LEN(leader_name) > 200
    UNION ALL SELECT N'production_note.note > 2000',              COUNT(*) FROM dbo.production_note_old WHERE LEN(note) > 2000
    UNION ALL SELECT N'production_note.reference_id > 100',       COUNT(*) FROM dbo.production_note_old WHERE LEN(reference_id) > 100
    UNION ALL SELECT N'production_leader_user.leader_key > 200',  COUNT(*) FROM dbo.production_leader_user_old WHERE LEN(leader_key) > 200
) v WHERE v.n > 0;
IF @m <> N'' BEGIN SET @m = LEFT(N'Hay datos que no caben en el tamaño nuevo: ' + @m, 2000); THROW 51010, @m, 1; END

DECLARE @conf int = (SELECT COUNT(*) FROM (
    SELECT empresa_id, TRIM(processing_box) AS caja FROM dbo.production_record_old
    GROUP BY empresa_id, TRIM(processing_box) HAVING COUNT(DISTINCT TRIM(pys_box)) > 1) x);
IF @conf > 0 THROW 51011, N'Hay cajas con mas de un pys_box. El supuesto del DBML no se cumple: pys_box debe quedarse en production_record.', 1;

IF EXISTS (SELECT 1 FROM dbo.production_leader_user_old GROUP BY empresa_id, user_id HAVING COUNT(*) > 1)
    THROW 51012, N'Hay usuarios con mas de un leader_key en production_leader_user: empresa_usuario.leader_key admite uno solo.', 1;
PRINT N'Validaciones OK.';
GO

/* 5. Crear las 5 tablas nuevas */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

CREATE TABLE dbo.production_import (
    id                  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_production_import PRIMARY KEY,
    empresa_id          int NOT NULL CONSTRAINT FK_production_import_empresa REFERENCES dbo.empresa(id),
    kind                varchar(16) NOT NULL,
    file_name           nvarchar(260) NOT NULL,
    imported_at         datetimeoffset(3) NOT NULL,
    imported_by_user_id int NOT NULL CONSTRAINT FK_production_import_user REFERENCES dbo.[user](id),
    accepted_rows       int NOT NULL,
    rejected_rows       int NOT NULL
);
CREATE INDEX ix_production_import_empresa_at ON dbo.production_import (empresa_id, imported_at);

CREATE TABLE dbo.production_box (
    id         int IDENTITY(1,1) NOT NULL CONSTRAINT PK_production_box PRIMARY KEY,
    empresa_id int NOT NULL CONSTRAINT FK_production_box_empresa REFERENCES dbo.empresa(id),
    codigo     nvarchar(50) NOT NULL,
    pys_box    nvarchar(50) NOT NULL CONSTRAINT DF_production_box_pys DEFAULT (N''),
    CONSTRAINT UX_production_box_codigo UNIQUE (empresa_id, codigo)
);

CREATE TABLE dbo.production_record (
    id                        bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_production_record PRIMARY KEY,
    empresa_id                int NOT NULL CONSTRAINT FK_production_record_empresa REFERENCES dbo.empresa(id),
    codigo                    nvarchar(100) NOT NULL,
    box_id                    int NOT NULL CONSTRAINT FK_production_record_box REFERENCES dbo.production_box(id),
    import_id                 int NOT NULL CONSTRAINT FK_production_record_import REFERENCES dbo.production_import(id),
    reception_date            date NULL,
    reception_date_raw        nvarchar(50) NULL,
    series_or_subseries       nvarchar(250) NOT NULL CONSTRAINT DF_pr_series  DEFAULT (N''),
    storage_unit              nvarchar(250) NOT NULL CONSTRAINT DF_pr_storage DEFAULT (N''),
    record_type               nvarchar(50)  NOT NULL CONSTRAINT DF_pr_type    DEFAULT (N''),
    record_number             nvarchar(50)  NOT NULL CONSTRAINT DF_pr_number  DEFAULT (N''),
    observations              nvarchar(2000) NOT NULL CONSTRAINT DF_pr_obs    DEFAULT (N''),
    additional                nvarchar(2000) NOT NULL CONSTRAINT DF_pr_add    DEFAULT (N''),
    leader_name               nvarchar(200) NOT NULL CONSTRAINT DF_pr_leader  DEFAULT (N''),
    coordinator_user_id             int NULL CONSTRAINT FK_production_record_coordinator REFERENCES dbo.[user](id),
    coordinator_assigned_at         datetimeoffset(3) NULL,
    coordinator_assigned_by_user_id int NULL CONSTRAINT FK_production_record_coordinator_by REFERENCES dbo.[user](id),
    assigned_user_id          int NULL CONSTRAINT FK_production_record_assigned_user REFERENCES dbo.[user](id),
    assigned_at               datetimeoffset(3) NULL,
    work_opened_at            datetimeoffset(3) NULL,
    work_opened_by_user_id    int NULL CONSTRAINT FK_production_record_opened_by REFERENCES dbo.[user](id),
    work_started_at           datetimeoffset(3) NULL,
    work_completed_at         datetimeoffset(3) NULL,
    work_completed_by_user_id int NULL CONSTRAINT FK_production_record_completed_by REFERENCES dbo.[user](id),
    es_asignado   AS CAST(CASE WHEN assigned_user_id IS NULL THEN 0 ELSE 1 END AS bit) PERSISTED NOT NULL,
    es_abierto    AS CAST(CASE WHEN work_opened_at   IS NULL THEN 0 ELSE 1 END AS bit) PERSISTED NOT NULL,
    es_iniciado   AS CAST(CASE WHEN work_started_at  IS NULL THEN 0 ELSE 1 END AS bit) PERSISTED NOT NULL,
    es_completado AS CAST(CASE WHEN work_completed_at IS NULL THEN 0 ELSE 1 END AS bit) PERSISTED NOT NULL,
    concurrency_token         rowversion NOT NULL,
    CONSTRAINT UX_production_record_codigo UNIQUE (empresa_id, codigo)
);
CREATE INDEX ix_production_record_box    ON dbo.production_record (box_id);
CREATE INDEX ix_production_record_import ON dbo.production_record (import_id);
CREATE INDEX ix_production_record_panel  ON dbo.production_record (empresa_id, assigned_user_id, es_completado)
    WHERE assigned_user_id IS NOT NULL;
CREATE INDEX ix_production_record_coordinator ON dbo.production_record (empresa_id, coordinator_user_id)
    WHERE coordinator_user_id IS NOT NULL;

CREATE TABLE dbo.production_file_link (
    result_file_id   int NOT NULL CONSTRAINT PK_production_file_link PRIMARY KEY
                         CONSTRAINT FK_production_file_link_file REFERENCES dbo.result_file(id) ON DELETE CASCADE,
    record_id        bigint NULL CONSTRAINT FK_production_file_link_record REFERENCES dbo.production_record(id),
    box_id           int NULL    CONSTRAINT FK_production_file_link_box    REFERENCES dbo.production_box(id),
    es_manual        bit NOT NULL CONSTRAINT DF_production_file_link_manual DEFAULT (0),
    linked_by_user_id int NULL CONSTRAINT FK_production_file_link_user REFERENCES dbo.[user](id),
    dpi_ok_by        int NULL CONSTRAINT FK_production_file_link_dpi_user REFERENCES dbo.[user](id),
    dpi_ok_at        datetimeoffset(3) NULL,
    dpi_ok_motivo    nvarchar(500) NULL,
    CONSTRAINT CK_production_file_link_destino CHECK ((record_id IS NULL AND box_id IS NOT NULL) OR (record_id IS NOT NULL AND box_id IS NULL))
);
CREATE INDEX ix_production_file_link_record ON dbo.production_file_link (record_id) WHERE record_id IS NOT NULL;
CREATE INDEX ix_production_file_link_box    ON dbo.production_file_link (box_id)    WHERE box_id IS NOT NULL;

CREATE TABLE dbo.production_event (
    id             bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_production_event PRIMARY KEY,
    empresa_id     int NOT NULL CONSTRAINT FK_production_event_empresa REFERENCES dbo.empresa(id),
    record_id      bigint NULL CONSTRAINT FK_production_event_record REFERENCES dbo.production_record(id),
    codigo         nvarchar(100) NULL,
    [at]           datetimeoffset(3) NOT NULL,
    user_id        int NOT NULL CONSTRAINT FK_production_event_user REFERENCES dbo.[user](id),
    target_user_id int NULL CONSTRAINT FK_production_event_target REFERENCES dbo.[user](id),
    [text]         nvarchar(2000) NULL,
    es_faltante    bit NOT NULL CONSTRAINT DF_production_event_faltante DEFAULT (0),
    CONSTRAINT CK_production_event_ref CHECK (record_id IS NOT NULL OR codigo IS NOT NULL)
);
CREATE INDEX ix_production_event_record ON dbo.production_event (record_id, [at]);
CREATE INDEX ix_production_event_codigo ON dbo.production_event (empresa_id, codigo) WHERE record_id IS NULL;
PRINT N'Tablas nuevas creadas.';
GO

/* 6. Copiar datos: import -> box -> record -> event -> vinculos manuales */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

SET IDENTITY_INSERT dbo.production_import ON;
INSERT dbo.production_import (id, empresa_id, kind, file_name, imported_at, imported_by_user_id, accepted_rows, rejected_rows)
SELECT id, empresa_id, kind, file_name, imported_at, imported_by_user_id, accepted_rows, rejected_rows
FROM dbo.production_import_old;
SET IDENTITY_INSERT dbo.production_import OFF;

INSERT dbo.production_box (empresa_id, codigo, pys_box)
SELECT empresa_id, TRIM(processing_box), MAX(TRIM(pys_box))
FROM dbo.production_record_old
GROUP BY empresa_id, TRIM(processing_box);

INSERT dbo.production_record
    (empresa_id, codigo, box_id, import_id, reception_date, reception_date_raw, series_or_subseries, storage_unit,
     record_type, record_number, observations, additional, leader_name,
     coordinator_user_id, coordinator_assigned_at, coordinator_assigned_by_user_id,
     assigned_user_id, assigned_at, work_opened_at, work_opened_by_user_id, work_started_at, work_completed_at,
     work_completed_by_user_id)
SELECT o.empresa_id, o.id, b.id, o.import_batch_id, o.reception_date,
       CASE WHEN o.reception_date IS NULL THEN LEFT(NULLIF(o.reception_date_raw, N''), 50) END,
       o.series_or_subseries, o.storage_unit, o.record_type, o.record_number, o.observations, o.additional, o.leader_name,
       o.coordinator_user_id, o.coordinator_assigned_at, o.coordinator_assigned_by_user_id,
       o.assigned_user_id, o.assigned_at, o.work_opened_at, o.work_opened_by_user_id,
       o.work_started_at, o.work_completed_at, o.work_completed_by_user_id
FROM dbo.production_record_old o
JOIN dbo.production_box b ON b.empresa_id = o.empresa_id AND b.codigo = TRIM(o.processing_box)
ORDER BY o.import_batch_id, o.id;

INSERT dbo.production_event (empresa_id, record_id, codigo, [at], user_id, target_user_id, [text], es_faltante)
SELECT r.empresa_id, r.id, NULL, h.changed_at_utc, h.changed_by_user_id, h.new_assigned_user_id, h.observation, 0
FROM dbo.production_assignment_history_old h
JOIN dbo.production_record r ON r.empresa_id = h.empresa_id AND r.codigo = h.production_record_id
ORDER BY h.changed_at_utc, h.id;

INSERT dbo.production_event (empresa_id, record_id, codigo, [at], user_id, target_user_id, [text], es_faltante)
SELECT n.empresa_id, r.id, CASE WHEN r.id IS NULL THEN n.reference_id END, n.created_at, n.created_by_user_id, NULL,
       n.note, CASE WHEN n.kind = N'Missing' THEN 1 ELSE 0 END
FROM dbo.production_note_old n
LEFT JOIN dbo.production_record r ON r.empresa_id = n.empresa_id AND r.codigo = n.reference_id
ORDER BY n.created_at, n.id;

UPDATE r SET assigned_at = x.[at]
FROM dbo.production_record r
CROSS APPLY (SELECT TOP (1) e.[at] FROM dbo.production_event e
             WHERE e.record_id = r.id AND e.target_user_id IS NOT NULL ORDER BY e.[at] DESC, e.id DESC) x
WHERE r.assigned_user_id IS NOT NULL AND r.assigned_at IS NULL;

INSERT dbo.production_file_link (result_file_id, record_id, box_id, es_manual, linked_by_user_id)
SELECT l.result_file_id, r.id, NULL, 1, l.linked_by_user_id
FROM dbo.production_file_link_old l
JOIN dbo.production_record r ON r.empresa_id = l.empresa_id AND r.codigo = l.production_record_id
JOIN dbo.result_file f ON f.id = l.result_file_id;

PRINT N'Datos copiados: imports, cajas, expedientes, eventos, vinculos manuales.';
GO

/* 7. Vinculos AUTOMATICOS (lo que calculaba la vista production_load_evidence).
      Prioridad: ID explicito del JSON > nombre de archivo > collection_id; a igualdad, expediente antes que caja. */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

IF OBJECT_ID('tempdb..#fuentes') IS NOT NULL DROP TABLE #fuentes;
CREATE TABLE #fuentes (empresa_id int NOT NULL, file_id int NOT NULL, valor nvarchar(4000) NOT NULL,
                       es_archivo bit NOT NULL, explicito bit NOT NULL, prio int NOT NULL);

INSERT #fuentes (empresa_id, file_id, valor, es_archivo, explicito, prio)
SELECT f.empresa_id, f.id, f.filename, 1, 0, 2
FROM dbo.result_file f JOIN dbo.result r ON r.id = f.result_id AND r.deleted_at IS NULL;

INSERT #fuentes (empresa_id, file_id, valor, es_archivo, explicito, prio)
SELECT f.empresa_id, f.id, r.collection_id, 0, 0, 3
FROM dbo.result_file f JOIN dbo.result r ON r.id = f.result_id AND r.deleted_at IS NULL;

IF (SELECT usar_json FROM #cfg) = 1 AND OBJECT_ID(N'dbo.result_item', N'U') IS NOT NULL
BEGIN
    INSERT #fuentes (empresa_id, file_id, valor, es_archivo, explicito, prio)
    SELECT f.empresa_id, f.id, v.valor, v.es_archivo, v.explicito, CASE WHEN v.explicito = 1 THEN 1 ELSE 2 END
    FROM (SELECT result_file_id, MIN(id) AS id FROM dbo.result_item WHERE result_file_id IS NOT NULL GROUP BY result_file_id) fi
    JOIN dbo.result_item it ON it.id = fi.id
    JOIN dbo.result_file f ON f.id = it.result_file_id
    JOIN dbo.result r ON r.id = f.result_id AND r.deleted_at IS NULL
    CROSS APPLY OPENJSON(CASE WHEN ISJSON(it.[data]) = 1 THEN it.[data] ELSE N'{}' END)
        WITH (filename nvarchar(4000), nombre_archivo nvarchar(4000), production_record_id nvarchar(4000)) j
    CROSS APPLY (VALUES (j.filename, 1, 0), (j.nombre_archivo, 1, 0), (j.production_record_id, 0, 1)) v(valor, es_archivo, explicito)
    WHERE v.valor IS NOT NULL;
END

;WITH Ref AS (
    SELECT s.empresa_id, s.file_id, s.prio,
           CASE WHEN tipo.es_caja = 1 THEN N'Caja PROC' ELSE N'ID' END AS tipo_vinculo,
           NULLIF(TRIM(CASE
               WHEN tipo.es_caja = 1 AND SUBSTRING(prefijo.nombre, 5, 1) IN (N'_', N'-', N' ') THEN SUBSTRING(prefijo.nombre, 6, 4000)
               WHEN tipo.es_caja = 1 THEN SUBSTRING(prefijo.nombre, 5, 4000)
               ELSE prefijo.nombre
           END), N'') AS referencia
    FROM #fuentes s
    CROSS APPLY (VALUES (TRIM(REPLACE(s.valor, N'\', N'/')))) ruta(valor)
    CROSS APPLY (VALUES (CASE WHEN s.es_archivo = 1
        THEN RIGHT(ruta.valor, CHARINDEX(N'/', REVERSE(ruta.valor) + N'/') - 1) ELSE TRIM(s.valor) END)) archivo(nombre)
    CROSS APPLY (VALUES (CHARINDEX(N'.', REVERSE(archivo.nombre)))) ext(posicion)
    CROSS APPLY (VALUES (CASE WHEN s.es_archivo = 1 AND ext.posicion > 1 AND ext.posicion < LEN(archivo.nombre)
        THEN LEFT(archivo.nombre, LEN(archivo.nombre) - ext.posicion) ELSE archivo.nombre END)) base(nombre)
    CROSS APPLY (VALUES (PATINDEX(N'%[_][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][_][0-9][0-9][0-9][0-9][0-9][0-9]%',
                 COALESCE(base.nombre, N'') COLLATE Latin1_General_100_BIN2))) fecha(posicion)
    CROSS APPLY (VALUES (CASE WHEN s.explicito = 0 AND fecha.posicion > 0
        THEN LEFT(base.nombre, fecha.posicion - 1) ELSE base.nombre END)) prefijo(nombre)
    CROSS APPLY (VALUES (CASE WHEN s.explicito = 0 AND UPPER(LEFT(prefijo.nombre, 4)) = N'CAJA' THEN 1 ELSE 0 END)) tipo(es_caja)
),
Cand AS (
    SELECT c.file_id, c.prio, 0 AS orden, pr.id AS record_id, CAST(NULL AS int) AS box_id
    FROM Ref c
    JOIN dbo.production_record pr ON c.tipo_vinculo = N'ID' AND pr.empresa_id = c.empresa_id
         AND pr.codigo COLLATE Latin1_General_100_BIN2 = c.referencia COLLATE Latin1_General_100_BIN2
    UNION ALL
    SELECT c.file_id, c.prio, 1, NULL, b.id
    FROM Ref c
    JOIN dbo.production_box b ON c.tipo_vinculo = N'Caja PROC' AND b.empresa_id = c.empresa_id
         AND b.codigo COLLATE Latin1_General_100_BIN2 = c.referencia COLLATE Latin1_General_100_BIN2
),
Mejor AS (
    SELECT file_id, record_id, box_id, ROW_NUMBER() OVER (PARTITION BY file_id ORDER BY prio, orden) AS rn FROM Cand
)
INSERT dbo.production_file_link (result_file_id, record_id, box_id, es_manual)
SELECT m.file_id, m.record_id, m.box_id, 0
FROM Mejor m
WHERE m.rn = 1 AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link x WHERE x.result_file_id = m.file_id);

DECLARE @auto int = @@ROWCOUNT;
PRINT N'Vinculos automaticos creados: ' + CAST(@auto AS nvarchar(20));
GO

/* 8. Aprobacion DPI: result_file.dpi_approved_* -> production_file_link.dpi_ok_* */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

IF COL_LENGTH(N'dbo.result_file', N'dpi_approved_at_utc') IS NOT NULL
   AND COL_LENGTH(N'dbo.result_file', N'dpi_approved_by_user_id') IS NOT NULL
   AND COL_LENGTH(N'dbo.result_file', N'dpi_approval_reason') IS NOT NULL
BEGIN
    DECLARE @sin int;
    EXEC sp_executesql
        N'SELECT @n = COUNT(*) FROM dbo.result_file f
          WHERE (f.dpi_approved_at_utc IS NOT NULL OR f.dpi_approved_by_user_id IS NOT NULL OR f.dpi_approval_reason IS NOT NULL)
            AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WHERE l.result_file_id = f.id)',
        N'@n int OUTPUT', @n = @sin OUTPUT;
    IF @sin > 0 AND (SELECT permitir_perdida_dpi FROM #cfg) = 0
    BEGIN
        DECLARE @msg nvarchar(300) = N'Hay ' + CAST(@sin AS nvarchar(20)) + N' archivos con aprobacion DPI que no quedaron vinculados: se perderian. Deja las columnas dpi_* en result_file (quitar_dpi = 0) o pon permitir_perdida_dpi = 1.';
        THROW 51020, @msg, 1;
    END

    EXEC (N'UPDATE l SET dpi_ok_by = f.dpi_approved_by_user_id, dpi_ok_at = f.dpi_approved_at_utc, dpi_ok_motivo = LEFT(f.dpi_approval_reason, 500)
            FROM dbo.production_file_link l JOIN dbo.result_file f ON f.id = l.result_file_id
            WHERE f.dpi_approved_at_utc IS NOT NULL OR f.dpi_approved_by_user_id IS NOT NULL OR f.dpi_approval_reason IS NOT NULL');

    IF (SELECT quitar_dpi FROM #cfg) = 1
    BEGIN
        IF OBJECT_ID('tempdb..#drp') IS NOT NULL DROP TABLE #drp;
        CREATE TABLE #drp (ord int NOT NULL, cmd nvarchar(600) NOT NULL);
        INSERT #drp (ord, cmd)
        SELECT 1, N'ALTER TABLE dbo.result_file DROP CONSTRAINT ' + QUOTENAME(dc.name)
        FROM sys.default_constraints dc JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
        WHERE dc.parent_object_id = OBJECT_ID(N'dbo.result_file')
          AND c.name IN (N'dpi_approved_at_utc', N'dpi_approved_by_user_id', N'dpi_approval_reason');
        INSERT #drp (ord, cmd)
        SELECT DISTINCT 1, N'ALTER TABLE dbo.result_file DROP CONSTRAINT ' + QUOTENAME(fk.name)
        FROM sys.foreign_keys fk
        JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
        JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
        WHERE fk.parent_object_id = OBJECT_ID(N'dbo.result_file')
          AND c.name IN (N'dpi_approved_at_utc', N'dpi_approved_by_user_id', N'dpi_approval_reason');
        INSERT #drp (ord, cmd) VALUES
            (2, N'ALTER TABLE dbo.result_file DROP COLUMN dpi_approved_at_utc, dpi_approved_by_user_id, dpi_approval_reason');

        DECLARE @c2 nvarchar(600);
        DECLARE d CURSOR LOCAL FAST_FORWARD FOR SELECT cmd FROM #drp ORDER BY ord, cmd;
        OPEN d; FETCH NEXT FROM d INTO @c2;
        WHILE @@FETCH_STATUS = 0 BEGIN EXEC (@c2); FETCH NEXT FROM d INTO @c2; END
        CLOSE d; DEALLOCATE d;
        PRINT N'Columnas dpi_approved_* quitadas de result_file.';
    END
END
ELSE PRINT N'result_file no tiene columnas dpi_approved_*: nada que mover.';
GO

/* 9. production_leader_user -> empresa_usuario.leader_key */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

IF COL_LENGTH(N'dbo.empresa_usuario', N'leader_key') IS NULL
    EXEC (N'ALTER TABLE dbo.empresa_usuario ADD leader_key nvarchar(200) NULL');
GO

IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

DECLARE @sinEU int = (SELECT COUNT(*) FROM dbo.production_leader_user_old l
                      WHERE NOT EXISTS (SELECT 1 FROM dbo.empresa_usuario eu WHERE eu.empresa_id = l.empresa_id AND eu.user_id = l.user_id));
EXEC (N'UPDATE eu SET leader_key = l.leader_key
FROM dbo.empresa_usuario eu
JOIN dbo.production_leader_user_old l ON l.empresa_id = eu.empresa_id AND l.user_id = eu.user_id');

EXEC (N'CREATE UNIQUE INDEX UX_empresa_usuario_leader_key ON dbo.empresa_usuario (empresa_id, leader_key) WHERE leader_key IS NOT NULL');
IF @sinEU > 0 PRINT N'AVISO: ' + CAST(@sinEU AS nvarchar(20)) + N' lideres de production_leader_user_old no tienen fila en empresa_usuario y no se copiaron.';
GO

/* 10. Vista de estado de caja (completa = todos sus expedientes completados) */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

EXEC (N'CREATE VIEW dbo.production_box_estado AS
SELECT b.id AS box_id, b.empresa_id, b.codigo,
       COUNT(r.id) AS expedientes,
       COALESCE(SUM(CAST(r.es_completado AS int)), 0) AS completados,
       CAST(CASE WHEN COUNT(r.id) > 0 AND SUM(CAST(r.es_completado AS int)) = COUNT(r.id) THEN 1 ELSE 0 END AS bit) AS es_completa
FROM dbo.production_box b
LEFT JOIN dbo.production_record r ON r.box_id = b.id
GROUP BY b.id, b.empresa_id, b.codigo');
GO

/* 10b. Vista production_load_evidence sobre los vinculos nuevos (production_file_link): el estado externo (COMPLETED, ...)
        lo escribe la otra aplicacion en result_status; esta vista lo expone por expediente con las mismas columnas que antes.
        Un expediente toma el archivo vinculado a el (record_id) o a su caja (box_id); gana el vinculo manual, luego COMPLETED mas antiguo. */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

EXEC (N'CREATE VIEW dbo.production_load_evidence AS
WITH Vinculos AS
(
    SELECT r.empresa_id, r.codigo, l.result_file_id, N''ID'' AS tipo_vinculo, l.es_manual
    FROM dbo.production_file_link l JOIN dbo.production_record r ON r.id = l.record_id
    UNION ALL
    SELECT r.empresa_id, r.codigo, l.result_file_id, N''Caja PROC'', CAST(0 AS bit)
    FROM dbo.production_file_link l JOIN dbo.production_record r ON r.box_id = l.box_id
),
Intentos AS
(
    SELECT DISTINCT v.empresa_id, v.codigo, f.result_id, v.tipo_vinculo, v.es_manual, rs.user_id,
           COALESCE(s.[status], ''UNKNOWN'') AS estado,
           TODATETIMEOFFSET(COALESCE(s.last_updated, rs.created_at), ''+00:00'') AS fecha
    FROM Vinculos v
    JOIN dbo.result_file f ON f.id = v.result_file_id
    JOIN dbo.[result] rs ON rs.id = f.result_id AND rs.deleted_at IS NULL
    OUTER APPLY (SELECT TOP (1) st.[status], st.last_updated FROM dbo.result_status st
                 WHERE st.empresa_id = rs.empresa_id AND st.result_id = rs.id
                 ORDER BY st.last_updated DESC, st.id DESC) s
),
Ordenados AS
(
    SELECT *, ROW_NUMBER() OVER (
        PARTITION BY empresa_id, codigo
        ORDER BY CASE WHEN es_manual = 1 THEN 0 ELSE 1 END,
                 CASE WHEN estado = ''COMPLETED'' THEN 0 ELSE 1 END,
                 CASE WHEN estado = ''COMPLETED'' THEN fecha END ASC,
                 fecha DESC, result_id, tipo_vinculo
    ) AS posicion
    FROM Intentos
)
SELECT o.empresa_id AS EmpresaId, o.codigo AS RecordId, o.result_id AS ResultId,
       o.tipo_vinculo AS MatchType, o.user_id AS UserId, u.username AS Username,
       o.estado AS Status, o.fecha AS RecordedAt
FROM Ordenados o
LEFT JOIN dbo.[user] u ON u.id = o.user_id
WHERE o.posicion = 1');
GO

/* 11. Verificacion + COMMIT */
IF @@TRANCOUNT = 0 THROW 51000, N'Detenido: un paso anterior fallo y se revirtio todo. Corrige y vuelve a correr desde el inicio.', 1;

DECLARE @oi int = (SELECT COUNT(*) FROM dbo.production_import_old),  @ni int = (SELECT COUNT(*) FROM dbo.production_import);
DECLARE @or int = (SELECT COUNT(*) FROM dbo.production_record_old),  @nr int = (SELECT COUNT(*) FROM dbo.production_record);
DECLARE @oe int = (SELECT COUNT(*) FROM dbo.production_assignment_history_old) + (SELECT COUNT(*) FROM dbo.production_note_old),
        @ne int = (SELECT COUNT(*) FROM dbo.production_event);
DECLARE @ob int = (SELECT COUNT(*) FROM (SELECT empresa_id, TRIM(processing_box) AS c FROM dbo.production_record_old GROUP BY empresa_id, TRIM(processing_box)) x),
        @nb int = (SELECT COUNT(*) FROM dbo.production_box);
DECLARE @ol int = (SELECT COUNT(*) FROM dbo.production_file_link_old), @nm int = (SELECT COUNT(*) FROM dbo.production_file_link WHERE es_manual = 1);
DECLARE @na int = (SELECT COUNT(*) FROM dbo.production_file_link WHERE es_manual = 0);
DECLARE @nsin int = (SELECT COUNT(*) FROM dbo.result_file f WHERE NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WHERE l.result_file_id = f.id));

IF @oi <> @ni THROW 51030, N'Verificacion: production_import no coincide.', 1;
IF @or <> @nr THROW 51031, N'Verificacion: production_record no coincide.', 1;
IF @oe <> @ne THROW 51032, N'Verificacion: production_event <> assignment_history + note.', 1;
IF @ob <> @nb THROW 51033, N'Verificacion: production_box no coincide con las cajas distintas.', 1;
IF @nm > @ol THROW 51034, N'Verificacion: hay mas vinculos manuales que en el origen.', 1;

PRINT N'--- RESUMEN ---';
PRINT N'imports     : ' + CAST(@ni AS nvarchar(20));
PRINT N'cajas       : ' + CAST(@nb AS nvarchar(20));
PRINT N'expedientes : ' + CAST(@nr AS nvarchar(20));
PRINT N'eventos     : ' + CAST(@ne AS nvarchar(20));
PRINT N'vinculos    : manuales ' + CAST(@nm AS nvarchar(20)) + N' de ' + CAST(@ol AS nvarchar(20)) + N' del origen, automaticos ' + CAST(@na AS nvarchar(20));
PRINT N'archivos sin vinculo: ' + CAST(@nsin AS nvarchar(20)) + N' (normal: no todos los archivos son de un expediente)';

COMMIT;
PRINT N'COMMIT hecho. Conversion terminada.';
GO

/* 12. (Opcional, MANUAL) cuando hayas comparado y estes conforme, borra las tablas viejas de la copia:

   DROP TABLE dbo.production_record_result_old;   -- (si existe)
   DROP TABLE dbo.production_file_link_old;
   DROP TABLE dbo.production_note_old;
   DROP TABLE dbo.production_assignment_history_old;
   DROP TABLE dbo.production_record_old;
   DROP TABLE dbo.production_leader_user_old;
   DROP TABLE dbo.production_import_old;
*/

/* 13. Registrar versiones de migracion (reemplaza los pasos 9 a 14 del flujo anterior) */
IF OBJECT_ID(N'dbo.desd_schema_migrations', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.desd_schema_migrations', N'version') IS NOT NULL
   AND COL_LENGTH(N'dbo.desd_schema_migrations', N'applied_at') IS NOT NULL
    INSERT INTO dbo.desd_schema_migrations(version, applied_at)
    SELECT v.n, SYSUTCDATETIME() FROM (VALUES (9), (10), (11), (12), (13), (14), (15)) v(n)
    WHERE NOT EXISTS (SELECT 1 FROM dbo.desd_schema_migrations m WHERE m.version = v.n);
GO
