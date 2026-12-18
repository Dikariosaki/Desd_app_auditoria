/* 27 - Resumen de lideres (26) y reporte de cajas (23) leen dbo.result_file_vigente: una sola copia por caja y archivo
   (la de mas paginas procesadas), sin cargas borradas. Misma logica que 26 y 23; solo cambia de donde leen los archivos.
   Aplicar despues del 25 y del 26. Si repites 17, 19, 21, 22, 23 o 26, repite este. No modifica datos. */
SET XACT_ABORT ON;
SET NOCOUNT ON;
GO
CREATE OR ALTER PROCEDURE dbo.sp_resumen_lideres_operativos
    @EmpresaId int,
    @DesdeUtc  datetimeoffset = NULL,
    @HastaUtc  datetimeoffset = NULL
AS
BEGIN
    /* 27_copia_vigente_lideres */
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
    FROM dbo.result_file_vigente f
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
IF OBJECT_DEFINITION(OBJECT_ID(N'dbo.sp_resumen_lideres_operativos')) NOT LIKE N'%27[_]copia[_]vigente[_]lideres%'
    THROW 52200, N'27_copia_vigente_lideres: el procedimiento no quedo en la version nueva.', 1;
PRINT N'27_copia_vigente_lideres aplicado.';
GO

CREATE OR ALTER PROCEDURE dbo.sp_reporte_cajas
    @EmpresaId int,
    @Estado    nvarchar(12) = N'todas',
    @Desde     date = NULL,
    @Hasta     date = NULL,
    @CajaProc  nvarchar(50) = NULL,
    @CoordinadorId int = NULL,
    @IncluirPlanimetria bit = 0
