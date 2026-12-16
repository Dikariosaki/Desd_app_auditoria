/* 20 - Cajas sin anexos: una caja puede tener lider, lider operativo y digitalizador antes de tener expedientes.
   Idempotente; no modifica datos existentes. Aplicar despues de 19_expediente_por_caja.sql y antes de desplegar la API
   nueva (la API lee las columnas nuevas de production_box). Volver a ejecutar 17, 18 o 19 no deshace este script.

   1. production_box: leader_name, coordinator_user_id, coordinator_assigned_at, assigned_user_id, assigned_at.
   2. Disparador en production_record: el expediente nuevo hereda de su caja lo que llegue vacio, venga del inventario
      o de dbo.production_associate_extra_records (archivos PDF). Nunca pisa un valor. */
SET XACT_ABORT ON;
GO

IF COL_LENGTH(N'dbo.production_box', N'leader_name') IS NULL
    ALTER TABLE dbo.production_box ADD leader_name nvarchar(200) NOT NULL CONSTRAINT DF_production_box_leader DEFAULT (N'');
IF COL_LENGTH(N'dbo.production_box', N'coordinator_user_id') IS NULL
    ALTER TABLE dbo.production_box ADD coordinator_user_id int NULL CONSTRAINT FK_production_box_coordinator REFERENCES dbo.[user](id);
IF COL_LENGTH(N'dbo.production_box', N'coordinator_assigned_at') IS NULL
    ALTER TABLE dbo.production_box ADD coordinator_assigned_at datetimeoffset(3) NULL;
IF COL_LENGTH(N'dbo.production_box', N'assigned_user_id') IS NULL
    ALTER TABLE dbo.production_box ADD assigned_user_id int NULL CONSTRAINT FK_production_box_assigned_user REFERENCES dbo.[user](id);
IF COL_LENGTH(N'dbo.production_box', N'assigned_at') IS NULL
    ALTER TABLE dbo.production_box ADD assigned_at datetimeoffset(3) NULL;
GO

CREATE OR ALTER TRIGGER dbo.TR_production_record_hereda_caja ON dbo.production_record
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;

    UPDATE r
    SET leader_name = CASE WHEN r.leader_name = N'' THEN b.leader_name ELSE r.leader_name END,
        coordinator_user_id = COALESCE(r.coordinator_user_id, b.coordinator_user_id),
        coordinator_assigned_at = CASE WHEN r.coordinator_user_id IS NULL THEN b.coordinator_assigned_at ELSE r.coordinator_assigned_at END,
        assigned_user_id = COALESCE(r.assigned_user_id, b.assigned_user_id),
        assigned_at = CASE WHEN r.assigned_user_id IS NULL THEN b.assigned_at ELSE r.assigned_at END
    FROM dbo.production_record r
    JOIN inserted i ON i.id = r.id
    JOIN dbo.production_box b ON b.id = r.box_id
    WHERE (r.leader_name = N'' AND b.leader_name <> N'')
       OR (r.coordinator_user_id IS NULL AND b.coordinator_user_id IS NOT NULL)
       OR (r.assigned_user_id IS NULL AND b.assigned_user_id IS NOT NULL);
END;
GO
