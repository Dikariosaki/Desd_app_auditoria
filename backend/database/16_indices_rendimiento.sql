/* 16 - Indices de rendimiento y columna empresa.cliente_user_id (idempotente; no modifica datos).
   Aplicar sobre la base ya convertida con 15_migracion_completa.sql. */
SET XACT_ABORT ON;

-- Expedientes: filtros por empresa + asignado/coordinador/caja se resuelven sin ir a la tabla.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_production_record_empresa_cover' AND object_id = OBJECT_ID(N'dbo.production_record'))
    CREATE NONCLUSTERED INDEX IX_production_record_empresa_cover ON dbo.production_record (empresa_id)
        INCLUDE (codigo, box_id, assigned_user_id, coordinator_user_id, assigned_at, work_opened_at, work_started_at, work_completed_at);
GO

-- Trazabilidad por archivo/expediente (DPI_OVERRIDE_*): ultimo evento sin escanear la bitacora.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_activity_event_empresa_file_record' AND object_id = OBJECT_ID(N'dbo.activity_event'))
    CREATE NONCLUSTERED INDEX IX_activity_event_empresa_file_record ON dbo.activity_event (empresa_id, result_file_id, production_record_id, action)
        INCLUDE (occurred_at);
GO

-- Cliente (usuario) asignado al producto (empresa). El codigo del producto lo genera la API como UUID.
IF COL_LENGTH(N'dbo.empresa', N'cliente_user_id') IS NULL
BEGIN
    ALTER TABLE dbo.empresa ADD cliente_user_id int NULL;
    ALTER TABLE dbo.empresa ADD CONSTRAINT FK_empresa_cliente_user FOREIGN KEY (cliente_user_id) REFERENCES dbo.[user](id);
END;
GO

-- Estadisticas al dia para que el optimizador use los indices nuevos.
UPDATE STATISTICS dbo.production_record;
UPDATE STATISTICS dbo.production_box;
UPDATE STATISTICS dbo.production_file_link;
UPDATE STATISTICS dbo.activity_event;
GO
