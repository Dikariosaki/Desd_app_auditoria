USE [Desd_app_Pruebas];
GO
SET XACT_ABORT ON;
SET NOCOUNT ON;

IF DB_NAME() <> N'Desd_app_Pruebas'
    THROW 51110, N'Este script debe ejecutarse en Desd_app_Pruebas.', 1;

IF OBJECT_ID(N'dbo.empresa', N'U') IS NULL
   OR OBJECT_ID(N'dbo.result_file', N'U') IS NULL
   OR OBJECT_ID(N'dbo.production_record', N'U') IS NULL
   OR OBJECT_ID(N'dbo.activity_event', N'U') IS NULL
   OR OBJECT_ID(N'dbo.[user]', N'U') IS NULL
    THROW 51111, N'Faltan tablas requeridas para la migración de calidad.', 1;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.empresa', N'min_dpi') IS NULL
    ALTER TABLE dbo.empresa ADD min_dpi int NULL;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.empresa') AND name = N'CK_empresa_min_dpi')
    ALTER TABLE dbo.empresa WITH CHECK ADD CONSTRAINT CK_empresa_min_dpi CHECK (min_dpi IS NULL OR min_dpi >= 0);

IF COL_LENGTH(N'dbo.result_file', N'dpi_approved_by_user_id') IS NULL
    ALTER TABLE dbo.result_file ADD dpi_approved_by_user_id int NULL;
IF COL_LENGTH(N'dbo.result_file', N'dpi_approved_at_utc') IS NULL
    ALTER TABLE dbo.result_file ADD dpi_approved_at_utc datetimeoffset(7) NULL;
IF COL_LENGTH(N'dbo.result_file', N'dpi_approval_reason') IS NULL
    ALTER TABLE dbo.result_file ADD dpi_approval_reason nvarchar(500) NULL;
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.result_file') AND name = N'FK_result_file_dpi_approved_by')
    ALTER TABLE dbo.result_file WITH CHECK ADD CONSTRAINT FK_result_file_dpi_approved_by
        FOREIGN KEY (dpi_approved_by_user_id) REFERENCES dbo.[user](id);

IF COL_LENGTH(N'dbo.production_record', N'work_opened_at') IS NULL
    ALTER TABLE dbo.production_record ADD work_opened_at datetimeoffset(7) NULL;
IF COL_LENGTH(N'dbo.production_record', N'work_opened_by_user_id') IS NULL
    ALTER TABLE dbo.production_record ADD work_opened_by_user_id int NULL;
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.production_record') AND name = N'FK_production_record_work_opened_by')
    ALTER TABLE dbo.production_record WITH CHECK ADD CONSTRAINT FK_production_record_work_opened_by
        FOREIGN KEY (work_opened_by_user_id) REFERENCES dbo.[user](id);

IF COL_LENGTH(N'dbo.activity_event', N'empresa_id') IS NULL
    ALTER TABLE dbo.activity_event ADD empresa_id int NULL;
IF COL_LENGTH(N'dbo.activity_event', N'box_code') IS NULL
    ALTER TABLE dbo.activity_event ADD box_code nvarchar(250) NULL;
IF COL_LENGTH(N'dbo.activity_event', N'production_record_id') IS NULL
    ALTER TABLE dbo.activity_event ADD production_record_id nvarchar(250) NULL;
IF OBJECT_ID(N'dbo.production_assignment_history', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.production_assignment_history', N'observation') IS NULL
    ALTER TABLE dbo.production_assignment_history ADD observation nvarchar(500) NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.activity_event') AND name = N'IX_activity_event_empresa_box_action')
    CREATE INDEX IX_activity_event_empresa_box_action ON dbo.activity_event(empresa_id, box_code, action, occurred_at);

IF OBJECT_ID(N'dbo.desd_schema_migrations', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.desd_schema_migrations', N'version') IS NOT NULL
   AND COL_LENGTH(N'dbo.desd_schema_migrations', N'applied_at') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM dbo.desd_schema_migrations WHERE version = 11)
    INSERT INTO dbo.desd_schema_migrations(version, applied_at)
    VALUES (11, SYSUTCDATETIME());

COMMIT TRANSACTION;
GO
