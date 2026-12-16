/* Barrido de lo procesado (solo lectura).
   Parte de dbo.result_file: la columna carpeta trae la caja proc (con o sin el prefijo 'CAJA ').
   Procesado = la carga (result) del PDF tiene estado COMPLETED. */
SET NOCOUNT ON;
DECLARE @empresa_id int = 1;
DECLARE @caja nvarchar(50) = NULL;   -- NULL = todas las cajas

SELECT c.caja_proc COLLATE Latin1_General_100_CI_AS AS caja_proc, f.filename, f.pages, f.created_at,
       COALESCE(s.[status], 'SIN ESTADO') AS estado, u.username AS cargado_por
INTO #archivos
FROM dbo.result_file f
JOIN dbo.[result] rs ON rs.id = f.result_id AND rs.deleted_at IS NULL
LEFT JOIN dbo.result_status s ON s.result_id = rs.id AND s.empresa_id = rs.empresa_id
LEFT JOIN dbo.[user] u ON u.id = rs.user_id
CROSS APPLY (VALUES (TRIM(CONVERT(nvarchar(200), f.carpeta)))) n(carpeta)
CROSS APPLY (VALUES (CASE WHEN UPPER(LEFT(n.carpeta, 5)) = N'CAJA ' THEN TRIM(SUBSTRING(n.carpeta, 6, 200))
                          ELSE n.carpeta END)) c(caja_proc)
WHERE f.empresa_id = @empresa_id AND (@caja IS NULL OR c.caja_proc = @caja);

/* 1. Resumen por caja */
SELECT a.caja_proc,
       CASE WHEN b.id IS NOT NULL THEN 'Inventario'
            WHEN p.archivo_central IS NOT NULL THEN 'Solo planimetria'
            ELSE 'No es una caja conocida' END AS origen,
       COALESCE(b.pys_box COLLATE DATABASE_DEFAULT, p.pys_box COLLATE DATABASE_DEFAULT) AS caja_pys, b.leader_name AS lider_caja,
       COUNT(*) AS pdf,
       SUM(CASE WHEN a.estado = 'COMPLETED' THEN 1 ELSE 0 END) AS pdf_procesados,
       SUM(CASE WHEN a.estado <> 'COMPLETED' THEN 1 ELSE 0 END) AS pdf_sin_terminar,
       SUM(a.pages) AS paginas,
       MIN(a.created_at) AS primera_carga, MAX(a.created_at) AS ultima_carga
FROM #archivos a
LEFT JOIN dbo.production_box b ON b.empresa_id = @empresa_id AND b.codigo COLLATE Latin1_General_100_CI_AS = a.caja_proc
LEFT JOIN dbo.planimetria p ON p.empresa_id = @empresa_id AND p.archivo_central COLLATE Latin1_General_100_CI_AS = a.caja_proc
GROUP BY a.caja_proc, b.id, b.pys_box, b.leader_name, p.archivo_central, p.pys_box
ORDER BY a.caja_proc;

/* 2. Detalle por PDF */
SELECT caja_proc, filename, pages, estado, created_at AS fecha_carga, cargado_por
FROM #archivos
ORDER BY caja_proc, filename;

DROP TABLE #archivos;
