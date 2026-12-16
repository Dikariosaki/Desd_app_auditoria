/* 23 - Igual que el 21, pero el lider operativo (@CoordinadorId) tambien recibe sus cajas sin expedientes.
   Aplicar despues del 21; si repites 17, 19 o 21, repite el 23.
   Base (21): Reporte de cajas con la planimetria (idempotente; no modifica datos). Aplicar despues de 19 y 20 y ANTES de
   desplegar la API nueva (la API envia @IncluirPlanimetria). Volver a ejecutar 17 o 19 deshace este script: repetir el 21.
   @IncluirPlanimetria = 1 (solo administrador, @CoordinadorId NULL) agrega las cajas de dbo.planimetria que no estan en el
   inventario (sin expedientes). Sus carpetas = PDF de la carpeta (result_file.carpeta, sin el prefijo CAJA), uno por
   nombre (la carga COMPLETED mas reciente); Procesada si tiene PDF y todos estan COMPLETED. Columna nueva [Origen] al final. */
SET XACT_ABORT ON;
SET NOCOUNT ON;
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
    /* 19_expediente_por_caja + 21_reporte_cajas_planimetria + 23_reporte_cajas_lider */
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
        JOIN dbo.result_file f ON f.id = l.result_file_id AND f.empresa_id = @EmpresaId AND f.result_id = e.ResultId
        WHERE e.[Status] = N'COMPLETED'
        UNION
        SELECT e.BoxId, f.id, f.pages
        FROM #expedientes e
        JOIN dbo.production_file_link l ON l.box_id = e.BoxId
        JOIN dbo.result_file f ON f.id = l.result_file_id AND f.empresa_id = @EmpresaId AND f.result_id = e.ResultId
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
            FROM dbo.result_file f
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
IF OBJECT_DEFINITION(OBJECT_ID(N'dbo.sp_reporte_cajas')) NOT LIKE N'%23[_]reporte[_]cajas[_]lider%'
    THROW 52300, N'23_reporte_cajas_lider: el procedimiento no quedo en la version nueva.', 1;
PRINT N'23_reporte_cajas_lider aplicado.';
GO
