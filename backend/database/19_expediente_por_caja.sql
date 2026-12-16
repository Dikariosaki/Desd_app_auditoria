/* 19 - Expediente por caja: la identidad del expediente pasa a ser (caja, ID) = production_record.id.
   Idempotente y en UNA transaccion (si algo falla no queda nada a medias). Aplicar despues de 15..18, con la API
   nueva (la API anterior une la evidencia por codigo y deja de funcionar con este script).

   1. Copias de seguridad (solo la primera vez): production_file_link_bak19, production_record_bak19 y
      production_record_evidence_bak19.
   2. production_record: el ID es unico por caja (empresa_id, box_id, codigo), ya no por empresa.
   3. production_record_evidence (cache que lee la vista) pasa a tener una fila por expediente (record_id) y la vista
      production_load_evidence devuelve RecordId = production_record.id.
   4. dbo.production_sync_evidence (versionado aqui): un archivo se vincula al expediente de la caja de su carpeta
      (result_file.carpeta, sin el prefijo «CAJA »). La carpeta solo cuenta como caja si es una caja del inventario o un
      ARCHIVO CENTRAL de la planimetria; un archivo sin carpeta o de otra carpeta (cargas sueltas) se vincula por
      nombre, y solo si ese ID esta en una sola caja.
   5. dbo.production_associate_extra_records crea el expediente por (caja, ID) (misma definicion que 18_planimetria.sql).
   6. dbo.sp_reporte_cajas une la evidencia por production_record.id (misma definicion que 17_sp_reporte_cajas.sql).
   7. Reparacion: borra los vinculos AUTOMATICOS (es_manual = 0) de archivos cuya carpeta es OTRA caja conocida.
      Nunca toca vinculos manuales ni vinculos con excepcion de DPI aprobada (dpi_ok_*). Luego vuelve a vincular todos
      los archivos sin vinculo, crea los expedientes que faltan en su caja y recalcula la evidencia. Imprime conteos. */
SET XACT_ABORT ON;
SET NOCOUNT ON;
GO

BEGIN TRANSACTION;

/* 1. Copias de seguridad */
IF OBJECT_ID(N'dbo.production_file_link_bak19', N'U') IS NULL
BEGIN
    SELECT * INTO dbo.production_file_link_bak19 FROM dbo.production_file_link;
    PRINT CONCAT(N'Copia production_file_link_bak19: ', @@ROWCOUNT, N' filas.');
END;
IF OBJECT_ID(N'dbo.production_record_bak19', N'U') IS NULL
BEGIN
    SELECT * INTO dbo.production_record_bak19 FROM dbo.production_record;
    PRINT CONCAT(N'Copia production_record_bak19: ', @@ROWCOUNT, N' filas.');
