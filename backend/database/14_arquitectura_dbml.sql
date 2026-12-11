/* =====================================================================================================
   14_arquitectura_dbml.sql      (SQL Server 2017+)

   Convierte una COPIA restaurada de la base de la API a la arquitectura de comparacion_db.dbml (schema "nuevo"):
     production_import, production_box, production_record, production_file_link, production_event
   + empresa_usuario.leader_key + vista production_box_estado.
   Las tablas de la API (result, result_file, result_item, ...) no se tocan, salvo quitar dpi_approved_* de result_file.

   DIFERENCIA CON EL BORRADOR ORIGINAL
     production_record conserva coordinator_user_id, coordinator_assigned_at y coordinator_assigned_by_user_id
     (migracion 13: cascada Administrador -> Coordinador -> Calidad), que el DBML no contemplaba.

   USO
     1) Restaura el .bak en una base NUEVA (ej. Desd_app_copia). NUNCA sobre Desd_app ni Desd_app_Pruebas.
     2) Cambia USE [...] y #cfg. 3) Ejecuta COMPLETO (una sola transaccion; si algo falla se revierte todo).
     4) Las tablas viejas quedan como production_*_old para comparar; el bloque final (comentado) las borra.
   ESTADO: sin ejecutar contra un servidor. Probar primero en una copia chica.
   ===================================================================================================== */

USE [Desd_app_copia];     -- <<< CAMBIA al nombre de tu copia restaurada
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('tempdb..#cfg') IS NOT NULL DROP TABLE #cfg;
CREATE TABLE #cfg (
    empresa_id           int NULL,
    quitar_dpi           bit NOT NULL,
    permitir_perdida_dpi bit NOT NULL,
    usar_json            bit NOT NULL,
    confirmo_copia       bit NOT NULL
);
INSERT #cfg VALUES (NULL, 1, 0, 1, 0);   -- <<< (empresa_id, quitar_dpi, permitir_perdida_dpi, usar_json, confirmo_copia)
GO

/* 1. Guardas + empresa + transaccion */
SET XACT_ABORT ON;

IF (SELECT confirmo_copia FROM #cfg) <> 1
    THROW 51001, N'Pon confirmo_copia = 1 en #cfg (solo si esta base es una COPIA).', 1;
IF DB_NAME() IN (N'Desd_app', N'Desd_app_Pruebas')
    THROW 51002, N'Esta base parece la real. Restaura una copia con otro nombre y corre el script ahi.', 1;
IF COL_LENGTH(N'dbo.production_record', N'codigo') IS NOT NULL OR OBJECT_ID(N'dbo.production_record_old', N'U') IS NOT NULL
    THROW 51003, N'Esta base ya fue convertida (production_record ya tiene codigo o existe production_record_old).', 1;
IF OBJECT_ID(N'dbo.production_import', N'U') IS NULL OR OBJECT_ID(N'dbo.production_record', N'U') IS NULL
   OR OBJECT_ID(N'dbo.empresa', N'U') IS NULL OR OBJECT_ID(N'dbo.result', N'U') IS NULL
   OR OBJECT_ID(N'dbo.result_file', N'U') IS NULL OR OBJECT_ID(N'dbo.[user]', N'U') IS NULL
    THROW 51004, N'Faltan tablas base (production_import, production_record, empresa, result, result_file, user).', 1;

DECLARE @e int = (SELECT empresa_id FROM #cfg);
IF @e IS NULL AND (SELECT COUNT(*) FROM dbo.empresa) = 1 SET @e = (SELECT TOP (1) id FROM dbo.empresa);
IF @e IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.empresa WHERE id = @e)
    THROW 51005, N'#cfg.empresa_id no existe en dbo.empresa.', 1;
IF @e IS NULL AND (COL_LENGTH(N'dbo.production_import', N'empresa_id') IS NULL OR COL_LENGTH(N'dbo.production_record', N'empresa_id') IS NULL)
    THROW 51006, N'Hay varias empresas y production_* no trae empresa_id: pon el id en #cfg.empresa_id.', 1;
UPDATE #cfg SET empresa_id = @e;

BEGIN TRAN;
PRINT N'Transaccion abierta. Empresa por defecto: ' + COALESCE(CAST(@e AS nvarchar(20)), N'(no hace falta)');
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
