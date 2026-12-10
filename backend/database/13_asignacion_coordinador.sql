/*
  13_asignacion_coordinador.sql
  Asignacion directa de cajas a un coordinador (Administrador -> Coordinador -> Usuario de calidad).
  Solo agrega 3 columnas NULL, 2 claves foraneas y 1 indice a dbo.production_record.
  No crea tablas ni vistas, no modifica datos existentes y es idempotente.
  Objetivo: Desd_app_Pruebas.
*/
USE [Desd_app_Pruebas];
GO
SET XACT_ABORT ON;
SET NOCOUNT ON;

IF DB_NAME() <> N'Desd_app_Pruebas'
    THROW 51130, N'Este script debe ejecutarse en Desd_app_Pruebas.', 1;

IF OBJECT_ID(N'dbo.production_record', N'U') IS NULL
   OR OBJECT_ID(N'dbo.[user]', N'U') IS NULL
    THROW 51131, N'Faltan tablas requeridas para la asignacion de coordinador.', 1;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.production_record', N'coordinator_user_id') IS NULL
    ALTER TABLE dbo.production_record ADD coordinator_user_id int NULL;
IF COL_LENGTH(N'dbo.production_record', N'coordinator_assigned_at') IS NULL
    ALTER TABLE dbo.production_record ADD coordinator_assigned_at datetimeoffset(7) NULL;
IF COL_LENGTH(N'dbo.production_record', N'coordinator_assigned_by_user_id') IS NULL
    ALTER TABLE dbo.production_record ADD coordinator_assigned_by_user_id int NULL;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.production_record') AND name = N'FK_production_record_coordinator')
    ALTER TABLE dbo.production_record WITH CHECK ADD CONSTRAINT FK_production_record_coordinator
        FOREIGN KEY (coordinator_user_id) REFERENCES dbo.[user](id);
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.production_record') AND name = N'FK_production_record_coordinator_by')
    ALTER TABLE dbo.production_record WITH CHECK ADD CONSTRAINT FK_production_record_coordinator_by
        FOREIGN KEY (coordinator_assigned_by_user_id) REFERENCES dbo.[user](id);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.production_record') AND name = N'IX_production_record_empresa_coordinator')
    EXEC (N'CREATE INDEX IX_production_record_empresa_coordinator ON dbo.production_record(empresa_id, coordinator_user_id)');

IF OBJECT_ID(N'dbo.desd_schema_migrations', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.desd_schema_migrations', N'version') IS NOT NULL
   AND COL_LENGTH(N'dbo.desd_schema_migrations', N'applied_at') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM dbo.desd_schema_migrations WHERE version = 13)
    INSERT INTO dbo.desd_schema_migrations(version, applied_at)
    VALUES (13, SYSUTCDATETIME());

COMMIT TRANSACTION;
GO
