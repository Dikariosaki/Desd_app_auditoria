/* 26 - Igual que el 22 (resumen de los lideres operativos; idempotente; no modifica datos), con otra regla de caja realizada.
   Aplicar despues del 22. Caja realizada = algun expediente con trabajo terminado o carga COMPLETED y ninguno con carga sin
   terminar; un expediente sin archivo subido no la bloquea (misma regla que el tablero de Produccion).
   Una fila por usuario de la lista #Lideres (aunque este en cero). Una fila por usuario de la lista #Lideres (aunque este en cero).
   Para cambiar los lideres que se muestran, edita la lista y vuelve a ejecutar el script.
   @DesdeUtc / @HastaUtc filtran por fecha de asignacion (>= desde, < hasta), igual que el tablero.
   Procesado (expedientes y paginas) = carga COMPLETED. Caja realizada = todos sus expedientes con trabajo terminado o
   carga COMPLETED. Las cajas sin anexos cuentan como pendientes. */
SET XACT_ABORT ON;
SET NOCOUNT ON;
GO
CREATE OR ALTER PROCEDURE dbo.sp_resumen_lideres_operativos
    @EmpresaId int,
    @DesdeUtc  datetimeoffset = NULL,
    @HastaUtc  datetimeoffset = NULL
AS
BEGIN
    /* 26_lideres_cajas_realizadas */
    SET NOCOUNT ON;

    CREATE TABLE #Lideres (Orden int NOT NULL, Username nvarchar(150) COLLATE DATABASE_DEFAULT NOT NULL);
    INSERT #Lideres (Orden, Username)
    VALUES (1, N'52185385'), (2, N'35425556'), (3, N'80229420'), (4, N'52033326'), (5, N'1090471221');

    SELECT l.Orden, u.id AS UserId, u.username AS Username, COALESCE(m.leader_key, N'') AS Nombre
    INTO #Miembros
    FROM #Lideres l
    JOIN dbo.[user] u ON u.username COLLATE Latin1_General_100_CI_AS = l.Username COLLATE Latin1_General_100_CI_AS
    JOIN dbo.empresa_usuario m ON m.user_id = u.id AND m.empresa_id = @EmpresaId;

    SELECT p.id AS RecordPk, p.codigo, TRIM(b.codigo) AS BoxCode, p.coordinator_user_id AS UserId, e.ResultId,
           CAST(CASE WHEN e.[Status] = N'COMPLETED' THEN 1 ELSE 0 END AS int) AS Procesado,
           CAST(CASE WHEN p.work_completed_at IS NOT NULL OR e.[Status] = N'COMPLETED' THEN 1 ELSE 0 END AS int) AS Done,
           CAST(CASE WHEN e.[Status] IS NULL THEN 1 ELSE 0 END AS int) AS SinCarga
    INTO #Expedientes
    FROM dbo.production_record p
    JOIN #Miembros miembro ON miembro.UserId = p.coordinator_user_id
    JOIN dbo.production_box b ON b.id = p.box_id
    LEFT JOIN dbo.production_load_evidence e ON e.EmpresaId = p.empresa_id AND e.RecordId = p.id
    WHERE p.empresa_id = @EmpresaId
      AND (@DesdeUtc IS NULL OR p.assigned_at >= @DesdeUtc)
      AND (@HastaUtc IS NULL OR p.assigned_at < @HastaUtc);

    -- Una caja por lider: con expedientes, o sin anexos (ningun expediente en la caja).
    SELECT UserId, BoxCode,
           CAST(CASE WHEN MAX(Done) = 1 AND MIN(CASE WHEN Done = 1 OR SinCarga = 1 THEN 1 ELSE 0 END) = 1 THEN 1 ELSE 0 END AS int) AS Realizada
    INTO #Cajas
    FROM #Expedientes WHERE BoxCode <> N''
    GROUP BY UserId, BoxCode;

    SELECT b.coordinator_user_id AS UserId, COUNT(*) AS Cajas
    INTO #SinAnexos
    FROM dbo.production_box b
    JOIN #Miembros miembro ON miembro.UserId = b.coordinator_user_id
    WHERE b.empresa_id = @EmpresaId AND TRIM(b.codigo) <> N''
      AND NOT EXISTS (SELECT 1 FROM dbo.production_record p WHERE p.box_id = b.id)
      AND (@DesdeUtc IS NULL OR b.assigned_at >= @DesdeUtc)
      AND (@HastaUtc IS NULL OR b.assigned_at < @HastaUtc)
    GROUP BY b.coordinator_user_id;

    -- Mismos archivos que cuenta el tablero del lider: vinculados (de la carpeta de la caja) o, sin vinculo, por nombre.
    SELECT f.id AS FileId, f.result_id AS ResultId, TRY_CONVERT(bigint, f.pages) AS Pages, fileKey.Value AS RecordKey, f.carpeta
    INTO #Archivos
    FROM dbo.result_file f
    CROSS APPLY (VALUES (TRIM(REPLACE(f.filename, N'\', N'/')))) AS path(Value)
    CROSS APPLY (VALUES (RIGHT(path.Value, CHARINDEX(N'/', REVERSE(path.Value) + N'/') - 1))) AS leaf(Value)
    CROSS APPLY (VALUES (CHARINDEX(N'.', REVERSE(leaf.Value)))) AS extension(Position)
    CROSS APPLY (VALUES (CASE WHEN extension.Position > 1 AND extension.Position < LEN(leaf.Value)
        THEN LEFT(leaf.Value, LEN(leaf.Value) - extension.Position) ELSE leaf.Value END)) AS baseName(Value)
    CROSS APPLY (VALUES (PATINDEX(N'%[_][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][_][0-9][0-9][0-9][0-9][0-9][0-9]%',
        COALESCE(baseName.Value, N'') COLLATE Latin1_General_100_BIN2))) AS suffix(Position)
    CROSS APPLY (VALUES (CASE WHEN suffix.Position > 0 THEN LEFT(baseName.Value, suffix.Position - 1)
        ELSE baseName.Value END)) AS fileKey(Value)
    WHERE f.empresa_id = @EmpresaId;

    SELECT x.UserId, x.FileId, MAX(x.Pages) AS Pages, MAX(x.Procesado) AS Procesado
    INTO #ArchivosLider
    FROM
    (
        SELECT r.UserId, f.FileId, f.Pages, r.Procesado
        FROM #Expedientes r
        JOIN dbo.production_file_link link ON link.record_id = r.RecordPk
        JOIN #Archivos f ON f.FileId = link.result_file_id
        WHERE link.es_manual = 1 OR NULLIF(TRIM(f.carpeta), N'') IS NULL
           OR (CASE WHEN UPPER(LEFT(LTRIM(f.carpeta), 5)) = N'CAJA ' THEN TRIM(SUBSTRING(LTRIM(f.carpeta), 6, 4000))
                    ELSE TRIM(f.carpeta) END) COLLATE Latin1_General_100_CI_AS = r.BoxCode COLLATE Latin1_General_100_CI_AS
        UNION ALL
        SELECT r.UserId, f.FileId, f.Pages, r.Procesado
        FROM #Expedientes r
        JOIN #Archivos f ON f.ResultId = r.ResultId
            AND f.RecordKey COLLATE Latin1_General_100_CI_AS = r.codigo COLLATE Latin1_General_100_CI_AS
        WHERE NOT EXISTS (SELECT 1 FROM dbo.production_file_link link WHERE link.result_file_id = f.FileId)
    ) x
    GROUP BY x.UserId, x.FileId;

    SELECT m.UserId, m.Username, m.Nombre,
           COALESCE(c.Cajas, 0) + COALESCE(s.Cajas, 0) AS CajasTotal,
           COALESCE(c.Realizadas, 0) AS CajasRealizadas,
           COALESCE(s.Cajas, 0) AS CajasSinAnexos,
           COALESCE(x.Total, 0) AS Expedientes,
           COALESCE(x.Procesados, 0) AS ExpedientesProcesados,
           COALESCE(a.Total, 0) AS PaginasTotal,
           COALESCE(a.Procesadas, 0) AS PaginasProcesadas
    FROM #Miembros m
    LEFT JOIN (SELECT UserId, COUNT(*) AS Cajas, SUM(Realizada) AS Realizadas FROM #Cajas GROUP BY UserId) c ON c.UserId = m.UserId
    LEFT JOIN #SinAnexos s ON s.UserId = m.UserId
    LEFT JOIN (SELECT UserId, COUNT(*) AS Total, SUM(Procesado) AS Procesados FROM #Expedientes WHERE BoxCode <> N'' GROUP BY UserId) x
        ON x.UserId = m.UserId
    LEFT JOIN (SELECT UserId, SUM(Pages) AS Total, SUM(CASE WHEN Procesado = 1 THEN Pages ELSE 0 END) AS Procesadas
               FROM #ArchivosLider GROUP BY UserId) a ON a.UserId = m.UserId
    ORDER BY m.Orden;
END;
GO
IF OBJECT_DEFINITION(OBJECT_ID(N'dbo.sp_resumen_lideres_operativos')) NOT LIKE N'%26[_]lideres[_]cajas[_]realizadas%'
    THROW 52200, N'26_lideres_cajas_realizadas: el procedimiento no quedo en la version nueva.', 1;
PRINT N'26_lideres_cajas_realizadas aplicado.';
GO
