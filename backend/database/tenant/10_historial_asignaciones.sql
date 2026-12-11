USE [Desd_app_Pruebas];
GO
SET XACT_ABORT ON;
SET NOCOUNT ON;

IF DB_NAME() <> N'Desd_app_Pruebas'
    THROW 51080, N'Este script debe ejecutarse en Desd_app_Pruebas.', 1;

IF OBJECT_ID(N'dbo.production_assignment_history', N'U') IS NOT NULL
    RETURN;

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes i
    WHERE i.object_id = OBJECT_ID(N'dbo.production_record')
      AND i.is_unique = 1 AND i.is_disabled = 0 AND i.has_filter = 0 AND i.is_hypothetical = 0
      AND (SELECT COUNT(*) FROM sys.index_columns ic
           WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0) = 2
      AND INDEX_COL(N'dbo.production_record', i.index_id, 1) = N'empresa_id'
      AND INDEX_COL(N'dbo.production_record', i.index_id, 2) = N'id'
)
    THROW 51081, N'Falta una clave única sobre production_record (empresa_id, id). En una copia nueva aplica primero el paso 05.', 1;

BEGIN TRANSACTION;

CREATE TABLE dbo.production_assignment_history (
    id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_production_assignment_history PRIMARY KEY,
    empresa_id int NOT NULL,
    production_record_id nvarchar(250) NOT NULL,
    changed_by_user_id int NOT NULL,
    previous_assigned_user_id int NULL,
    previous_assigned_at datetimeoffset(7) NULL,
    new_assigned_user_id int NOT NULL,
    changed_at_utc datetimeoffset(7) NOT NULL,
    CONSTRAINT FK_assignment_history_record FOREIGN KEY (empresa_id, production_record_id)
        REFERENCES dbo.production_record(empresa_id, id),
    CONSTRAINT FK_assignment_history_actor FOREIGN KEY (changed_by_user_id) REFERENCES dbo.[user](id),
    CONSTRAINT FK_assignment_history_previous FOREIGN KEY (previous_assigned_user_id) REFERENCES dbo.[user](id),
    CONSTRAINT FK_assignment_history_destination FOREIGN KEY (new_assigned_user_id) REFERENCES dbo.[user](id)
);

CREATE INDEX IX_assignment_history_record ON dbo.production_assignment_history(empresa_id, production_record_id, id);

COMMIT TRANSACTION;
