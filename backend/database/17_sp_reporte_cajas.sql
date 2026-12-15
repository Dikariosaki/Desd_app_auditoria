/* 17 - Reporte de cajas procesadas y faltantes, una fila por caja (idempotente; no modifica datos).
   Aplicar sobre la base ya convertida con 15_migracion_completa.sql.

   dbo.sp_reporte_cajas
     @EmpresaId  empresa (producto) a consultar.
     @Estado     'todas' (por defecto) | 'procesadas' | 'faltantes'.
     @Desde/@Hasta  rango de la fecha de cierre (inclusive). Las cajas faltantes no tienen fecha de cierre,
                 asi que se omiten cuando se indica un rango.
     @CajaProc   una sola caja de procesamiento (opcional).
     @CoordinadorId  solo las cajas asignadas a ese lider operativo (production_record.coordinator_user_id); NULL = todas.

   Una caja esta PROCESADA cuando todos sus expedientes (carpetas) tienen la carga en COMPLETED; si no, es FALTANTE.
   - Cantidad de carpetas  = expedientes de la caja.
   - Total imagenes        = paginas de los archivos vinculados a los expedientes ya procesados (cuenta cada archivo una vez).
   - Fecha de cierre       = ultima carga completada de la caja (hora de Colombia); solo en cajas procesadas.
   - Supervisor            = lider(es) del expediente (columna LIDER del Excel).
   - Funcionario (cedula)  = usuario(s) asignado(s) al expediente (si no tiene, quien hizo la carga); el usuario se identifica por su cedula. */
SET XACT_ABORT ON;
GO

CREATE OR ALTER PROCEDURE dbo.sp_reporte_cajas
    @EmpresaId int,
    @Estado    nvarchar(12) = N'todas',
    @Desde     date = NULL,
    @Hasta     date = NULL,
    @CajaProc  nvarchar(50) = NULL,
    @CoordinadorId int = NULL
AS
BEGIN
    SET NOCOUNT ON;

    IF @Estado NOT IN (N'todas', N'procesadas', N'faltantes')
        THROW 51100, N'@Estado debe ser todas, procesadas o faltantes.', 1;

    -- Expedientes de la empresa con el estado de su carga.
    SELECT p.id AS RecordId, p.box_id AS BoxId, p.leader_name AS Leader, p.assigned_user_id AS AssignedUserId,
           ev.ResultId, ev.[Status], ev.RecordedAt, ev.UserId AS LoadUserId
    INTO #expedientes
    FROM dbo.production_record p
    LEFT JOIN dbo.production_load_evidence ev ON ev.EmpresaId = p.empresa_id AND ev.RecordId = p.codigo
    WHERE p.empresa_id = @EmpresaId
      AND (@CoordinadorId IS NULL OR p.coordinator_user_id = @CoordinadorId);

    CREATE CLUSTERED INDEX IX_expedientes_box ON #expedientes (BoxId);

    -- Archivos de los expedientes procesados (vinculo por expediente o por caja), una vez por caja.
    SELECT BoxId, FileId, Pages
    INTO #archivos
    FROM
    (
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

    ;WITH Caja AS
    (
        SELECT BoxId,
               COUNT(*) AS Carpetas,
               SUM(CASE WHEN [Status] = N'COMPLETED' THEN 1 ELSE 0 END) AS Procesadas,
               MAX(CASE WHEN [Status] = N'COMPLETED' THEN RecordedAt END) AS UltimaCarga
        FROM #expedientes
        GROUP BY BoxId
    ), Imagenes AS
    (
        SELECT BoxId, SUM(CONVERT(bigint, Pages)) AS Total
        FROM #archivos
        GROUP BY BoxId
    ), Reporte AS
    (
        SELECT b.codigo AS CajaProc, b.pys_box AS CajaPys,
               CASE WHEN c.Procesadas = c.Carpetas THEN N'Procesada' ELSE N'Faltante' END AS Estado,
               c.Carpetas, c.Carpetas - c.Procesadas AS CarpetasPendientes,
               COALESCE(i.Total, 0) AS TotalImagenes,
               CASE WHEN c.Procesadas = c.Carpetas THEN CAST(SWITCHOFFSET(c.UltimaCarga, '-05:00') AS date) END AS FechaCierre,
               c.BoxId
        FROM Caja c
        JOIN dbo.production_box b ON b.id = c.BoxId
        LEFT JOIN Imagenes i ON i.BoxId = c.BoxId
        WHERE (@CajaProc IS NULL OR b.codigo = @CajaProc)
    )
    SELECT r.CajaProc AS [Caja PROC], r.CajaPys AS [Caja PYS], r.Estado,
           r.Carpetas AS [Cantidad de carpetas], r.CarpetasPendientes AS [Carpetas pendientes],
           r.TotalImagenes AS [Total imágenes], r.FechaCierre AS [Fecha de cierre],
           COALESCE(s.Supervisores, N'') AS Supervisor, COALESCE(f.Funcionarios, N'') AS [Funcionario (cédula)]
    FROM Reporte r
    OUTER APPLY
    (
        SELECT STUFF((SELECT DISTINCT N', ' + e.Leader FROM #expedientes e
                      WHERE e.BoxId = r.BoxId AND e.Leader <> N''
                      FOR XML PATH(N''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N'') AS Supervisores
    ) s
    OUTER APPLY
    (
        SELECT STUFF((SELECT DISTINCT N', ' + u.username FROM #expedientes e
                      JOIN dbo.[user] u ON u.id = COALESCE(e.AssignedUserId, e.LoadUserId)
                      WHERE e.BoxId = r.BoxId
                      FOR XML PATH(N''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N'') AS Funcionarios
    ) f
    WHERE (@Estado = N'todas'
           OR (@Estado = N'procesadas' AND r.Estado = N'Procesada')
           OR (@Estado = N'faltantes' AND r.Estado = N'Faltante'))
      AND (@Desde IS NULL OR r.FechaCierre >= @Desde)
      AND (@Hasta IS NULL OR r.FechaCierre <= @Hasta)
    ORDER BY r.Estado DESC, r.CajaProc;
END;
GO

/* Ejemplos:
   EXEC dbo.sp_reporte_cajas @EmpresaId = 1;                                   -- todas
   EXEC dbo.sp_reporte_cajas @EmpresaId = 1, @Estado = N'procesadas', @Desde = '2026-12-01', @Hasta = '2026-12-31';
   EXEC dbo.sp_reporte_cajas @EmpresaId = 1, @Estado = N'faltantes';
   EXEC dbo.sp_reporte_cajas @EmpresaId = 1, @CajaProc = N'C2850';
   EXEC dbo.sp_reporte_cajas @EmpresaId = 1, @CoordinadorId = 5;               -- solo las cajas de ese lider operativo */
