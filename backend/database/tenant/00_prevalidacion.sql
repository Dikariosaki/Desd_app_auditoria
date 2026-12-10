USE [Desd_app_Pruebas];
GO

SET NOCOUNT ON;

-- Ejecutar antes de programar la ventana de migración. Este archivo es de solo lectura.
SELECT s.name AS schema_name, t.name AS table_name, SUM(p.rows) AS row_count
FROM sys.tables t
JOIN sys.schemas s ON s.schema_id = t.schema_id
JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
WHERE s.name = N'dbo'
  AND t.name IN (N'user', N'encargado_users', N'production_import', N'production_record',
      N'production_note', N'production_leader_user', N'result', N'result_file',
      N'result_item', N'result_status', N'result_prediction', N'result_duplicate', N'activity_event')
GROUP BY s.name, t.name
ORDER BY t.name;
GO

-- Revisar códigos que deberán ser únicos dentro de una empresa.
SELECT id, COUNT_BIG(*) AS occurrences FROM dbo.production_record GROUP BY id HAVING COUNT_BIG(*) > 1;
SELECT leader_key, COUNT_BIG(*) AS occurrences FROM dbo.production_leader_user GROUP BY leader_key HAVING COUNT_BIG(*) > 1;
SELECT collection_id, COUNT_BIG(*) AS occurrences FROM dbo.result GROUP BY collection_id HAVING COUNT_BIG(*) > 1;
GO

-- Identificar referencias huérfanas antes de crear claves foráneas compuestas.
SELECT N'production_record.import_batch_id' AS relationship_name, COUNT_BIG(*) AS orphan_count
FROM dbo.production_record r LEFT JOIN dbo.production_import i ON i.id = r.import_batch_id WHERE i.id IS NULL
UNION ALL
SELECT N'production_note.import_batch_id', COUNT_BIG(*)
FROM dbo.production_note n LEFT JOIN dbo.production_import i ON i.id = n.import_batch_id
WHERE n.import_batch_id IS NOT NULL AND i.id IS NULL;
GO

-- El proceso externo que escribe dbo.result debe incorporar empresa_id antes del corte.
-- Inventariar también lectores que identifiquen colecciones solo por collection_id.