AS
BEGIN
    /* 19_expediente_por_caja + 21_reporte_cajas_planimetria + 27_copia_vigente_reporte */
    SET NOCOUNT ON;

    IF @Estado NOT IN (N'todas', N'procesadas', N'faltantes')
        THROW 51100, N'@Estado debe ser todas, procesadas o faltantes.', 1;

    SELECT p.id AS RecordId, p.box_id AS BoxId, p.leader_name AS Leader, p.assigned_user_id AS AssignedUserId,
           ev.ResultId, ev.[Status], ev.RecordedAt, ev.UserId AS LoadUserId
    INTO #expedientes
    FROM dbo.production_record p
    LEFT JOIN dbo.production_load_evidence ev ON ev.EmpresaId = p.empresa_id AND ev.RecordId = p.id
    WHERE p.empresa_id = @EmpresaId
      AND (@CoordinadorId IS NULL OR p.coordinator_user_id = @CoordinadorId);
    CREATE CLUSTERED INDEX IX_expedientes_box ON #expedientes (BoxId);

    SELECT BoxId, FileId, Pages
    INTO #archivos
    FROM (
        SELECT e.BoxId, f.id AS FileId, f.pages AS Pages
        FROM #expedientes e
        JOIN dbo.production_file_link l ON l.record_id = e.RecordId
        JOIN dbo.result_file_vigente f ON f.id = l.result_file_id AND f.empresa_id = @EmpresaId AND f.result_id = e.ResultId
        WHERE e.[Status] = N'COMPLETED'
        UNION
        SELECT e.BoxId, f.id, f.pages
        FROM #expedientes e
        JOIN dbo.production_file_link l ON l.box_id = e.BoxId
        JOIN dbo.result_file_vigente f ON f.id = l.result_file_id AND f.empresa_id = @EmpresaId AND f.result_id = e.ResultId
        WHERE e.[Status] = N'COMPLETED'
    ) x;

    -- Cajas de la planimetria sin expedientes: todas para el administrador, las propias para el lider.
    CREATE TABLE #plan (CajaProc nvarchar(50) COLLATE Latin1_General_100_CI_AS NOT NULL,
                        CajaPys  nvarchar(50) COLLATE Latin1_General_100_CI_AS NOT NULL,
                        BoxId int NULL);
    CREATE TABLE #plan_pdf (CajaProc nvarchar(50) COLLATE Latin1_General_100_CI_AS NOT NULL,
                            Archivo nvarchar(500) COLLATE Latin1_General_100_CI_AS NOT NULL,
                            Estado varchar(16) NOT NULL, Fecha datetimeoffset(7) NOT NULL, Paginas int NOT NULL, UserId int NOT NULL);

    IF @IncluirPlanimetria = 1
    BEGIN
        INSERT #plan (CajaProc, CajaPys, BoxId)
        SELECT p.archivo_central COLLATE Latin1_General_100_CI_AS, p.pys_box COLLATE Latin1_General_100_CI_AS, b.id
        FROM dbo.planimetria p
        LEFT JOIN dbo.production_box b ON b.empresa_id = p.empresa_id
             AND b.codigo COLLATE Latin1_General_100_CI_AS = p.archivo_central COLLATE Latin1_General_100_CI_AS
        WHERE p.empresa_id = @EmpresaId
          AND (@CajaProc IS NULL OR p.archivo_central COLLATE Latin1_General_100_CI_AS = @CajaProc)
          AND (@CoordinadorId IS NULL OR b.coordinator_user_id = @CoordinadorId)
          AND NOT EXISTS (SELECT 1 FROM dbo.production_record r WHERE r.box_id = b.id);

        WITH Pdf AS (
            SELECT c.Codigo, CONVERT(nvarchar(500), f.filename) COLLATE Latin1_General_100_CI_AS AS Archivo,
                   COALESCE(s.[status], 'UNKNOWN') AS Estado,
                   TODATETIMEOFFSET(COALESCE(s.last_updated, rs.created_at), '+00:00') AS Fecha,
                   f.pages AS Paginas, rs.user_id AS UserId,
                   ROW_NUMBER() OVER (PARTITION BY c.Codigo, CONVERT(nvarchar(500), f.filename) COLLATE Latin1_General_100_CI_AS
                                      ORDER BY CASE WHEN s.[status] = 'COMPLETED' THEN 0 ELSE 1 END,
                                               COALESCE(s.last_updated, rs.created_at) DESC, f.id DESC) AS posicion
            FROM dbo.result_file_vigente f
            JOIN dbo.[result] rs ON rs.id = f.result_id AND rs.deleted_at IS NULL
            LEFT JOIN dbo.result_status s ON s.result_id = rs.id AND s.empresa_id = rs.empresa_id
            CROSS APPLY (VALUES (TRIM(CONVERT(nvarchar(50), f.carpeta)))) n(carpeta)
            CROSS APPLY (VALUES (CASE WHEN n.carpeta LIKE N'CAJA %' THEN TRIM(SUBSTRING(n.carpeta, 6, 50))
                                      ELSE n.carpeta END COLLATE Latin1_General_100_CI_AS)) c(Codigo)
            WHERE f.empresa_id = @EmpresaId
              AND EXISTS (SELECT 1 FROM #plan p WHERE p.CajaProc = c.Codigo)
        )
        INSERT #plan_pdf (CajaProc, Archivo, Estado, Fecha, Paginas, UserId)
        SELECT Codigo, Archivo, Estado, Fecha, COALESCE(Paginas, 0), UserId FROM Pdf WHERE posicion = 1;
    END;

    WITH Caja AS (
        SELECT BoxId, COUNT(*) AS Carpetas,
               SUM(CASE WHEN [Status] = N'COMPLETED' THEN 1 ELSE 0 END) AS Procesadas,
               MAX(CASE WHEN [Status] = N'COMPLETED' THEN RecordedAt END) AS UltimaCarga
        FROM #expedientes GROUP BY BoxId
    ), Imagenes AS (
        SELECT BoxId, SUM(CONVERT(bigint, Pages)) AS Total FROM #archivos GROUP BY BoxId
    ), PlanCaja AS (
        SELECT p.CajaProc, p.CajaPys, p.BoxId,
               COUNT(d.Archivo) AS Carpetas,
               SUM(CASE WHEN d.Estado = 'COMPLETED' THEN 1 ELSE 0 END) AS Procesadas,
               SUM(CASE WHEN d.Estado = 'COMPLETED' THEN CONVERT(bigint, d.Paginas) ELSE 0 END) AS Imagenes,
               MAX(CASE WHEN d.Estado = 'COMPLETED' THEN d.Fecha END) AS UltimaCarga
        FROM #plan p LEFT JOIN #plan_pdf d ON d.CajaProc = p.CajaProc
        GROUP BY p.CajaProc, p.CajaPys, p.BoxId
    ), Reporte AS (
        SELECT b.codigo COLLATE Latin1_General_100_CI_AS AS CajaProc, b.pys_box COLLATE Latin1_General_100_CI_AS AS CajaPys,
               CASE WHEN c.Procesadas = c.Carpetas THEN N'Procesada' ELSE N'Faltante' END AS Estado,
               c.Carpetas, c.Carpetas - c.Procesadas AS CarpetasPendientes,
               COALESCE(i.Total, 0) AS TotalImagenes,
               CASE WHEN c.Procesadas = c.Carpetas THEN CAST(SWITCHOFFSET(c.UltimaCarga, '-05:00') AS date) END AS FechaCierre,
               c.BoxId, N'Inventario' AS Origen,
               CAST(NULL AS nvarchar(max)) AS Supervisor, CAST(NULL AS nvarchar(max)) AS Funcionarios
        FROM Caja c
        JOIN dbo.production_box b ON b.id = c.BoxId
        LEFT JOIN Imagenes i ON i.BoxId = c.BoxId
        WHERE (@CajaProc IS NULL OR b.codigo = @CajaProc)
        UNION ALL
        SELECT pc.CajaProc, pc.CajaPys,
               CASE WHEN pc.Carpetas > 0 AND pc.Procesadas = pc.Carpetas THEN N'Procesada' ELSE N'Faltante' END,
               pc.Carpetas, pc.Carpetas - pc.Procesadas, pc.Imagenes,
               CASE WHEN pc.Carpetas > 0 AND pc.Procesadas = pc.Carpetas THEN CAST(SWITCHOFFSET(pc.UltimaCarga, '-05:00') AS date) END,
               NULL, N'Planimetría (sin inventario)',
               COALESCE(b.leader_name, N'') COLLATE Latin1_General_100_CI_AS,
               COALESCE(ua.username COLLATE Latin1_General_100_CI_AS,
                        STUFF((SELECT DISTINCT N', ' + u.username COLLATE Latin1_General_100_CI_AS FROM #plan_pdf d
                               JOIN dbo.[user] u ON u.id = d.UserId WHERE d.CajaProc = pc.CajaProc
                               FOR XML PATH(N''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N''), N'')
        FROM PlanCaja pc
        LEFT JOIN dbo.production_box b ON b.id = pc.BoxId
        LEFT JOIN dbo.[user] ua ON ua.id = b.assigned_user_id
    )
    SELECT r.CajaProc AS [Caja PROC], r.CajaPys AS [Caja PYS], r.Estado,
           r.Carpetas AS [Cantidad de carpetas], r.CarpetasPendientes AS [Carpetas pendientes],
           r.TotalImagenes AS [Total imágenes], r.FechaCierre AS [Fecha de cierre],
           COALESCE(r.Supervisor, s.Supervisores COLLATE Latin1_General_100_CI_AS, N'') AS Supervisor,
           COALESCE(r.Funcionarios, f.Funcionarios COLLATE Latin1_General_100_CI_AS, N'') AS [Funcionario (cédula)],
           r.Origen AS Origen
    FROM Reporte r
    OUTER APPLY (SELECT STUFF((SELECT DISTINCT N', ' + e.Leader FROM #expedientes e
                               WHERE e.BoxId = r.BoxId AND e.Leader <> N''
                               FOR XML PATH(N''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N'') AS Supervisores) s
    OUTER APPLY (SELECT STUFF((SELECT DISTINCT N', ' + u.username FROM #expedientes e
                               JOIN dbo.[user] u ON u.id = COALESCE(e.AssignedUserId, e.LoadUserId)
                               WHERE e.BoxId = r.BoxId
                               FOR XML PATH(N''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N'') AS Funcionarios) f
    WHERE (@Estado = N'todas'
           OR (@Estado = N'procesadas' AND r.Estado = N'Procesada')
           OR (@Estado = N'faltantes' AND r.Estado = N'Faltante'))
      AND (@Desde IS NULL OR r.FechaCierre >= @Desde)
      AND (@Hasta IS NULL OR r.FechaCierre <= @Hasta)
    ORDER BY r.Estado DESC, r.Origen, r.CajaProc;
END;
GO
IF OBJECT_DEFINITION(OBJECT_ID(N'dbo.sp_reporte_cajas')) NOT LIKE N'%27[_]copia[_]vigente[_]reporte%'
    THROW 52300, N'27_copia_vigente_reporte: el procedimiento no quedo en la version nueva.', 1;
PRINT N'27_copia_vigente_reporte aplicado.';
GO
