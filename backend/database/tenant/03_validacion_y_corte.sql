USE [Desd_app_Pruebas];
GO
SET NOCOUNT ON;

-- Detener aquí si cualquier tabla reporta pendientes. No endurecer columnas con datos incompletos.
SELECT N'encargado_users' AS table_name, COUNT_BIG(*) AS pending_rows FROM dbo.encargado_users WHERE empresa_id IS NULL
UNION ALL SELECT N'production_import', COUNT_BIG(*) FROM dbo.production_import WHERE empresa_id IS NULL
UNION ALL SELECT N'production_record', COUNT_BIG(*) FROM dbo.production_record WHERE empresa_id IS NULL
UNION ALL SELECT N'production_note', COUNT_BIG(*) FROM dbo.production_note WHERE empresa_id IS NULL
UNION ALL SELECT N'production_leader_user', COUNT_BIG(*) FROM dbo.production_leader_user WHERE empresa_id IS NULL
UNION ALL SELECT N'result', COUNT_BIG(*) FROM dbo.result WHERE empresa_id IS NULL
UNION ALL SELECT N'result_file', COUNT_BIG(*) FROM dbo.result_file WHERE empresa_id IS NULL
UNION ALL SELECT N'result_item', COUNT_BIG(*) FROM dbo.result_item WHERE empresa_id IS NULL
UNION ALL SELECT N'result_status', COUNT_BIG(*) FROM dbo.result_status WHERE empresa_id IS NULL
UNION ALL SELECT N'result_prediction', COUNT_BIG(*) FROM dbo.result_prediction WHERE empresa_id IS NULL
UNION ALL SELECT N'result_duplicate', COUNT_BIG(*) FROM dbo.result_duplicate WHERE empresa_id IS NULL
UNION ALL SELECT N'activity_event', COUNT_BIG(*) FROM dbo.activity_event WHERE empresa_id IS NULL;
GO

-- Corte final intencionalmente manual: después de validar cero pendientes y pausar los escritores,
-- hacer empresa_id NOT NULL, agregar FK/índices compuestos y reemplazar unicidad global por:
-- production_record(empresa_id, id), production_leader_user(empresa_id, leader_key),
-- result(empresa_id, collection_id). Hacerlo en ventana de mantenimiento con respaldo verificado.
-- Añadir claves foráneas compuestas en production_note/import y actividad/resultado.
-- Repetir prevalidación para confirmar duplicados dentro de cada empresa antes de crear índices.
