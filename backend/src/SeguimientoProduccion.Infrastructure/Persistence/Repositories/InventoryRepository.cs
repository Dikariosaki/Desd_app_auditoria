using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class InventoryRepository(ProductionDbContext db) : IInventoryRepository
{
    public async Task<ProductionDashboardOverview> GetProductionOverviewAsync(ProductionDashboardQuery query,
        IReadOnlySet<int> scope, bool allUsers, int peoplePage, int activityPage, CancellationToken cancellationToken,
        int? coordinatorUserId = null)
    {
        const int batchSize = 25;
        var sql = InventorySql.FilesCte + """

            SELECT assigned_user_id, result_id, EvidenceStatus, FileId, PendingReview, PendingPages
            INTO #production_scope
            FROM DashboardScope;

            CREATE INDEX IX_scope_file ON #production_scope(FileId);

            -- El nombre de la carga identifica el envío, no la caja. Una parte puede traer varias carpetas.
            WITH Loads AS (
                SELECT r.id, r.user_id, r.created_at, r.collection_id, COALESCE(s.[status], 'SIN ESTADO') AS LoadStatus,
                       CASE WHEN CHARINDEX(N'_', r.collection_id) > 0 AND suffix.part LIKE N'[bB][0-9]%' AND SUBSTRING(suffix.part, 2, 250) NOT LIKE N'%[^0-9]%'
                            THEN LEFT(r.collection_id, LEN(r.collection_id) - LEN(suffix.part) - 1)
                            ELSE r.collection_id END AS RunKey
                FROM dbo.[result] r
                CROSS APPLY (SELECT RIGHT(r.collection_id, CHARINDEX(N'_', REVERSE(r.collection_id) + N'_') - 1) AS part) suffix
                OUTER APPLY (
                    SELECT TOP (1) st.[status] FROM dbo.result_status st
                    WHERE st.result_id = r.id AND st.empresa_id = r.empresa_id
                    ORDER BY st.last_updated DESC, st.id DESC
                ) s
                WHERE r.empresa_id = @empresaId AND r.deleted_at IS NULL
            )
            SELECT r.id AS ResultId, r.RunKey, folder.BoxCode, r.user_id, r.created_at, r.LoadStatus,
                   f.id AS FileId, COALESCE(f.pages, 0) AS Pages
            INTO #production_files
            FROM Loads r
            LEFT JOIN dbo.result_file_vigente f ON f.result_id = r.id AND f.empresa_id = @empresaId
            CROSS APPLY (SELECT UPPER(TRIM(f.carpeta)) AS name) rawFolder
            CROSS APPLY (SELECT COALESCE(NULLIF(CASE WHEN LEFT(rawFolder.name, 5) = N'CAJA '
                                THEN TRIM(SUBSTRING(rawFolder.name, 6, 50)) ELSE rawFolder.name END, N''),
                                LEFT(r.RunKey, CHARINDEX(N'_', r.RunKey + N'_') - 1)) COLLATE Latin1_General_100_CI_AS AS BoxCode) folder
            WHERE (@collectionId IS NULL OR CHARINDEX(@collectionId, r.collection_id) > 0)
              -- Una carga cuyos archivos están todos repetidos en otra más completa no se muestra.
              AND (f.id IS NOT NULL OR NOT EXISTS (SELECT 1 FROM dbo.result_file x WHERE x.result_id = r.id AND x.empresa_id = @empresaId))
              AND (
                  EXISTS (SELECT 1 FROM #production_scope sc WHERE sc.FileId = f.id)
                  OR (f.id IS NULL AND EXISTS (SELECT 1 FROM #production_scope sc WHERE sc.result_id = r.id))
                  OR (
                      -- Sin expediente no hay fecha de recepción. Nunca extender el permiso a toda la carga.
                      (f.id IS NOT NULL OR r.LoadStatus = 'UPLOADING') AND @fromDate IS NULL AND @toDate IS NULL AND @boxState IS NULL
                      AND (@query IS NULL OR CHARINDEX(@query, f.filename) > 0 OR CHARINDEX(@query, folder.BoxCode) > 0)
                      AND (@boxSearch IS NULL OR CHARINDEX(@boxSearch, folder.BoxCode) > 0 OR EXISTS (
                          SELECT 1 FROM dbo.production_box b WHERE b.empresa_id = @empresaId
                          AND b.codigo = folder.BoxCode AND CHARINDEX(@boxSearch, b.pys_box) > 0))
                      AND (
                          (@allUsers = 1 AND @selectedUserId IS NULL AND @coordinatorUserId IS NULL AND @assignmentState = N'all')
                          OR (NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WHERE l.result_file_id = f.id AND l.record_id IS NOT NULL)
                              AND EXISTS (
                                  SELECT 1 FROM dbo.production_box b
                                  WHERE b.empresa_id = @empresaId AND b.codigo = folder.BoxCode
                                    AND (@coordinatorUserId IS NULL OR b.coordinator_user_id = @coordinatorUserId)
                                    AND (@selectedUserId IS NULL OR b.assigned_user_id = @selectedUserId)
                                    AND (@allUsers = 1 OR b.assigned_user_id IN (SELECT TRY_CONVERT(int, [value]) FROM OPENJSON(@visibleUserIds)))
                                    AND (@assignmentState = N'all' OR (@assignmentState = N'assigned' AND b.assigned_user_id IS NOT NULL)
                                         OR (@assignmentState = N'unassigned' AND b.assigned_user_id IS NULL))
                              ))
                      )
                  )
              ) OPTION (RECOMPILE);

            WITH FileProgress AS (
                SELECT f.*, p.Processed, p.Predicted,
                       (SELECT COUNT(*) FROM dbo.result_duplicate d WHERE d.result_file_id = f.FileId) AS Duplicates,
                       CASE WHEN f.Pages > 0 AND p.Processed >= f.Pages THEN 1 ELSE 0 END AS Done
                FROM #production_files f
                CROSS APPLY (
                    SELECT COUNT(*) AS Processed, COUNT(CASE WHEN pg.fallo = 0 THEN 1 END) AS Predicted
                    FROM dbo.result_page pg WHERE pg.result_file_id = f.FileId AND pg.pagina >= 1
                ) p
            ), Boxes AS (
                SELECT MIN(ResultId) AS ResultId, BoxCode AS CollectionId, MIN(created_at) AS CreatedAt,
                       MIN(user_id) AS UserId, COUNT(FileId) AS Files, SUM(Done) AS FilesProcessed,
                       SUM(Pages) AS Pages, SUM(Processed) AS ItemsProcessed, SUM(Predicted) AS PredictedPages,
                       SUM(Duplicates) AS Duplicates,
                       CASE WHEN MAX(CASE WHEN LoadStatus = 'UPLOADING' THEN 1 ELSE 0 END) = 1 THEN 'UPLOADING'
                            WHEN MIN(Done) = 1 AND SUM(Predicted) >= SUM(Pages) THEN 'COMPLETED'
                            WHEN MAX(CASE WHEN LoadStatus = 'FAILED' AND (Done = 0 OR Predicted < Pages) THEN 1 ELSE 0 END) = 1
                                 OR SUM(Predicted) < SUM(Processed) THEN 'FAILED'
                            WHEN SUM(Processed) > 0 OR MAX(CASE WHEN LoadStatus = 'RUNNING' THEN 1 ELSE 0 END) = 1 THEN 'RUNNING'
                            ELSE 'PENDING' END AS Status
                FROM FileProgress
                WHERE @reviewState = N'all' OR (@reviewState = N'reviewed' AND Pages > 0 AND Predicted = Pages)
                   OR (@reviewState = N'pending' AND (Pages = 0 OR Predicted < Pages))
                GROUP BY BoxCode
            )
            SELECT b.*, b.Pages AS Items, COALESCE(CASE WHEN LEN(LTRIM(RTRIM(CONCAT(u.nombres, N' ', u.apellidos)))) = 0 THEN u.username COLLATE SQL_Latin1_General_CP1_CI_AS
                                  ELSE CONCAT(LTRIM(RTRIM(CONCAT(u.nombres, N' ', u.apellidos))), N' (', u.username COLLATE SQL_Latin1_General_CP1_CI_AS, N')') END,
                              N'Usuario no disponible') AS Username
            INTO #production_activity
            FROM Boxes b LEFT JOIN dbo.[user] u ON u.id = b.UserId
            WHERE @loadStatus IS NULL OR b.Status = @loadStatus OR (@loadStatus = N'NOT_COMPLETED' AND b.Status <> 'COMPLETED');

            WITH People AS
            (
                SELECT assigned_user_id, COUNT(*) AS AssignedFiles,
                       SUM(CASE WHEN EvidenceStatus = 'COMPLETED' THEN 1 ELSE 0 END) AS AttendedFiles,
                       SUM(CASE WHEN PendingReview = 1 THEN 1 ELSE 0 END) AS PendingFiles,
                       SUM(CONVERT(bigint, COALESCE(PendingPages, 0))) AS PendingPages,
                       SUM(CASE WHEN FileId IS NULL THEN 1 ELSE 0 END) AS UnknownPageFiles,
                       COUNT(DISTINCT CASE WHEN EvidenceStatus = 'COMPLETED' THEN result_id END) AS Loads
                FROM #production_scope
                WHERE assigned_user_id IS NOT NULL
                GROUP BY assigned_user_id
            )
            SELECT (SELECT COUNT(*) AS Collections,
                   COUNT(CASE WHEN Status IN ('UPLOADING','PENDING','RUNNING') THEN 1 END) AS ActiveCollections,
                   COUNT(CASE WHEN Status = 'FAILED' THEN 1 END) AS FailedCollections,
                   COALESCE(SUM(CONVERT(bigint, Files)), 0) AS Files,
                   COALESCE(SUM(CONVERT(bigint, FilesProcessed)), 0) AS FilesProcessed,
                   COALESCE(SUM(CONVERT(bigint, Items)), 0) AS Items,
                   COALESCE(SUM(CONVERT(bigint, ItemsProcessed)), 0) AS ItemsProcessed,
                   COALESCE(SUM(CONVERT(bigint, PredictedPages)), 0) AS PredictedPages,
                   COALESCE(SUM(CONVERT(bigint, Duplicates)), 0) AS DuplicateItems,
                   (SELECT COUNT(*) FROM People) AS PeopleTotal,
                   JSON_QUERY(COALESCE((SELECT p.assigned_user_id AS UserId, COALESCE(CASE WHEN LEN(LTRIM(RTRIM(CONCAT(u.nombres, N' ', u.apellidos)))) = 0 THEN u.username COLLATE SQL_Latin1_General_CP1_CI_AS
                                  ELSE CONCAT(LTRIM(RTRIM(CONCAT(u.nombres, N' ', u.apellidos))), N' (', u.username COLLATE SQL_Latin1_General_CP1_CI_AS, N')') END,
                              CONCAT(N'Cuenta ', p.assigned_user_id)) AS Person,
                                      p.AssignedFiles, p.AttendedFiles, p.PendingFiles, p.PendingPages, p.UnknownPageFiles, p.Loads
                               FROM People p LEFT JOIN dbo.[user] u ON u.id = p.assigned_user_id
                               ORDER BY p.PendingFiles DESC, p.assigned_user_id
                               OFFSET @peopleOffset ROWS FETCH NEXT @pageSize ROWS ONLY FOR JSON PATH), N'[]')) AS People,
                   COUNT(CASE WHEN (@activityStatus IS NULL OR @activityStatus IN (N'', N'all') OR (@activityStatus = N'COMPLETED' AND Status = 'COMPLETED')
                       OR (@activityStatus = N'FAILED' AND Status = 'FAILED')
                       OR (@activityStatus = N'IN_PROGRESS' AND Status NOT IN ('COMPLETED', 'FAILED'))) THEN 1 END) AS RecentTotal,
                   JSON_QUERY(COALESCE((SELECT * FROM #production_activity
                               WHERE (@activityStatus IS NULL OR @activityStatus IN (N'', N'all') OR (@activityStatus = N'COMPLETED' AND Status = 'COMPLETED')
                       OR (@activityStatus = N'FAILED' AND Status = 'FAILED')
                       OR (@activityStatus = N'IN_PROGRESS' AND Status NOT IN ('COMPLETED', 'FAILED')))
                               ORDER BY CreatedAt DESC, ResultId DESC, CollectionId
                               OFFSET @pageOffset ROWS FETCH NEXT @pageSize ROWS ONLY FOR JSON PATH), N'[]')) AS Recent
            FROM #production_activity
            FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS [Value];

            DROP TABLE #production_activity, #production_files, #production_scope, #inventory_evidence;
            """;
        static DateTimeOffset? Date(DateOnly? value) => value is DateOnly day
            ? new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
        var parameters = InventorySql.Parameters(db.CurrentEmpresaId, query.Query, query.UserId, scope, allUsers, allUsers,
            Date(query.From), Date(query.To?.AddDays(1)), query.AssignmentState, query.ReviewState,
            query.ProcessingBox, null, query.CollectionId, query.LoadStatus, activityPage, batchSize, query.BoxState, coordinatorUserId);
        var rows = await db.Database.SqlQueryRaw<string>(sql, [..parameters,
            new SqlParameter("@peopleOffset", SqlDbType.Int) { Value = (peoplePage - 1) * batchSize },
            new SqlParameter("@activityStatus", SqlDbType.NVarChar, 16) { Value = (object?)query.ActivityStatus ?? DBNull.Value }])
            .ToListAsync(cancellationToken);
        return JsonSerializer.Deserialize<ProductionDashboardOverview>(string.Concat(rows))
            ?? throw new InvalidOperationException("No fue posible leer el resumen de producción.");
    }

    public async Task<(IReadOnlyList<ProductionInventoryBoxAggregate> Items, int Total)> GetInventoryBoxesAsync(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, string assignmentState,
        string reviewState, string? processingBox, string? collectionId, string? loadStatus, int page, int pageSize,
        CancellationToken cancellationToken, string? boxState = null, int? coordinatorUserId = null)
    {
        if (db.CurrentEmpresaId <= 0) return ([], 0);
        var sql = InventorySql.FilesCte + """
            -- Se materializa una sola vez: si no, el CTE completo se recalcula en cada referencia (ScopedFiles, FilteredBoxes…).
            SELECT * INTO #scoped_rows FROM DashboardScope
            WHERE (@assignmentState = N'all' OR (@assignmentState = N'unassigned' AND assigned_user_id IS NULL)
                   OR (@assignmentState = N'assigned' AND assigned_user_id IS NOT NULL))
              AND (@reviewState = N'all' OR (@reviewState = N'pending' AND PendingReview = 1)
                   OR (@reviewState = N'reviewed' AND PendingReview = 0));

            WITH ScopedFiles AS
            (
                -- Same definition as the coordinator dashboard: result_file.pages counted once per FileId;
                -- "processed" when at least one linked record has work_completed_at.
                SELECT FileId, MAX(CONVERT(bigint, COALESCE(Pages, 0))) AS Pages,
                       MAX(CASE WHEN work_completed_at IS NOT NULL THEN 1 ELSE 0 END) AS Processed
                FROM #scoped_rows
                WHERE FileId IS NOT NULL
                GROUP BY FileId
            ), FilteredBoxes AS
            (
                SELECT ProcessingBoxKey, CONVERT(int, COUNT(*)) AS FileCount,
                       SUM(CASE WHEN assigned_user_id IS NULL THEN 1 ELSE 0 END) AS UnassignedFiles,
                       SUM(CASE WHEN PendingReview = 1 THEN 1 ELSE 0 END) AS PendingFiles,
                       SUM(CASE WHEN PendingPages IS NULL THEN 0 ELSE PendingPages END) AS PendingPages,
                       SUM(CASE WHEN FileId IS NULL THEN 1 ELSE 0 END) AS UnknownPageFiles,
                       CONVERT(bit, CASE WHEN MAX(BoxPending) = 0 THEN 1 ELSE 0 END) AS Completed,
                       SUM(CASE WHEN EvidenceStatus = 'COMPLETED' THEN 1 ELSE 0 END) AS BoxProcessedFiles,
                       NULL AS PysBox, NULL AS LeaderName, NULL AS CoordinatorName, NULL AS AssignedUsername
                FROM #scoped_rows
                GROUP BY ProcessingBoxKey

                UNION ALL
                -- La asignación puede preceder al primer expediente. Contar la caja una sola vez.
                SELECT TRIM(b.codigo), 0, 0, 0, 0, 0, CAST(0 AS bit), 0,
                       b.pys_box, b.leader_name,
                       CASE WHEN LEN(LTRIM(RTRIM(CONCAT(coordinator.nombres, N' ', coordinator.apellidos)))) = 0 THEN coordinator.username COLLATE SQL_Latin1_General_CP1_CI_AS
                            ELSE CONCAT(LTRIM(RTRIM(CONCAT(coordinator.nombres, N' ', coordinator.apellidos))), N' (', coordinator.username COLLATE SQL_Latin1_General_CP1_CI_AS, N')') END,
                       CASE WHEN LEN(LTRIM(RTRIM(CONCAT(assignee.nombres, N' ', assignee.apellidos)))) = 0 THEN assignee.username COLLATE SQL_Latin1_General_CP1_CI_AS
                            ELSE CONCAT(LTRIM(RTRIM(CONCAT(assignee.nombres, N' ', assignee.apellidos))), N' (', assignee.username COLLATE SQL_Latin1_General_CP1_CI_AS, N')') END
                FROM dbo.production_box b
                LEFT JOIN dbo.[user] coordinator ON coordinator.id = b.coordinator_user_id
                LEFT JOIN dbo.[user] assignee ON assignee.id = b.assigned_user_id
                WHERE b.empresa_id = @empresaId AND @allUsers = 1
                  AND (@coordinatorUserId IS NULL OR b.coordinator_user_id = @coordinatorUserId)
                  AND (b.coordinator_user_id IS NOT NULL OR b.assigned_user_id IS NOT NULL OR TRIM(b.leader_name) <> N'')
                  AND NOT EXISTS (SELECT 1 FROM dbo.production_record pr WHERE pr.box_id = b.id)
                  AND (@boxState IS NULL OR @boxState IN (N'pending', N'empty'))
                  AND (@loadStatus IS NULL OR @loadStatus = N'NOT_COMPLETED')
                  AND @collectionId IS NULL AND @reviewState = N'all' AND @fromDate IS NULL AND @toDate IS NULL
                  AND (@selectedUserId IS NULL OR b.assigned_user_id = @selectedUserId)
                  AND (@assignmentState = N'all' OR (@assignmentState = N'assigned' AND b.assigned_user_id IS NOT NULL)
                       OR (@assignmentState = N'unassigned' AND b.assigned_user_id IS NULL))
                  AND (@boxSearch IS NULL OR CHARINDEX(@boxSearch, b.codigo COLLATE Latin1_General_100_CI_AS) > 0
                       OR CHARINDEX(@boxSearch, b.pys_box COLLATE Latin1_General_100_CI_AS) > 0)
                  AND (@query IS NULL OR CHARINDEX(@query, b.codigo) > 0 OR CHARINDEX(@query, b.pys_box) > 0
                       OR CHARINDEX(@query, b.leader_name) > 0 OR CHARINDEX(@query, coordinator.username) > 0
                       OR CHARINDEX(@query, assignee.username) > 0
                       OR CHARINDEX(@query, CONCAT(coordinator.nombres, N' ', coordinator.apellidos)) > 0
                       OR CHARINDEX(@query, CONCAT(assignee.nombres, N' ', assignee.apellidos)) > 0)
            )
            SELECT ProcessingBoxKey AS ProcessingBox, FileCount, UnassignedFiles, PendingFiles, PendingPages, UnknownPageFiles,
                   PysBox, LeaderName, CoordinatorName, AssignedUsername,
                   CONVERT(int, COUNT(*) OVER()) AS TotalCount,
                   CONVERT(int, SUM(FileCount) OVER()) AS TotalFiles,
                   CONVERT(int, SUM(UnassignedFiles) OVER()) AS TotalUnassignedFiles,
                   CONVERT(int, SUM(PendingFiles) OVER()) AS TotalPendingFiles,
                   CONVERT(int, SUM(PendingPages) OVER()) AS TotalPendingPages,
                   CONVERT(int, SUM(UnknownPageFiles) OVER()) AS TotalUnknownPageFiles,
                   CONVERT(bigint, (SELECT COALESCE(SUM(Pages), 0) FROM ScopedFiles)) AS TotalPages,
                   CONVERT(bigint, (SELECT COALESCE(SUM(Pages), 0) FROM ScopedFiles WHERE Processed = 1)) AS ProcessedPages,
                   Completed, SUM(BoxProcessedFiles) OVER() AS ProcessedFiles,
                   SUM(CONVERT(int, Completed)) OVER() AS CompletedBoxes
            FROM FilteredBoxes
            ORDER BY ProcessingBoxKey
            OFFSET @pageOffset ROWS FETCH NEXT @pageSize ROWS ONLY;

            DROP TABLE #scoped_rows, #inventory_evidence;
            """;
        var rows = await db.Database.SqlQueryRaw<ProductionInventoryBoxAggregate>(sql,
            InventorySql.Parameters(db.CurrentEmpresaId, query, selectedUserId, visibleUserIds, allUsers, includeUnassigned, fromUtc, toUtc,
                assignmentState, reviewState, processingBox, null, collectionId, loadStatus, page, pageSize, boxState, coordinatorUserId)).ToListAsync(cancellationToken);
        return (rows, rows.FirstOrDefault()?.TotalCount ?? 0);
    }

    public async Task<(IReadOnlyList<ProductionInventoryFileQueryRow> Items, int Total)> GetInventoryFilesForBoxAsync(
        string processingBox, string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds,
        bool allUsers, bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        string assignmentState, string reviewState, string? collectionId, string? loadStatus,
        int page, int pageSize, CancellationToken cancellationToken, string? boxState = null, string? boxSearch = null,
        int? coordinatorUserId = null)
    {
        if (db.CurrentEmpresaId <= 0) return ([], 0);
        var sql = InventorySql.FilesCte + """
            SELECT record_pk AS [Key], id AS Id, FileName, Pages AS TotalPages, AuditStatus, assigned_user_id AS AssignedUserId,
                   CASE
                       WHEN EvidenceStatus = 'COMPLETED' AND assigned_user_id IS NOT NULL AND assigned_at IS NULL THEN N'Cargada · antigüedad sin determinar'
                       WHEN EvidenceStatus = 'COMPLETED' AND recorded_at < assigned_at THEN N'Ya estaba cargada'
                       WHEN EvidenceStatus = 'COMPLETED' THEN N'Cargada'
                       WHEN EvidenceStatus = 'FAILED' THEN N'Intento fallido'
                       WHEN EvidenceStatus IN ('UPLOADING', 'PENDING', 'RUNNING') THEN N'Carga en curso'
                       WHEN EvidenceStatus IS NULL THEN N'Pendiente'
                       ELSE N'Intento sin estado confirmado'
                   END AS Status,
                   PendingPages, PendingReview, CONVERT(int, COUNT(*) OVER()) AS TotalCount,
                   CONVERT(bit, CASE WHEN EvidenceStatus = 'COMPLETED' THEN 1 ELSE 0 END) AS Processed
            FROM DashboardScope
            WHERE ProcessingBoxKey = @processingBox
              AND (@assignmentState = N'all' OR (@assignmentState = N'unassigned' AND assigned_user_id IS NULL)
                   OR (@assignmentState = N'assigned' AND assigned_user_id IS NOT NULL))
              AND (@reviewState = N'all' OR (@reviewState = N'pending' AND PendingReview = 1)
                   OR (@reviewState = N'reviewed' AND PendingReview = 0))
            ORDER BY id, record_pk
            OFFSET @pageOffset ROWS FETCH NEXT @pageSize ROWS ONLY;

            DROP TABLE #inventory_evidence;
            """;
        var parameters = InventorySql.Parameters(db.CurrentEmpresaId, query, selectedUserId, visibleUserIds, allUsers, includeUnassigned,
            fromUtc, toUtc, assignmentState, reviewState, boxSearch, processingBox, collectionId, loadStatus, page, pageSize, boxState, coordinatorUserId);
        var rows = await db.Database.SqlQueryRaw<ProductionInventoryFileQueryRow>(sql, parameters).ToListAsync(cancellationToken);
        return (rows, rows.FirstOrDefault()?.TotalCount ?? 0);
    }

    // Un archivo cuenta una sola vez por caja: si la caja está copiada en varias carpetas del NAS y un archivo
    // se repite (mismo nombre), se toma la copia con más páginas.
    private const string NasFilesCte = """
        WITH Archivos AS (
            SELECT b.BOX_KEY, f.FILE_NAME, MAX(COALESCE(f.PAGES, 0)) AS Pages
            FROM dbo.NAS_FILE f
            JOIN dbo.NAS_BOX b ON b.NAS_BOX_ID = f.NAS_BOX_ID
            WHERE f.ACTIVO = 1 AND b.ACTIVO = 1
            GROUP BY b.BOX_KEY, f.FILE_NAME
        )
        """;

    public async Task<NasTotals> GetNasTotalsAsync(CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational()) return new(0, 0, 0);
        // Solo cajas de la planimetría (las del NAS que no están en ella no cuentan), para que el dashboard coincida con el reporte de cajas.
        var rows = await db.Database.SqlQueryRaw<NasTotals>("""
            WITH Planimetria AS (
                SELECT DISTINCT TRIM(archivo_central) COLLATE Latin1_General_100_CI_AS AS BoxKey
                FROM dbo.planimetria WHERE empresa_id = @empresaId
            ),
            Archivos AS (
                SELECT b.BOX_KEY, f.FILE_NAME, MAX(COALESCE(f.PAGES, 0)) AS Pages
                FROM dbo.NAS_FILE f
                JOIN dbo.NAS_BOX b ON b.NAS_BOX_ID = f.NAS_BOX_ID
                WHERE f.ACTIVO = 1 AND b.ACTIVO = 1
                  AND b.BOX_KEY COLLATE Latin1_General_100_CI_AS IN (SELECT BoxKey FROM Planimetria)
                GROUP BY b.BOX_KEY, f.FILE_NAME
            )
            SELECT (SELECT CONVERT(int, COUNT(DISTINCT n.BOX_KEY)) FROM dbo.NAS_BOX n
                    WHERE n.ACTIVO = 1 AND n.BOX_KEY COLLATE Latin1_General_100_CI_AS IN (SELECT BoxKey FROM Planimetria)) AS Boxes,
                   CONVERT(int, COUNT(*)) AS Files,
                   CONVERT(bigint, COALESCE(SUM(CONVERT(bigint, Pages)), 0)) AS Pages,
                   CONVERT(int, 0) AS BoxesInPlanimetria
            FROM Archivos
            """, new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId }).ToListAsync(cancellationToken);
        return rows.Single();
    }

    public async Task<IReadOnlyDictionary<string, NasBoxTotal>> GetNasBoxTotalsAsync(CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational()) return new Dictionary<string, NasBoxTotal>();
        var rows = await db.Database.SqlQueryRaw<NasBoxTotal>(NasFilesCte + """

            SELECT BOX_KEY AS BoxKey, CONVERT(int, COUNT(*)) AS Files, CONVERT(bigint, SUM(CONVERT(bigint, Pages))) AS Pages
            FROM Archivos GROUP BY BOX_KEY
            """).ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.BoxKey.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyDictionary<int, NasLeaderTotal>> GetNasLeaderTotalsAsync(CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational() || db.CurrentEmpresaId <= 0) return new Dictionary<int, NasLeaderTotal>();
        var rows = await db.Database.SqlQueryRaw<NasLeaderTotal>("""
            WITH Planimetria AS (
                SELECT DISTINCT TRIM(archivo_central) COLLATE Latin1_General_100_CI_AS AS BoxKey
                FROM dbo.planimetria WHERE empresa_id = @empresaId
            ),
            Archivos AS (
                SELECT b.BOX_KEY, f.FILE_NAME, MAX(COALESCE(f.PAGES, 0)) AS Pages
                FROM dbo.NAS_FILE f
                JOIN dbo.NAS_BOX b ON b.NAS_BOX_ID = f.NAS_BOX_ID
                WHERE f.ACTIVO = 1 AND b.ACTIVO = 1
                  AND b.BOX_KEY COLLATE Latin1_General_100_CI_AS IN (SELECT BoxKey FROM Planimetria)
                GROUP BY b.BOX_KEY, f.FILE_NAME
            ),
            PorCaja AS (
                SELECT BOX_KEY, COUNT(*) AS Files, SUM(CONVERT(bigint, Pages)) AS Pages FROM Archivos GROUP BY BOX_KEY
            )
            SELECT pb.coordinator_user_id AS UserId, CONVERT(int, COUNT(DISTINCT pb.id)) AS Boxes,
                   CONVERT(int, COALESCE(SUM(c.Files), 0)) AS Files, CONVERT(bigint, COALESCE(SUM(c.Pages), 0)) AS Pages
            FROM dbo.production_box pb
            LEFT JOIN PorCaja c ON c.BOX_KEY COLLATE Latin1_General_100_CI_AS = TRIM(pb.codigo) COLLATE Latin1_General_100_CI_AS
            WHERE pb.empresa_id = @empresaId AND pb.coordinator_user_id IS NOT NULL
              AND EXISTS (SELECT 1 FROM dbo.NAS_BOX n WHERE n.ACTIVO = 1
                          AND n.BOX_KEY COLLATE Latin1_General_100_CI_AS = TRIM(pb.codigo) COLLATE Latin1_General_100_CI_AS)
              AND TRIM(pb.codigo) COLLATE Latin1_General_100_CI_AS IN (SELECT BoxKey FROM Planimetria)
            GROUP BY pb.coordinator_user_id
            """, new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId }).ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.UserId);
    }

    public async Task<IReadOnlyDictionary<string, NasBoxTotal>> GetAppBoxTotalsAsync(CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational() || db.CurrentEmpresaId <= 0) return new Dictionary<string, NasBoxTotal>();
        var rows = await db.Database.SqlQueryRaw<NasBoxTotal>("""
            SELECT BoxKey, CONVERT(int, COUNT(*)) AS Files, CONVERT(bigint, SUM(CONVERT(bigint, Pages))) AS Pages
            FROM (SELECT TRIM(f.carpeta) AS BoxKey, f.filename, MAX(COALESCE(f.pages, 0)) AS Pages
                  FROM dbo.result_file_vigente f
                  WHERE f.empresa_id = @empresaId AND f.carpeta IS NOT NULL AND TRIM(f.carpeta) <> N''
                  GROUP BY TRIM(f.carpeta), f.filename) t
            GROUP BY BoxKey
            """, new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId }).ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.BoxKey.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyList<NasFileRow>> GetNasFilesAsync(CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational()) return [];
        // Un archivo por caja y nombre (misma regla que los totales del dashboard); líder y digitalizador por nombre.
        return await db.Database.SqlQueryRaw<NasFileRow>("""
            WITH Archivos AS (
                SELECT b.BOX_KEY COLLATE Latin1_General_100_CI_AS AS BOX_KEY, f.FILE_NAME COLLATE Latin1_General_100_CI_AS AS FILE_NAME,
                       MAX(f.PAGES) AS Pages, MAX(f.FILE_MTIME) AS FileMtime, MAX(b.USER_FOLDER) COLLATE Latin1_General_100_CI_AS AS NetworkUser, CAST(1 AS int) AS InNas
                FROM dbo.NAS_FILE f
                JOIN dbo.NAS_BOX b ON b.NAS_BOX_ID = f.NAS_BOX_ID
                WHERE f.ACTIVO = 1 AND b.ACTIVO = 1
                GROUP BY b.BOX_KEY, f.FILE_NAME
                UNION ALL
                -- Cajas sin datos en el NAS: los archivos salen del aplicativo (result_file vigente, por carpeta).
                SELECT TRIM(f.carpeta) COLLATE Latin1_General_100_CI_AS, f.filename COLLATE Latin1_General_100_CI_AS,
                       MAX(f.pages), MAX(f.created_at), CAST(NULL AS nvarchar(520)) COLLATE Latin1_General_100_CI_AS, CAST(0 AS int)
                FROM dbo.result_file_vigente f
                WHERE f.empresa_id = @empresaId AND f.carpeta IS NOT NULL AND TRIM(f.carpeta) <> N''
                  AND NOT EXISTS (SELECT 1 FROM dbo.NAS_BOX n WHERE n.ACTIVO = 1
                                  AND n.BOX_KEY COLLATE Latin1_General_100_CI_AS = TRIM(f.carpeta) COLLATE Latin1_General_100_CI_AS)
                GROUP BY TRIM(f.carpeta), f.filename
            )
            SELECT a.BOX_KEY AS BoxKey,
                   (SELECT TOP (1) p.pys_box FROM dbo.planimetria p WHERE p.empresa_id = @empresaId
                      AND TRIM(p.archivo_central) = a.BOX_KEY COLLATE Latin1_General_100_CI_AS) AS PysBox,
                   a.FILE_NAME AS FileName, a.Pages AS Pages, a.FileMtime AS FileMtime,
                   COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(lu.nombres, N' ', lu.apellidos))), N''), lu.username COLLATE SQL_Latin1_General_CP1_CI_AS,
                            NULLIF(pb.leader_name, N'')) AS Leader,
                   COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(du.nombres, N' ', du.apellidos))), N''), du.username COLLATE SQL_Latin1_General_CP1_CI_AS) AS Digitizer,
                   a.NetworkUser AS NetworkUser, a.InNas AS InNas
            FROM Archivos a
            LEFT JOIN dbo.production_box pb ON pb.empresa_id = @empresaId
                AND TRIM(pb.codigo) = a.BOX_KEY COLLATE Latin1_General_100_CI_AS
            LEFT JOIN dbo.[user] lu ON lu.id = pb.coordinator_user_id
            LEFT JOIN dbo.[user] du ON du.id = pb.assigned_user_id
            ORDER BY a.BOX_KEY, a.FILE_NAME
            """, new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId }).ToListAsync(cancellationToken);
    }

    public IAsyncEnumerable<InventoryExportRow> ReadInventoryExportAsync(IReadOnlySet<int> scope, bool allUsers)
    {
        var sql = InventorySql.FilesCte + """

            SELECT CONVERT(bit, CASE WHEN entry.BoxPending = 0 THEN 1 ELSE 0 END) AS BoxCompleted,
                   CONVERT(bit, CASE WHEN entry.EvidenceStatus = 'COMPLETED' THEN 1 ELSE 0 END) AS FileProcessed,
                   entry.ProcessingBoxKey AS ProcessingBox, entry.pys_box AS PysBox, p.codigo AS RecordId,
                   COALESCE(p.reception_date_raw, CONVERT(nvarchar(10), p.reception_date, 103), N'') AS ReceptionDate,
                   p.series_or_subseries AS Series, p.storage_unit AS StorageUnit,
                   p.record_type AS RecordType, p.record_number AS RecordNumber, p.observations AS Observations,
                   p.additional AS Additional, p.leader_name AS Leader,
                   CASE WHEN LEN(LTRIM(RTRIM(CONCAT(u.nombres, N' ', u.apellidos)))) = 0 THEN u.username COLLATE SQL_Latin1_General_CP1_CI_AS
                        ELSE CONCAT(LTRIM(RTRIM(CONCAT(u.nombres, N' ', u.apellidos))), N' (', u.username COLLATE SQL_Latin1_General_CP1_CI_AS, N')') END AS AssignedTo,
                   entry.result_id AS ResultId, entry.collection_id AS CollectionId, entry.EvidenceStatus AS LoadStatus,
                   f.filename AS FileName, f.file_path AS FilePath, f.source AS Source, f.pages AS Pages,
                   f.size_bytes AS SizeBytes, f.created_at AS FileCreatedAt, f.file_format AS FileFormat,
                   f.dpi_x AS DpiX, f.dpi_y AS DpiY, f.has_ocr AS HasOcr, f.compression AS Compression,
                   f.id AS FileId, f.task_id AS TaskId, entry.empresa_id AS EmpresaId
            FROM DashboardScope entry
            JOIN dbo.production_record p ON p.id = entry.record_pk
            LEFT JOIN dbo.[user] u ON u.id = entry.assigned_user_id
            LEFT JOIN dbo.result_file f ON f.empresa_id = entry.empresa_id AND f.result_id = entry.result_id AND f.id = entry.FileId
            ORDER BY entry.BoxPending, entry.ProcessingBoxKey, p.codigo;

            DROP TABLE #inventory_evidence;
            """;
        var parameters = InventorySql.Parameters(db.CurrentEmpresaId, null, null, scope, allUsers, allUsers, null, null,
            "all", "all", null, null, null, null, 1, 1);
        return db.Database.SqlQueryRaw<InventoryExportRow>(sql, parameters).AsAsyncEnumerable();
    }

    public async Task<IReadOnlyList<BoxReportRow>> GetBoxReportAsync(string state, DateOnly? from, DateOnly? to,
        string? processingBox, int? coordinatorUserId, bool includePlanimetria, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return [];
        var connection = db.Database.GetDbConnection();
        var wasClosed = connection.State != ConnectionState.Open;
        if (wasClosed) await connection.OpenAsync(cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "dbo.sp_reporte_cajas";
            command.CommandType = CommandType.StoredProcedure;
            command.CommandTimeout = 120;
            void Add(string name, SqlDbType type, object? value, int size = 0)
            {
                var parameter = new SqlParameter(name, type) { Value = value ?? DBNull.Value };
                if (size > 0) parameter.Size = size;
                command.Parameters.Add(parameter);
            }
            Add("@EmpresaId", SqlDbType.Int, db.CurrentEmpresaId);
            Add("@Estado", SqlDbType.NVarChar, state, 12);
            Add("@Desde", SqlDbType.Date, from?.ToDateTime(TimeOnly.MinValue));
            Add("@Hasta", SqlDbType.Date, to?.ToDateTime(TimeOnly.MinValue));
            Add("@CajaProc", SqlDbType.NVarChar, string.IsNullOrWhiteSpace(processingBox) ? null : processingBox.Trim(), 50);
            Add("@CoordinadorId", SqlDbType.Int, coordinatorUserId);
            Add("@IncluirPlanimetria", SqlDbType.Bit, includePlanimetria);
            var rows = new List<BoxReportRow>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                rows.Add(new BoxReportRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
                    reader.GetInt32(4), reader.GetInt64(5),
                    reader.IsDBNull(6) ? null : DateOnly.FromDateTime(reader.GetDateTime(6)),
                    reader.GetString(7), reader.GetString(8), reader.GetString(9)));
            return rows;
        }
        finally
        {
            if (wasClosed) await connection.CloseAsync();
        }
    }

    public async Task<IReadOnlyList<BoxPageRow>?> GetBoxPageReportAsync(string processingBox, int? coordinatorUserId,
        int? assignedUserId, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0 || !db.Database.IsRelational()) return null;
        var connection = db.Database.GetDbConnection();
        var wasClosed = connection.State != ConnectionState.Open;
        if (wasClosed) await connection.OpenAsync(cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 120;
            // Por cada nombre de archivo cuenta solo la última carga COMPLETED de la carpeta de la caja.
            command.CommandText = """
                DECLARE @boxId int, @leader nvarchar(250), @digitizer nvarchar(250);
                SELECT @boxId = b.id,
                       @leader = COALESCE(NULLIF(b.leader_name, N''),
                           CASE WHEN LEN(LTRIM(RTRIM(CONCAT(lu.nombres, N' ', lu.apellidos)))) = 0 THEN lu.username COLLATE SQL_Latin1_General_CP1_CI_AS
                                ELSE CONCAT(LTRIM(RTRIM(CONCAT(lu.nombres, N' ', lu.apellidos))), N' (', lu.username COLLATE SQL_Latin1_General_CP1_CI_AS, N')') END, N''),
                       @digitizer = COALESCE(CASE WHEN LEN(LTRIM(RTRIM(CONCAT(du.nombres, N' ', du.apellidos)))) = 0 THEN du.username COLLATE SQL_Latin1_General_CP1_CI_AS
                                ELSE CONCAT(LTRIM(RTRIM(CONCAT(du.nombres, N' ', du.apellidos))), N' (', du.username COLLATE SQL_Latin1_General_CP1_CI_AS, N')') END, N'')
                FROM dbo.production_box b
                LEFT JOIN dbo.[user] lu ON lu.id = b.coordinator_user_id
                LEFT JOIN dbo.[user] du ON du.id = b.assigned_user_id
                WHERE b.empresa_id = @empresaId AND b.codigo = @box
                  AND (@coordinatorUserId IS NULL OR b.coordinator_user_id = @coordinatorUserId)
                  AND (@assignedUserId IS NULL OR b.assigned_user_id = @assignedUserId)
                  AND ((EXISTS (SELECT 1 FROM dbo.production_record r WHERE r.box_id = b.id)
                        AND NOT EXISTS (SELECT 1 FROM dbo.production_record r WHERE r.box_id = b.id AND r.work_completed_at IS NULL))
                       OR 'BOX_COMPLETED' = (SELECT TOP (1) ev.accion FROM dbo.production_event ev
                            WHERE ev.box_id = b.id AND ev.record_id IS NULL
                              AND ev.accion IN ('BOX_OPENED','BOX_STARTED','BOX_COMPLETED','BOX_REOPENED')
                            ORDER BY ev.id DESC));

                SELECT CAST(CASE WHEN @boxId IS NULL THEN 0 ELSE 1 END AS bit);

                WITH Archivos AS (
                    SELECT f.id, f.filename, f.file_path
                    FROM dbo.result_file_vigente f
                    JOIN dbo.result_status s ON s.result_id = f.result_id AND s.[status] = 'COMPLETED'
                    WHERE @boxId IS NOT NULL AND f.empresa_id = @empresaId
                      AND f.BoxKey = @box COLLATE Latin1_General_100_CI_AS
                )
                SELECT @leader, @digitizer, CONVERT(nvarchar(500), a.filename), CONVERT(int, p.pagina),
                       CONVERT(float, m.confianza), m.clase, m.modelo, CONVERT(float, p.tiempo_inferencia),
                       CONVERT(nvarchar(1000), COALESCE(a.file_path, N''))
                FROM Archivos a
                JOIN dbo.result_page p ON p.result_file_id = a.id
                JOIN dbo.empresa e ON e.id = @empresaId
                CROSS APPLY (VALUES
                    (1, 'rode', p.conf_rotacion, CASE WHEN p.es_rotado = 1 THEN N'rotado' ELSE N'no rotado' END),
                    (2, 'tilde', p.conf_inclinacion, CASE WHEN p.es_inclinado = 1 THEN N'inclinado' ELSE N'no inclinado' END),
                    (3, 'cude', p.conf_corte, CASE WHEN p.tiene_corte = 1 THEN N'con corte de informacion' ELSE N'sin corte de informacion' END),
                    (4, 'legibility', p.conf_legibilidad, CASE WHEN p.es_ilegible = 1 THEN N'no legible' ELSE N'legible' END),
                    (5, 'blanco', p.conf_blanco, CASE WHEN p.es_blanco = 1 THEN N'blanco' ELSE N'con contenido' END)
                ) m(orden, modelo, confianza, clase)
                WHERE m.confianza > e.nivel_confianza
                ORDER BY a.filename, p.pagina, m.orden;
                """;
            command.Parameters.Add(new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId });
            command.Parameters.Add(new SqlParameter("@box", SqlDbType.NVarChar, 50) { Value = processingBox });
            command.Parameters.Add(new SqlParameter("@coordinatorUserId", SqlDbType.Int) { Value = (object?)coordinatorUserId ?? DBNull.Value });
            command.Parameters.Add(new SqlParameter("@assignedUserId", SqlDbType.Int) { Value = (object?)assignedUserId ?? DBNull.Value });
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken) || !reader.GetBoolean(0)) return null;
            await reader.NextResultAsync(cancellationToken);
            var rows = new List<BoxPageRow>();
            while (await reader.ReadAsync(cancellationToken))
                rows.Add(new BoxPageRow(processingBox, reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetInt32(3), reader.GetDouble(4), reader.GetString(5), reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetDouble(7), reader.GetString(8)));
            return rows;
        }
        finally
        {
            if (wasClosed) await connection.CloseAsync();
        }
    }

    public async Task<ProductionFileMetadata?> GetProductionFileMetadataAsync(long recordKey, string recordId, int resultId,
        CancellationToken cancellationToken)
    {
        var sql = $"""

            SELECT TOP (1) f.id AS Id, f.result_id AS ResultId, CONVERT(nvarchar(250), f.task_id) AS TaskId,
                   f.filename AS FileName, f.file_path AS FilePath, f.source AS Source,
                   CONVERT(int, f.pages) AS Pages, CONVERT(bigint, f.size_bytes) AS SizeBytes,
                   CONVERT(datetime2, f.created_at) AS CreatedAt, f.file_format AS FileFormat,
                   TRY_CONVERT(float, f.dpi_x) AS DpiX, TRY_CONVERT(float, f.dpi_y) AS DpiY,
                   TRY_CONVERT(bit, f.has_ocr) AS HasOcr, CONVERT(nvarchar(250), f.compression) AS Compression,
                   link.dpi_ok_by AS DpiApprovedByUserId, link.dpi_ok_at AS DpiApprovedAtUtc,
                   link.dpi_ok_motivo AS DpiApprovalReason,
                   f.empresa_id AS EmpresaId
            FROM dbo.result_file f
            {AuditFileKeys.Sql}
            LEFT JOIN dbo.production_file_link link ON link.result_file_id = f.id
            LEFT JOIN dbo.production_record linked ON linked.id = link.record_id
            WHERE f.empresa_id = @empresaId AND f.result_id = @resultId
              AND (linked.id = @recordKey OR (link.result_file_id IS NULL
                   AND TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = @recordId COLLATE Latin1_General_100_CI_AS))
            ORDER BY CASE WHEN link.result_file_id IS NULL THEN 1 ELSE 0 END, f.id DESC
            """;
        var rows = await db.Database.SqlQueryRaw<ProductionFileMetadata>(sql,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@resultId", SqlDbType.Int) { Value = resultId },
            new SqlParameter("@recordKey", SqlDbType.BigInt) { Value = recordKey },
            new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = recordId })
            .ToListAsync(cancellationToken);
        return rows.SingleOrDefault();
    }

    public async Task<IReadOnlyList<ProductionInventoryAuditFile>> GetInventoryAuditFilesAsync(
        int[] resultIds, CancellationToken cancellationToken)
    {
        if (resultIds.Length == 0 || db.CurrentEmpresaId <= 0) return [];
        return await db.Database.SqlQuery<ProductionInventoryAuditFile>($"""
            SELECT f.result_id AS ResultId, f.id AS FileId, f.filename AS FileName, f.pages AS Pages,
                   status.[status] AS Status
            FROM dbo.result_file f
            OUTER APPLY (
                SELECT TOP (1) s.[status]
                FROM dbo.result_status s
                WHERE s.empresa_id = f.empresa_id AND s.result_id = f.result_id
                ORDER BY s.last_updated DESC, s.id DESC
            ) status
            WHERE f.empresa_id = {db.CurrentEmpresaId}
              AND f.result_id IN (SELECT CONVERT(int, [value]) FROM OPENJSON({JsonSerializer.Serialize(resultIds)}))
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProductionInventoryPageStatus>> GetInventoryPageStatusesAsync(
        int resultId, int fileId, int pageCount, bool pendingOnly, CancellationToken cancellationToken, int? page = null, int pageSize = 50)
    {
        if (pageCount <= 0 || db.CurrentEmpresaId <= 0) return [];
        if (page is int batch)
        {
            var offset = (batch - 1) * pageSize;
            var count = Math.Min(pageSize, pageCount - offset);
            if (count <= 0) return [];
            var predictions = await db.AuditResultPages.AsNoTracking()
                .Where(p => p.ResultFileId == fileId && p.File!.ResultId == resultId && !p.Failed
                    && p.Page > offset && p.Page <= offset + count)
                .ToListAsync(cancellationToken);
            var byPage = predictions.ToDictionary(p => p.Page, p => new AuditResultPageRow(p.Page,
                p.Rotation, p.RotationConfidence, p.Inclination, p.InclinationConfidence, p.Crop, p.CropConfidence,
                p.Legibility, p.LegibilityConfidence, p.Blank, p.BlankConfidence, p.InferenceTime));
            return Enumerable.Range(offset + 1, count).Select(number =>
            {
                var prediction = byPage.GetValueOrDefault(number);
                return new ProductionInventoryPageStatus(number,
                    prediction is null ? "Pendiente de revisión" : "Revisada", prediction);
            }).Where(row => !pendingOnly || row.Prediction is null).ToArray();
        }
        // Sin lote: se devuelve cada página con su predicción (rotación, inclinación, corte, legibilidad, blanco y su confianza).
        var predictedPages = await db.AuditResultPages.AsNoTracking()
            .Where(page => page.ResultFileId == fileId && page.File!.ResultId == resultId && !page.Failed
                && page.Page >= 1 && page.Page <= pageCount)
            .ToListAsync(cancellationToken);
        var predicted = predictedPages.GroupBy(page => page.Page).ToDictionary(group => group.Key, group =>
        {
            var p = group.First();
            return new AuditResultPageRow(p.Page, p.Rotation, p.RotationConfidence, p.Inclination, p.InclinationConfidence,
                p.Crop, p.CropConfidence, p.Legibility, p.LegibilityConfidence, p.Blank, p.BlankConfidence, p.InferenceTime);
        });
        return Enumerable.Range(1, pageCount)
            .Where(page => !pendingOnly || !predicted.ContainsKey(page))
            .Select(page => new ProductionInventoryPageStatus(page,
                predicted.ContainsKey(page) ? "Revisada" : "Pendiente de revisión", predicted.GetValueOrDefault(page))).ToArray();
    }

    public async Task<IReadOnlyList<DashboardLoadProgress>> GetDashboardLoadProgressAsync(
        int[] resultIds, CancellationToken cancellationToken)
    {
        if (resultIds.Length == 0 || db.CurrentEmpresaId <= 0) return [];

        return await db.Database.SqlQuery<DashboardLoadProgress>($"""
            SELECT r.id AS ResultId, s.total_files_processed AS FilesProcessed,
                   COALESCE(s.total_files, totals.Files) AS TotalFiles, totals.Pages AS TotalPages,
                   CASE WHEN success.AllExpectedItemsProcessed = 1 THEN totals.Pages
                        ELSE progress.PagesProcessed END AS PagesProcessed,
                   CASE WHEN success.AllExpectedItemsProcessed = 1 THEN totals.Pages
                        ELSE progress.PagesSucceeded END AS PagesSucceeded
            FROM dbo.[result] r
            OUTER APPLY (
                SELECT TOP (1) st.[status], st.total_files_processed, st.total_files,
                               st.total_items_expected, st.total_items_processed
                FROM dbo.result_status st
                WHERE st.empresa_id = r.empresa_id AND st.result_id = r.id
                ORDER BY st.last_updated DESC, st.id DESC
            ) s
            CROSS APPLY (
                SELECT COUNT(*) AS Files, COALESCE(SUM(f.pages), 0) AS Pages
                FROM dbo.result_file f
                WHERE f.empresa_id = r.empresa_id AND f.result_id = r.id
            ) totals
            CROSS APPLY (VALUES (
                CASE WHEN s.[status] = 'COMPLETED' AND s.total_items_expected > 0
                          AND s.total_items_processed >= s.total_items_expected THEN 1 ELSE 0 END
            )) success(AllExpectedItemsProcessed)
            CROSS APPLY (
                -- result_page tiene una fila por página procesada; fallo = 0 es una página con predicción.
                SELECT COUNT(*) AS PagesProcessed,
                       COALESCE(SUM(CASE WHEN page.fallo = 0 THEN 1 ELSE 0 END), 0) AS PagesSucceeded
                FROM dbo.result_file f
                JOIN dbo.result_page page ON page.result_file_id = f.id
                WHERE f.empresa_id = r.empresa_id AND f.result_id = r.id
            ) progress
            WHERE r.empresa_id = {db.CurrentEmpresaId} AND r.deleted_at IS NULL
                AND r.id IN (SELECT CONVERT(int, [value]) FROM OPENJSON({System.Text.Json.JsonSerializer.Serialize(resultIds)}))
            """).ToListAsync(cancellationToken);
    }
}