END;
IF OBJECT_ID(N'dbo.production_record_evidence', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.production_record_evidence_bak19', N'U') IS NULL
BEGIN
    SELECT * INTO dbo.production_record_evidence_bak19 FROM dbo.production_record_evidence;
    PRINT CONCAT(N'Copia production_record_evidence_bak19: ', @@ROWCOUNT, N' filas.');
END;

/* 2. ID unico por caja */
IF OBJECT_ID(N'dbo.UX_production_record_codigo', N'UQ') IS NOT NULL
BEGIN
    ALTER TABLE dbo.production_record DROP CONSTRAINT UX_production_record_codigo;
    PRINT N'Restriccion UX_production_record_codigo (empresa, ID) eliminada.';
END;
IF OBJECT_ID(N'dbo.UX_production_record_caja_codigo', N'UQ') IS NULL
BEGIN
    ALTER TABLE dbo.production_record ADD CONSTRAINT UX_production_record_caja_codigo UNIQUE (empresa_id, box_id, codigo);
    PRINT N'Restriccion UX_production_record_caja_codigo (empresa, caja, ID) creada.';
END;
-- Busqueda por ID dentro de la empresa (consulta por ID, Excel de observaciones, sincronizacion sin carpeta).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_production_record_empresa_codigo' AND object_id = OBJECT_ID(N'dbo.production_record'))
    CREATE NONCLUSTERED INDEX IX_production_record_empresa_codigo ON dbo.production_record (empresa_id, codigo) INCLUDE (box_id);

/* 3. Evidencia por expediente (record_id). Se llena al final con dbo.production_sync_evidence. */
IF OBJECT_ID(N'dbo.production_record_evidence', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.production_record_evidence', N'record_id') IS NULL
BEGIN
    DROP TABLE dbo.production_record_evidence;
    PRINT N'Tabla production_record_evidence anterior (por empresa e ID) eliminada.';
END;
IF OBJECT_ID(N'dbo.production_record_evidence', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.production_record_evidence (
        record_id   bigint NOT NULL CONSTRAINT PK_production_record_evidence PRIMARY KEY,
        empresa_id  int NOT NULL,
        result_id   int NOT NULL,
        match_type  nvarchar(10) NOT NULL,
        es_manual   bit NOT NULL,
        user_id     int NOT NULL,
        [status]    varchar(16) NOT NULL,
        recorded_at datetimeoffset(7) NOT NULL
    );
    CREATE NONCLUSTERED INDEX IX_production_record_evidence_empresa ON dbo.production_record_evidence (empresa_id);
    PRINT N'Tabla production_record_evidence (por expediente) creada.';
END;

IF OBJECT_ID(N'dbo.production_sync_state', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.production_sync_state (
        id           tinyint NOT NULL CONSTRAINT PK_production_sync_state PRIMARY KEY,
        last_file_id int NOT NULL,
        last_run_at  datetime2(3) NULL
    );
    INSERT dbo.production_sync_state (id, last_file_id) VALUES (1, 0);
    PRINT N'Tabla production_sync_state creada.';
END;
GO

IF @@TRANCOUNT = 0 BEGIN PRINT N'19_expediente_por_caja: error, se detiene sin cambios.'; SET NOEXEC ON; END;
GO

CREATE OR ALTER VIEW dbo.production_load_evidence AS
/* 19_expediente_por_caja: una fila por expediente; RecordId = production_record.id. */
SELECT e.empresa_id AS EmpresaId, e.record_id AS RecordId, e.result_id AS ResultId, e.match_type AS MatchType,
       e.user_id AS UserId, u.username AS Username, e.[status] AS [Status], e.recorded_at AS RecordedAt
FROM dbo.production_record_evidence e
LEFT JOIN dbo.[user] u ON u.id = e.user_id;
GO

IF @@TRANCOUNT = 0 BEGIN PRINT N'19_expediente_por_caja: error, se detiene sin cambios.'; SET NOEXEC ON; END;
GO

CREATE OR ALTER PROCEDURE dbo.production_sync_evidence
    @empresa_id int = NULL,    -- NULL = todas las empresas
    @relink     bit = 0        -- 1 = revisar TODOS los archivos sin vinculo (despues de importar inventario)
AS
BEGIN
    /* 19_expediente_por_caja: vinculo por la caja de la carpeta; evidencia por production_record.id. */
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @lock int;
    EXEC @lock = sys.sp_getapplock @Resource = N'production_sync_evidence', @LockMode = N'Exclusive',
                                   @LockOwner = N'Session', @LockTimeout = 20000;
    IF @lock < 0 RETURN;

    BEGIN TRY
        /* a) Vincular archivos sin fila en production_file_link. Sin @relink solo se revisan los nuevos: id mayor al
              ultimo revisado, mas los de los ultimos 15 minutos con id cercano (por si una transaccion de la API
              confirmo tarde). Si no hay archivos nuevos no se hace nada mas en este paso. */
        DECLARE @hasta int = (SELECT MAX(id) FROM dbo.result_file);
        DECLARE @ultimo int = 0;
        IF @relink = 0 SELECT @ultimo = last_file_id FROM dbo.production_sync_state WHERE id = 1;
        DECLARE @reciente datetime2 = DATEADD(minute, -15, SYSUTCDATETIME());

        SELECT f.id AS result_file_id, f.empresa_id,
               CONVERT(nvarchar(500), f.filename) COLLATE DATABASE_DEFAULT AS filename,
               NULLIF(TRIM(CONVERT(nvarchar(50), f.carpeta) COLLATE Latin1_General_100_CI_AS), N'') AS carpeta,
               CAST(NULL AS int) AS carpeta_box_id,
               CONVERT(nvarchar(250), r.collection_id) COLLATE DATABASE_DEFAULT AS collection_id
        INTO #nuevos
        FROM dbo.result_file f
        JOIN dbo.[result] r ON r.id = f.result_id AND r.deleted_at IS NULL
        WHERE f.id <= @hasta
          AND (@relink = 1 OR f.id > @ultimo OR (f.id > @ultimo - 2000 AND f.created_at >= @reciente))
          AND (@empresa_id IS NULL OR f.empresa_id = @empresa_id)
          AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WHERE l.result_file_id = f.id);

        IF EXISTS (SELECT 1 FROM #nuevos)
        BEGIN
            SELECT empresa_id, id, TRIM(CONVERT(nvarchar(50), codigo)) COLLATE Latin1_General_100_CI_AS AS codigo
            INTO #bx FROM dbo.production_box WHERE empresa_id IN (SELECT DISTINCT empresa_id FROM #nuevos);
            CREATE INDEX ix_bx ON #bx (empresa_id, codigo) INCLUDE (id);

            -- Carpeta «CAJA X» = caja X (misma regla que la API). La caja de la carpeta manda sobre el nombre.
            UPDATE #nuevos SET carpeta = NULLIF(TRIM(SUBSTRING(carpeta, 6, 50)), N'') WHERE UPPER(LEFT(carpeta, 5)) = N'CAJA ';
            UPDATE n SET carpeta_box_id = b.id
            FROM #nuevos n JOIN #bx b ON b.empresa_id = n.empresa_id AND b.codigo = n.carpeta;
            -- Una carpeta que no es caja ni ARCHIVO CENTRAL no dice nada: el archivo se vincula por nombre.
            UPDATE n SET carpeta = NULL
            FROM #nuevos n
            WHERE n.carpeta_box_id IS NULL
              AND NOT EXISTS (SELECT 1 FROM dbo.planimetria p WHERE p.empresa_id = n.empresa_id AND p.archivo_central = n.carpeta);

            -- Referencias: nombre del archivo (prioridad 2) y collection_id (prioridad 3), en una tabla con la misma
            -- intercalacion (sin distinguir mayusculas) que las copias de expedientes y cajas: las uniones usan indice.
            CREATE TABLE #ref (empresa_id int NOT NULL, result_file_id int NOT NULL, prio tinyint NOT NULL, es_archivo bit NOT NULL,
                               con_carpeta bit NOT NULL, carpeta_box_id int NULL,
                               es_caja bit NOT NULL DEFAULT 0, nombre nvarchar(500) COLLATE Latin1_General_100_CI_AS NULL,
                               referencia nvarchar(500) COLLATE Latin1_General_100_CI_AS NULL);
            INSERT #ref (empresa_id, result_file_id, prio, es_archivo, con_carpeta, carpeta_box_id, nombre)
            SELECT empresa_id, result_file_id, 2, 1, CASE WHEN carpeta IS NULL THEN 0 ELSE 1 END, carpeta_box_id,
                   LEFT(TRIM(REPLACE(filename, N'\', N'/')), 500) FROM #nuevos
            UNION ALL
            SELECT empresa_id, result_file_id, 3, 0, CASE WHEN carpeta IS NULL THEN 0 ELSE 1 END, carpeta_box_id,
                   LEFT(TRIM(collection_id), 500) FROM #nuevos WHERE collection_id IS NOT NULL;
            -- Paso a paso (una expresion por paso): ultimo segmento de la ruta, sin extension, sin sufijo _aaaammdd_hhmmss.
            UPDATE #ref SET nombre = RIGHT(nombre, CHARINDEX(N'/', REVERSE(nombre) + N'/') - 1) WHERE es_archivo = 1;
            UPDATE #ref SET nombre = LEFT(nombre, LEN(nombre) - CHARINDEX(N'.', REVERSE(nombre)))
            WHERE es_archivo = 1 AND CHARINDEX(N'.', REVERSE(nombre)) > 1 AND CHARINDEX(N'.', REVERSE(nombre)) < LEN(nombre);
            UPDATE r SET nombre = LEFT(r.nombre, p.posicion - 1)
            FROM #ref r
            CROSS APPLY (VALUES (PATINDEX(N'%[_][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][_][0-9][0-9][0-9][0-9][0-9][0-9]%',
                         r.nombre COLLATE Latin1_General_100_BIN2))) p(posicion)
            WHERE p.posicion > 0;
            UPDATE #ref SET es_caja = CASE WHEN UPPER(LEFT(nombre, 4)) = N'CAJA' THEN 1 ELSE 0 END;
            UPDATE #ref SET referencia = NULLIF(TRIM(CASE
                    WHEN es_caja = 1 AND SUBSTRING(nombre, 5, 1) IN (N'_', N'-', N' ') THEN SUBSTRING(nombre, 6, 500)
                    WHEN es_caja = 1 THEN SUBSTRING(nombre, 5, 500)
                    ELSE nombre END), N'');
            DELETE #ref WHERE referencia IS NULL;
            CREATE INDEX ix_ref ON #ref (empresa_id, referencia);

            -- unico = el ID esta en una sola caja de la empresa (solo entonces se usa para archivos sin carpeta).
            SELECT empresa_id, id, box_id, codigo,
                   CASE WHEN COUNT(*) OVER (PARTITION BY empresa_id, codigo) = 1 THEN 1 ELSE 0 END AS unico
            INTO #pr
            FROM (SELECT empresa_id, id, box_id, CONVERT(nvarchar(100), codigo) COLLATE Latin1_General_100_CI_AS AS codigo
                  FROM dbo.production_record WHERE empresa_id IN (SELECT DISTINCT empresa_id FROM #nuevos)) p;
            CREATE INDEX ix_pr ON #pr (empresa_id, codigo) INCLUDE (id, box_id, unico);

            WITH Candidatos AS
            (
                -- El expediente con ese ID: en la caja de la carpeta o, sin carpeta, el unico de la empresa.
                SELECT c.result_file_id, c.prio, 0 AS orden, pr.id AS record_id, CAST(NULL AS int) AS box_id
                FROM #ref c JOIN #pr pr ON c.es_caja = 0 AND pr.empresa_id = c.empresa_id AND pr.codigo = c.referencia
                WHERE pr.box_id = c.carpeta_box_id OR (c.con_carpeta = 0 AND pr.unico = 1)
                UNION ALL
                -- Archivo de caja (CAJA_X): la caja X, si coincide con la carpeta o no hay carpeta.
                SELECT c.result_file_id, c.prio, 1, NULL, b.id
                FROM #ref c JOIN #bx b ON c.es_caja = 1 AND b.empresa_id = c.empresa_id AND b.codigo = c.referencia
                WHERE b.id = c.carpeta_box_id OR c.con_carpeta = 0
                UNION ALL
                -- La caja de la carpeta (el ID no esta en ella: dbo.production_associate_extra_records lo crea).
                SELECT s.result_file_id, 2, 1, NULL, s.carpeta_box_id
                FROM #nuevos s WHERE s.carpeta_box_id IS NOT NULL
            ),
            Automaticos AS
            (
                SELECT result_file_id, record_id, box_id
                FROM (SELECT *, ROW_NUMBER() OVER (PARTITION BY result_file_id ORDER BY prio, orden, record_id, box_id) AS rn
                      FROM Candidatos) x
                WHERE rn = 1
            )
            INSERT dbo.production_file_link (result_file_id, record_id, box_id, es_manual)
            SELECT a.result_file_id, a.record_id, a.box_id, 0
            FROM Automaticos a
            WHERE NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WITH (UPDLOCK, HOLDLOCK) WHERE l.result_file_id = a.result_file_id);

            DROP TABLE #ref, #pr, #bx;
        END
        DROP TABLE #nuevos;

        IF @empresa_id IS NULL AND @hasta IS NOT NULL
            UPDATE dbo.production_sync_state SET last_file_id = CASE WHEN @hasta > last_file_id THEN @hasta ELSE last_file_id END,
                                                 last_run_at = SYSUTCDATETIME()
            WHERE id = 1;

        /* b) Carga y estado de cada expediente (production_record.id) a partir de los vinculos guardados. */
        CREATE TABLE #ev (
            record_id bigint NOT NULL PRIMARY KEY, empresa_id int NOT NULL, result_id int NOT NULL,
            match_type nvarchar(10) NOT NULL, es_manual bit NOT NULL, user_id int NOT NULL, [status] varchar(16) NOT NULL,
            recorded_at datetimeoffset(7) NOT NULL);

        WITH Expedientes AS
        (
            SELECT r.empresa_id, r.id AS record_id, l.result_file_id, N'ID' AS tipo_vinculo, l.es_manual
            FROM dbo.production_file_link l
            JOIN dbo.production_record r ON r.id = l.record_id
            WHERE l.record_id IS NOT NULL AND (@empresa_id IS NULL OR r.empresa_id = @empresa_id)
            UNION ALL
            SELECT r.empresa_id, r.id, l.result_file_id, N'Caja PROC', CAST(0 AS bit)
            FROM dbo.production_file_link l
            JOIN dbo.production_record r ON r.box_id = l.box_id
            WHERE l.box_id IS NOT NULL AND (@empresa_id IS NULL OR r.empresa_id = @empresa_id)
        ),
        Intentos AS
        (
            SELECT DISTINCT v.empresa_id, v.record_id, f.result_id, v.tipo_vinculo, v.es_manual, rs.user_id,
                   COALESCE(s.[status], 'UNKNOWN') AS estado,
                   TODATETIMEOFFSET(COALESCE(s.last_updated, rs.created_at), '+00:00') AS fecha
            FROM Expedientes v
            JOIN dbo.result_file f ON f.id = v.result_file_id
            JOIN dbo.[result] rs ON rs.id = f.result_id AND rs.deleted_at IS NULL
            LEFT JOIN dbo.result_status s ON s.result_id = rs.id AND s.empresa_id = rs.empresa_id
        ),
        Ordenados AS
        (
            SELECT *, ROW_NUMBER() OVER (
                PARTITION BY record_id
                ORDER BY CASE WHEN es_manual = 1 THEN 0 ELSE 1 END,
                         CASE WHEN estado = 'COMPLETED' THEN 0 ELSE 1 END,
                         CASE WHEN estado = 'COMPLETED' THEN fecha END ASC,
                         fecha DESC, result_id, tipo_vinculo
            ) AS posicion
            FROM Intentos
        )
        INSERT #ev (record_id, empresa_id, result_id, match_type, es_manual, user_id, [status], recorded_at)
        SELECT record_id, empresa_id, result_id, tipo_vinculo, es_manual, user_id, estado, fecha
        FROM Ordenados WHERE posicion = 1;

        DELETE e FROM dbo.production_record_evidence e
        WHERE (@empresa_id IS NULL OR e.empresa_id = @empresa_id)
          AND NOT EXISTS (SELECT 1 FROM #ev n WHERE n.record_id = e.record_id);

        UPDATE e SET empresa_id = n.empresa_id, result_id = n.result_id, match_type = n.match_type, es_manual = n.es_manual,
                     user_id = n.user_id, [status] = n.[status], recorded_at = n.recorded_at
        FROM dbo.production_record_evidence e
        JOIN #ev n ON n.record_id = e.record_id
        WHERE EXISTS (SELECT n.empresa_id, n.result_id, n.match_type, n.es_manual, n.user_id, n.[status], n.recorded_at
                      EXCEPT SELECT e.empresa_id, e.result_id, e.match_type, e.es_manual, e.user_id, e.[status], e.recorded_at);

        INSERT dbo.production_record_evidence (record_id, empresa_id, result_id, match_type, es_manual, user_id, [status], recorded_at)
        SELECT n.record_id, n.empresa_id, n.result_id, n.match_type, n.es_manual, n.user_id, n.[status], n.recorded_at
        FROM #ev n
        WHERE NOT EXISTS (SELECT 1 FROM dbo.production_record_evidence e WHERE e.record_id = n.record_id);

        /* c) Inicio = el expediente asignado ya tiene una carga; fin = su carga esta COMPLETED. La caja termina
              cuando todos sus expedientes terminaron. Solo escribe filas que cambian. */
        UPDATE p
        SET work_started_at = start.At,
            work_completed_at = CASE WHEN e.[status] = 'COMPLETED' AND p.work_completed_at IS NULL
                                     THEN CASE WHEN start.At > e.recorded_at THEN start.At ELSE e.recorded_at END
                                     ELSE p.work_completed_at END
        FROM dbo.production_record p
        JOIN dbo.production_record_evidence e ON e.record_id = p.id
        CROSS APPLY (SELECT COALESCE(p.work_started_at, e.recorded_at) AS At) start
        WHERE (@empresa_id IS NULL OR p.empresa_id = @empresa_id) AND p.assigned_user_id IS NOT NULL
          AND (p.work_started_at IS NULL OR (e.[status] = 'COMPLETED' AND p.work_completed_at IS NULL));

        DROP TABLE #ev;
        EXEC sys.sp_releaseapplock @Resource = N'production_sync_evidence', @LockOwner = N'Session';
    END TRY
    BEGIN CATCH
        EXEC sys.sp_releaseapplock @Resource = N'production_sync_evidence', @LockOwner = N'Session';
        THROW;
    END CATCH
END;
GO

IF @@TRANCOUNT = 0 BEGIN PRINT N'19_expediente_por_caja: error, se detiene sin cambios.'; SET NOEXEC ON; END;
GO

CREATE OR ALTER PROCEDURE dbo.production_associate_extra_records
    @empresa_id int = NULL    -- NULL = todas las empresas
AS
BEGIN
    /* 19_expediente_por_caja: el expediente se crea por (caja, ID). */
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    /* Archivos vinculados a una caja y el ID del expediente que dice su nombre (misma regla de dbo.production_sync_evidence:
       ultimo segmento de la ruta, sin extension, sin sufijo _aaaammdd_hhmmss). */
    CREATE TABLE #arch (empresa_id int NOT NULL, result_file_id int NOT NULL, box_id int NOT NULL,
                        nombre nvarchar(500) COLLATE Latin1_General_100_CI_AS NULL);
    INSERT #arch (empresa_id, result_file_id, box_id, nombre)
    SELECT f.empresa_id, f.id, l.box_id, LEFT(TRIM(REPLACE(CONVERT(nvarchar(500), f.filename), N'\', N'/')), 500)
    FROM dbo.production_file_link l
    JOIN dbo.result_file f ON f.id = l.result_file_id
    WHERE l.box_id IS NOT NULL AND (@empresa_id IS NULL OR f.empresa_id = @empresa_id);

    IF NOT EXISTS (SELECT 1 FROM #arch) RETURN;

    UPDATE #arch SET nombre = RIGHT(nombre, CHARINDEX(N'/', REVERSE(nombre) + N'/') - 1);
    UPDATE #arch SET nombre = LEFT(nombre, LEN(nombre) - CHARINDEX(N'.', REVERSE(nombre)))
    WHERE CHARINDEX(N'.', REVERSE(nombre)) > 1 AND CHARINDEX(N'.', REVERSE(nombre)) < LEN(nombre);
    UPDATE a SET nombre = LEFT(a.nombre, p.posicion - 1)
    FROM #arch a
    CROSS APPLY (VALUES (PATINDEX(N'%[_][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][_][0-9][0-9][0-9][0-9][0-9][0-9]%',
                 a.nombre COLLATE Latin1_General_100_BIN2))) p(posicion)
    WHERE p.posicion > 0;
    UPDATE #arch SET nombre = NULLIF(TRIM(nombre), N'');

    -- Solo IDs numericos de hasta 100 caracteres que aun no existen como expediente de ESA caja.
    DELETE a FROM #arch a
    WHERE a.nombre IS NULL OR LEN(a.nombre) > 100 OR a.nombre LIKE N'%[^0-9]%'
       OR EXISTS (SELECT 1 FROM dbo.production_record r
                  WHERE r.empresa_id = a.empresa_id AND r.box_id = a.box_id
                    AND r.codigo COLLATE Latin1_General_100_CI_AS = a.nombre);

    IF NOT EXISTS (SELECT 1 FROM #arch) RETURN;

    SELECT DISTINCT empresa_id, box_id, nombre AS codigo
    INTO #nuevos
    FROM #arch;

    DECLARE @admin int = (SELECT MIN(id) FROM dbo.[user] WHERE is_super_admin = 1);
    IF @admin IS NULL RETURN;

    BEGIN TRY
        BEGIN TRANSACTION;

        -- Una importacion automatica por empresa (los expedientes exigen import_id).
        INSERT dbo.production_import (empresa_id, kind, file_name, imported_at, imported_by_user_id, accepted_rows, rejected_rows)
        SELECT e.empresa_id, 'Automatic', N'Expedientes agregados desde cargas', SYSDATETIMEOFFSET(), @admin, 0, 0
        FROM (SELECT DISTINCT empresa_id FROM #nuevos) e
        WHERE NOT EXISTS (SELECT 1 FROM dbo.production_import i WHERE i.empresa_id = e.empresa_id AND i.kind = 'Automatic');

        INSERT dbo.production_record (empresa_id, codigo, box_id, import_id)
        SELECT n.empresa_id, n.codigo, n.box_id,
               (SELECT MIN(i.id) FROM dbo.production_import i WHERE i.empresa_id = n.empresa_id AND i.kind = 'Automatic')
        FROM #nuevos n
        WHERE NOT EXISTS (SELECT 1 FROM dbo.production_record r
                          WHERE r.empresa_id = n.empresa_id AND r.box_id = n.box_id
                            AND r.codigo COLLATE Latin1_General_100_CI_AS = n.codigo);

        -- Los archivos de cada nuevo expediente dejan de apuntar a la caja y apuntan al expediente de esa caja.
        UPDATE l SET l.record_id = r.id, l.box_id = NULL
        FROM #arch a
        JOIN dbo.production_file_link l ON l.result_file_id = a.result_file_id AND l.box_id = a.box_id
        JOIN dbo.production_record r ON r.empresa_id = a.empresa_id AND r.box_id = a.box_id
                                    AND r.codigo COLLATE Latin1_General_100_CI_AS = a.nombre;

        UPDATE i SET i.accepted_rows = (SELECT COUNT(*) FROM dbo.production_record r WHERE r.import_id = i.id)
        FROM dbo.production_import i
        WHERE i.kind = 'Automatic' AND i.empresa_id IN (SELECT empresa_id FROM #nuevos);

        COMMIT;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK;
        THROW;
    END CATCH;

    SELECT COUNT(*) AS Value FROM #nuevos;   -- "Value": nombre de columna que espera EF para un escalar
END;
GO

IF @@TRANCOUNT = 0 BEGIN PRINT N'19_expediente_por_caja: error, se detiene sin cambios.'; SET NOEXEC ON; END;
GO

CREATE OR ALTER PROCEDURE dbo.sp_reporte_cajas
    @EmpresaId int,
    @Estado    nvarchar(12) = N'todas',
    @Desde     date = NULL,
    @Hasta     date = NULL,
    @CajaProc  nvarchar(50) = NULL,
    @CoordinadorId int = NULL
AS
BEGIN
    /* 19_expediente_por_caja: evidencia unida por production_record.id. */
    SET NOCOUNT ON;

    IF @Estado NOT IN (N'todas', N'procesadas', N'faltantes')
        THROW 51100, N'@Estado debe ser todas, procesadas o faltantes.', 1;

    -- Expedientes de la empresa con el estado de su carga.
    SELECT p.id AS RecordId, p.box_id AS BoxId, p.leader_name AS Leader, p.assigned_user_id AS AssignedUserId,
           ev.ResultId, ev.[Status], ev.RecordedAt, ev.UserId AS LoadUserId
    INTO #expedientes
    FROM dbo.production_record p
    LEFT JOIN dbo.production_load_evidence ev ON ev.EmpresaId = p.empresa_id AND ev.RecordId = p.id
    WHERE p.empresa_id = @EmpresaId
      AND (@CoordinadorId IS NULL OR p.coordinator_user_id = @CoordinadorId);

    CREATE CLUSTERED INDEX IX_expedientes_box ON #expedientes (BoxId);

    -- Archivos de los expedientes procesados (vinculo por expediente o por caja), una vez por caja.
    SELECT BoxId, FileId, Pages
    INTO #archivos
    FROM
    (
        SELECT e.BoxId, f.id AS FileId, f.pages AS Pages
        FROM #expedientes e
        JOIN dbo.production_file_link l ON l.record_id = e.RecordId
        JOIN dbo.result_file f ON f.id = l.result_file_id AND f.empresa_id = @EmpresaId AND f.result_id = e.ResultId
        WHERE e.[Status] = N'COMPLETED'
        UNION
        SELECT e.BoxId, f.id, f.pages
        FROM #expedientes e
        JOIN dbo.production_file_link l ON l.box_id = e.BoxId
        JOIN dbo.result_file f ON f.id = l.result_file_id AND f.empresa_id = @EmpresaId AND f.result_id = e.ResultId
        WHERE e.[Status] = N'COMPLETED'
    ) x;

    ;WITH Caja AS
    (
        SELECT BoxId,
               COUNT(*) AS Carpetas,
               SUM(CASE WHEN [Status] = N'COMPLETED' THEN 1 ELSE 0 END) AS Procesadas,
               MAX(CASE WHEN [Status] = N'COMPLETED' THEN RecordedAt END) AS UltimaCarga
        FROM #expedientes
        GROUP BY BoxId
    ), Imagenes AS
    (
        SELECT BoxId, SUM(CONVERT(bigint, Pages)) AS Total
        FROM #archivos
        GROUP BY BoxId
    ), Reporte AS
    (
        SELECT b.codigo AS CajaProc, b.pys_box AS CajaPys,
               CASE WHEN c.Procesadas = c.Carpetas THEN N'Procesada' ELSE N'Faltante' END AS Estado,
               c.Carpetas, c.Carpetas - c.Procesadas AS CarpetasPendientes,
               COALESCE(i.Total, 0) AS TotalImagenes,
               CASE WHEN c.Procesadas = c.Carpetas THEN CAST(SWITCHOFFSET(c.UltimaCarga, '-05:00') AS date) END AS FechaCierre,
               c.BoxId
        FROM Caja c
        JOIN dbo.production_box b ON b.id = c.BoxId
        LEFT JOIN Imagenes i ON i.BoxId = c.BoxId
        WHERE (@CajaProc IS NULL OR b.codigo = @CajaProc)
    )
    SELECT r.CajaProc AS [Caja PROC], r.CajaPys AS [Caja PYS], r.Estado,
           r.Carpetas AS [Cantidad de carpetas], r.CarpetasPendientes AS [Carpetas pendientes],
           r.TotalImagenes AS [Total imágenes], r.FechaCierre AS [Fecha de cierre],
           COALESCE(s.Supervisores, N'') AS Supervisor, COALESCE(f.Funcionarios, N'') AS [Funcionario (cédula)]
    FROM Reporte r
    OUTER APPLY
    (
        SELECT STUFF((SELECT DISTINCT N', ' + e.Leader FROM #expedientes e
                      WHERE e.BoxId = r.BoxId AND e.Leader <> N''
                      FOR XML PATH(N''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N'') AS Supervisores
    ) s
    OUTER APPLY
    (
        SELECT STUFF((SELECT DISTINCT N', ' + u.username FROM #expedientes e
                      JOIN dbo.[user] u ON u.id = COALESCE(e.AssignedUserId, e.LoadUserId)
                      WHERE e.BoxId = r.BoxId
                      FOR XML PATH(N''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N'') AS Funcionarios
    ) f
    WHERE (@Estado = N'todas'
           OR (@Estado = N'procesadas' AND r.Estado = N'Procesada')
           OR (@Estado = N'faltantes' AND r.Estado = N'Faltante'))
      AND (@Desde IS NULL OR r.FechaCierre >= @Desde)
      AND (@Hasta IS NULL OR r.FechaCierre <= @Hasta)
    ORDER BY r.Estado DESC, r.CajaProc;
END;
GO

IF @@TRANCOUNT = 0 BEGIN PRINT N'19_expediente_por_caja: error, se detiene sin cambios.'; SET NOEXEC ON; END;
GO

/* 7. Reparacion */
-- Un error de compilacion en un lote anterior no deshace la transaccion: se comprueba que todo quedo en la version 19.
IF COL_LENGTH(N'dbo.production_record_evidence', N'record_id') IS NULL
   OR OBJECT_ID(N'dbo.UX_production_record_caja_codigo', N'UQ') IS NULL
   OR OBJECT_DEFINITION(OBJECT_ID(N'dbo.production_load_evidence')) NOT LIKE N'%19[_]expediente[_]por[_]caja%'
   OR OBJECT_DEFINITION(OBJECT_ID(N'dbo.production_sync_evidence')) NOT LIKE N'%19[_]expediente[_]por[_]caja%'
   OR OBJECT_DEFINITION(OBJECT_ID(N'dbo.production_associate_extra_records')) NOT LIKE N'%19[_]expediente[_]por[_]caja%'
   OR OBJECT_DEFINITION(OBJECT_ID(N'dbo.sp_reporte_cajas')) NOT LIKE N'%19[_]expediente[_]por[_]caja%'
    THROW 51900, N'19_expediente_por_caja: algun objeto no quedo en la version nueva; se deshace todo.', 1;

SELECT result_file_id, record_id, box_id INTO #vinculos_antes FROM dbo.production_file_link;
DECLARE @expedientes_antes int = (SELECT COUNT(*) FROM dbo.production_record);

-- Vinculos automaticos a un expediente de otra caja (la carpeta del archivo es otra caja conocida). Las carpetas que
-- no son caja ni ARCHIVO CENTRAL se conservan.
-- Nunca se borran vinculos manuales ni vinculos con excepcion de DPI aprobada.
DELETE l
FROM dbo.production_file_link l
JOIN dbo.result_file f ON f.id = l.result_file_id
JOIN dbo.production_record r ON r.id = l.record_id
JOIN dbo.production_box b ON b.id = r.box_id
CROSS APPLY (VALUES ((CASE WHEN UPPER(LEFT(LTRIM(f.carpeta), 5)) = N'CAJA ' THEN TRIM(SUBSTRING(LTRIM(f.carpeta), 6, 4000))
                           ELSE TRIM(f.carpeta) END) COLLATE Latin1_General_100_CI_AS)) c(carpeta)
WHERE l.es_manual = 0
  AND l.dpi_ok_by IS NULL AND l.dpi_ok_at IS NULL AND l.dpi_ok_motivo IS NULL
  AND c.carpeta <> N''
  AND c.carpeta <> TRIM(b.codigo) COLLATE Latin1_General_100_CI_AS
  AND (EXISTS (SELECT 1 FROM dbo.production_box o
               WHERE o.empresa_id = r.empresa_id AND TRIM(o.codigo) COLLATE Latin1_General_100_CI_AS = c.carpeta)
       OR EXISTS (SELECT 1 FROM dbo.planimetria p WHERE p.empresa_id = r.empresa_id AND p.archivo_central = c.carpeta));
PRINT CONCAT(N'Vinculos automaticos a otra caja eliminados: ', @@ROWCOUNT, N'.');

-- Vuelve a vincular todos los archivos sin vinculo, crea los expedientes que faltan en su caja y recalcula la evidencia.
EXEC dbo.production_sync_evidence @relink = 1;
EXEC dbo.production_associate_extra_records;
EXEC dbo.production_sync_evidence @relink = 1;

-- Conteos finales: un vinculo que cambio de expediente o de caja cuenta como quitado y como creado.
DECLARE @quitados int = (SELECT COUNT(*) FROM #vinculos_antes a
                         WHERE NOT EXISTS (SELECT 1 FROM dbo.production_file_link l
                                           WHERE l.result_file_id = a.result_file_id
                                             AND EXISTS (SELECT l.record_id, l.box_id INTERSECT SELECT a.record_id, a.box_id)));
DECLARE @creados int = (SELECT COUNT(*) FROM dbo.production_file_link l
                        WHERE NOT EXISTS (SELECT 1 FROM #vinculos_antes a
                                          WHERE a.result_file_id = l.result_file_id
                                            AND EXISTS (SELECT l.record_id, l.box_id INTERSECT SELECT a.record_id, a.box_id)));
DECLARE @expedientes_creados int = (SELECT COUNT(*) FROM dbo.production_record) - @expedientes_antes;
DECLARE @con_evidencia int = (SELECT COUNT(*) FROM dbo.production_record_evidence);
PRINT CONCAT(N'Vinculos quitados (o cambiados): ', @quitados, N'.');
PRINT CONCAT(N'Vinculos creados (o cambiados): ', @creados, N'.');
PRINT CONCAT(N'Expedientes creados en su caja: ', @expedientes_creados, N'.');
PRINT CONCAT(N'Expedientes con evidencia: ', @con_evidencia, N'.');
DROP TABLE #vinculos_antes;

COMMIT;
PRINT N'19_expediente_por_caja aplicado.';
GO

SET NOEXEC OFF;
GO
