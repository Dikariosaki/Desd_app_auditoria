-- SQL Server. Ejecuta en Desd_app_Pruebas. La vista previa no escribe en las tablas de destino.
-- Para una carga histórica, indica el ID de dbo.result y deja las dos fechas en NULL,
-- o configura un intervalo UTC de hasta siete días. @HastaUtc es exclusivo.
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @EmpresaId int = 1;
DECLARE @ResultId int = NULL;
DECLARE @HastaUtc datetime2(6) = SYSUTCDATETIME();
DECLARE @DesdeUtc datetime2(6) = DATEADD(DAY, -7, @HastaUtc);
DECLARE @Aplicar bit = 0;

IF DB_NAME() <> N'Desd_app_Pruebas'
    THROW 51070, N'Selecciona Desd_app_Pruebas antes de ejecutar este script.', 1;

IF NOT EXISTS (SELECT 1 FROM dbo.empresa WHERE id = @EmpresaId)
    THROW 51071, N'La empresa indicada no existe en esta base.', 1;

IF OBJECT_ID(N'dbo.desd_prediction_fields', N'IF') IS NULL
    OR OBJECT_ID(N'dbo.desd_duplicate_fields', N'IF') IS NULL
    OR OBJECT_ID(N'dbo.result_prediction', N'U') IS NULL
    OR OBJECT_ID(N'dbo.result_duplicate', N'U') IS NULL
    THROW 51072, N'Faltan las funciones de extracción o las tablas de destino del esquema de auditoría.', 1;

IF @ResultId <= 0 OR (@ResultId IS NULL AND @DesdeUtc IS NULL)
    OR (@DesdeUtc IS NULL AND @HastaUtc IS NOT NULL) OR (@DesdeUtc IS NOT NULL AND @HastaUtc IS NULL)
    OR @DesdeUtc >= @HastaUtc OR @HastaUtc > DATEADD(DAY, 7, @DesdeUtc)
    THROW 51073, N'Indica un resultado o un intervalo UTC válido de hasta siete días.', 1;

DROP TABLE IF EXISTS #ResultadosAuditoria, #ItemsAuditoria, #PrediccionesAuditoria, #DuplicadosAuditoria;

SELECT r.id
INTO #ResultadosAuditoria
FROM dbo.[result] r
WHERE r.empresa_id = @EmpresaId AND r.deleted_at IS NULL
  AND (@ResultId IS NULL OR r.id = @ResultId)
  AND (@DesdeUtc IS NULL OR r.created_at >= @DesdeUtc)
  AND (@HastaUtc IS NULL OR r.created_at < @HastaUtc);
CREATE UNIQUE CLUSTERED INDEX IX_ResultadosAuditoria ON #ResultadosAuditoria(id);

SELECT i.id, r.id AS result_id, i.result_file_id
INTO #ItemsAuditoria
FROM #ResultadosAuditoria r
JOIN dbo.result_item i ON i.empresa_id = @EmpresaId AND i.result_id = r.id
LEFT JOIN dbo.result_file f ON f.empresa_id = @EmpresaId AND f.result_id = r.id AND f.id = i.result_file_id
WHERE i.result_file_id IS NULL OR f.id IS NOT NULL
UNION ALL
SELECT i.id, r.id, f.id
FROM #ResultadosAuditoria r
JOIN dbo.result_file f ON f.empresa_id = @EmpresaId AND f.result_id = r.id
JOIN dbo.result_item i ON i.empresa_id = @EmpresaId AND i.result_file_id = f.id
WHERE i.result_id IS NULL;
CREATE UNIQUE CLUSTERED INDEX IX_ItemsAuditoria ON #ItemsAuditoria(id);

SELECT src.result_id, src.result_file_id, p.pagina,
       CONVERT(bit, MAX(CASE WHEN p.modelo = N'rode' THEN 1 ELSE 0 END)) AS rotacion,
       MAX(CASE WHEN p.modelo = N'rode' THEN p.confianza_pct END) AS rotacion_confianza_pct,
       CONVERT(bit, MAX(CASE WHEN p.modelo = N'tilde' THEN 1 ELSE 0 END)) AS inclinacion,
       MAX(CASE WHEN p.modelo = N'tilde' THEN p.confianza_pct END) AS inclinacion_confianza_pct,
       CONVERT(bit, MAX(CASE WHEN p.modelo = N'cude' THEN 1 ELSE 0 END)) AS corte,
       MAX(CASE WHEN p.modelo = N'cude' THEN p.confianza_pct END) AS corte_confianza_pct,
       CONVERT(bit, MAX(CASE WHEN p.modelo = N'legibility' THEN 1 ELSE 0 END)) AS legibilidad,
       MAX(CASE WHEN p.modelo = N'legibility' THEN p.confianza_pct END) AS legibilidad_confianza_pct,
       SUM(p.tiempo_inferencia) AS tiempo_inferencia,
       CONVERT(bit, MAX(CASE WHEN p.modelo = N'blanco' THEN 1 ELSE 0 END)) AS blanco,
       MAX(CASE WHEN p.modelo = N'blanco' THEN p.confianza_pct END) AS blanco_confianza_pct
INTO #PrediccionesAuditoria
FROM #ItemsAuditoria src
JOIN dbo.result_item i ON i.empresa_id = @EmpresaId AND i.id = src.id
CROSS APPLY dbo.desd_prediction_fields(CASE WHEN ISJSON(i.[data]) = 1 THEN i.[data] ELSE N'{}' END) p
WHERE src.result_file_id IS NOT NULL AND p.pagina > 0
GROUP BY src.result_id, src.result_file_id, p.pagina;

SELECT i.id AS result_item_id, d.filename, d.pagina1, d.pagina2, d.similitud, d.[message]
INTO #DuplicadosAuditoria
FROM #ItemsAuditoria src
JOIN dbo.result_item i ON i.empresa_id = @EmpresaId AND i.id = src.id
CROSS APPLY dbo.desd_duplicate_fields(CASE WHEN ISJSON(i.[data]) = 1 THEN i.[data] ELSE N'{}' END) d;

SELECT @EmpresaId AS empresa_id, ISNULL(@Aplicar, 0) AS modo_aplicar,
       (SELECT COUNT(*) FROM #ResultadosAuditoria) AS resultados_en_alcance,
       (SELECT COUNT(*) FROM #ItemsAuditoria) AS items_en_alcance,
       (SELECT COUNT(*) FROM #PrediccionesAuditoria) AS paginas_detectadas,
       (SELECT COUNT(*) FROM #PrediccionesAuditoria src WHERE NOT EXISTS
           (SELECT 1 FROM dbo.result_prediction p WHERE p.empresa_id = @EmpresaId AND p.result_id = src.result_id
            AND p.result_file_id = src.result_file_id AND p.pagina = src.pagina)) AS paginas_por_insertar,
       (SELECT COUNT(*) FROM #DuplicadosAuditoria) AS duplicados_detectados,
       (SELECT COUNT(*) FROM #DuplicadosAuditoria src WHERE NOT EXISTS
           (SELECT 1 FROM dbo.result_duplicate d WHERE d.empresa_id = @EmpresaId AND d.result_item_id = src.result_item_id)) AS duplicados_por_insertar;

IF @Aplicar = 1
BEGIN
    DECLARE @PrediccionesInsertadas int, @DuplicadosInsertados int;
    BEGIN TRY
        BEGIN TRANSACTION;

        INSERT dbo.result_prediction (empresa_id, result_id, result_file_id, pagina,
            rotacion, rotacion_confianza_pct, inclinacion, inclinacion_confianza_pct, corte, corte_confianza_pct,
            legibilidad, legibilidad_confianza_pct, tiempo_inferencia, blanco, blanco_confianza_pct)
        SELECT @EmpresaId, src.result_id, src.result_file_id, src.pagina,
            src.rotacion, src.rotacion_confianza_pct, src.inclinacion, src.inclinacion_confianza_pct, src.corte, src.corte_confianza_pct,
            src.legibilidad, src.legibilidad_confianza_pct, src.tiempo_inferencia, src.blanco, src.blanco_confianza_pct
        FROM #PrediccionesAuditoria src
        WHERE NOT EXISTS (SELECT 1 FROM dbo.result_prediction p WITH (UPDLOCK, HOLDLOCK)
            WHERE p.empresa_id = @EmpresaId AND p.result_id = src.result_id
              AND p.result_file_id = src.result_file_id AND p.pagina = src.pagina);
        SET @PrediccionesInsertadas = @@ROWCOUNT;

        INSERT dbo.result_duplicate (empresa_id, result_item_id, filename, pagina1, pagina2, similitud, [message])
        SELECT @EmpresaId, src.result_item_id, src.filename, src.pagina1, src.pagina2, src.similitud, src.[message]
        FROM #DuplicadosAuditoria src
        WHERE NOT EXISTS (SELECT 1 FROM dbo.result_duplicate d WITH (UPDLOCK, HOLDLOCK)
            WHERE d.empresa_id = @EmpresaId AND d.result_item_id = src.result_item_id);
        SET @DuplicadosInsertados = @@ROWCOUNT;

        COMMIT TRANSACTION;
        SELECT @PrediccionesInsertadas AS paginas_insertadas, @DuplicadosInsertados AS duplicados_insertados;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;

DROP TABLE #ResultadosAuditoria, #ItemsAuditoria, #PrediccionesAuditoria, #DuplicadosAuditoria;
