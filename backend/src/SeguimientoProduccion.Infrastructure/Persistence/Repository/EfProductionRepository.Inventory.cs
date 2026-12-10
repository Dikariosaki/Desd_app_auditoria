using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed partial class EfProductionRepository
{
    public async Task<ProductionDashboardOverview> GetProductionOverviewAsync(ProductionDashboardQuery query,
        IReadOnlySet<int> scope, bool allUsers, int peoplePage, int activityPage, CancellationToken cancellationToken)
    {
        const int batchSize = 25;
        var sql = InventoryFilesCte + """

            SELECT assigned_user_id, result_id, collection_id, created_at, result_user_id, EvidenceStatus,
                   FileId, Pages, PredictedPages, PendingReview, PendingPages, HasResult
            INTO #production_scope
            FROM DashboardScope;

            SELECT DISTINCT result_id, FileId, Pages, PredictedPages
            INTO #production_files
            FROM #production_scope WHERE FileId IS NOT NULL AND HasResult = 1;

            CREATE UNIQUE CLUSTERED INDEX IX_production_files ON #production_files(FileId);

            WITH ProcessedFiles AS
            (
                SELECT scopedFile.FileId, COUNT(DISTINCT CASE WHEN page.Number BETWEEN 1 AND scopedFile.Pages
                                                        THEN page.Number END) AS Processed,
                       COUNT(duplicate.id) AS Duplicates
                FROM #production_files scopedFile
                JOIN dbo.result_item item ON item.empresa_id = @empresaId AND item.result_file_id = scopedFile.FileId
                CROSS APPLY (VALUES (TRY_CONVERT(int, JSON_VALUE(
                    CASE WHEN ISJSON(item.[data]) = 1 THEN item.[data] END, '$.pagina')))) page(Number)
                LEFT JOIN dbo.result_duplicate duplicate
                    ON duplicate.empresa_id = item.empresa_id AND duplicate.result_item_id = item.id
                GROUP BY scopedFile.FileId
            ), FileProgress AS
            (
                SELECT scopedFile.*, COALESCE(p.Processed, 0) AS Processed, COALESCE(p.Duplicates, 0) AS Duplicates
                FROM #production_files scopedFile
                LEFT JOIN ProcessedFiles p ON p.FileId = scopedFile.FileId
            ), CollectionFiles AS
            (
                SELECT result_id, COUNT(*) AS Files,
                       SUM(CASE WHEN Pages > 0 AND Processed >= Pages THEN 1 ELSE 0 END) AS FilesProcessed,
                       SUM(Pages) AS Pages, SUM(Processed) AS ItemsProcessed,
                       SUM(PredictedPages) AS PredictedPages, SUM(Duplicates) AS Duplicates
                FROM FileProgress GROUP BY result_id
            ), Collections AS
            (
                SELECT DISTINCT result_id AS ResultId, collection_id AS CollectionId, created_at AS CreatedAt,
                       result_user_id AS UserId, COALESCE(EvidenceStatus, 'SIN ESTADO') AS Status
                FROM #production_scope WHERE HasResult = 1
            )
            SELECT c.*, COALESCE(u.username, N'Usuario no disponible') AS Username,
                   COALESCE(f.Files, 0) AS Files, COALESCE(f.FilesProcessed, 0) AS FilesProcessed,
                   COALESCE(f.Pages, 0) AS Pages, COALESCE(f.Pages, 0) AS Items,
                   COALESCE(f.ItemsProcessed, 0) AS ItemsProcessed, COALESCE(f.PredictedPages, 0) AS PredictedPages,
                   COALESCE(f.Duplicates, 0) AS Duplicates
            INTO #production_activity
            FROM Collections c
            LEFT JOIN CollectionFiles f ON f.result_id = c.ResultId
            LEFT JOIN dbo.[user] u ON u.id = c.UserId;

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
                   JSON_QUERY(COALESCE((SELECT p.assigned_user_id AS UserId, COALESCE(u.username, CONCAT(N'Cuenta ', p.assigned_user_id)) AS Person,
                                      p.AssignedFiles, p.AttendedFiles, p.PendingFiles, p.PendingPages, p.UnknownPageFiles, p.Loads
                               FROM People p LEFT JOIN dbo.[user] u ON u.id = p.assigned_user_id
                               ORDER BY p.PendingFiles DESC, p.assigned_user_id
                               OFFSET @peopleOffset ROWS FETCH NEXT @pageSize ROWS ONLY FOR JSON PATH), N'[]')) AS People,
                   JSON_QUERY(COALESCE((SELECT * FROM #production_activity ORDER BY CreatedAt DESC, ResultId DESC
                               OFFSET @pageOffset ROWS FETCH NEXT @pageSize ROWS ONLY FOR JSON PATH), N'[]')) AS Recent
            FROM #production_activity
            FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS [Value];

            DROP TABLE #production_activity, #production_files, #production_scope, #inventory_evidence;
            """;
        static DateTimeOffset? Date(DateOnly? value) => value is DateOnly day
            ? new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
        var parameters = InventoryParameters(query.Query, query.UserId, scope, allUsers, allUsers,
            Date(query.From), Date(query.To?.AddDays(1)), query.AssignmentState, query.ReviewState,
            query.ProcessingBox, null, query.CollectionId, query.LoadStatus, activityPage, batchSize, query.BoxState);
        var rows = await db.Database.SqlQueryRaw<string>(sql, [..parameters,
            new SqlParameter("@peopleOffset", SqlDbType.Int) { Value = (peoplePage - 1) * batchSize }])
            .ToListAsync(cancellationToken);
        return JsonSerializer.Deserialize<ProductionDashboardOverview>(string.Concat(rows))
            ?? throw new InvalidOperationException("No fue posible leer el resumen de producción.");
    }

    public async Task<(IReadOnlyList<ProductionInventoryBoxAggregate> Items, int Total)> GetInventoryBoxesAsync(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, string assignmentState,
        string reviewState, string? processingBox, string? collectionId, string? loadStatus, int page, int pageSize,
        CancellationToken cancellationToken, string? boxState = null)
    {
        if (db.CurrentEmpresaId <= 0) return ([], 0);
        var sql = InventoryFilesCte + """
            , ScopedRows AS
            (
                SELECT * FROM DashboardScope
                WHERE (@assignmentState = N'all' OR (@assignmentState = N'unassigned' AND assigned_user_id IS NULL)
                       OR (@assignmentState = N'assigned' AND assigned_user_id IS NOT NULL))
                  AND (@reviewState = N'all' OR (@reviewState = N'pending' AND PendingReview = 1)
                       OR (@reviewState = N'reviewed' AND PendingReview = 0))
            ), ScopedFiles AS
            (
                -- Same definition as the coordinator dashboard: result_file.pages counted once per FileId;
                -- "processed" when at least one linked record has work_completed_at.
                SELECT FileId, MAX(CONVERT(bigint, COALESCE(Pages, 0))) AS Pages,
                       MAX(CASE WHEN work_completed_at IS NOT NULL THEN 1 ELSE 0 END) AS Processed
                FROM ScopedRows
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
                       SUM(CASE WHEN EvidenceStatus = 'COMPLETED' THEN 1 ELSE 0 END) AS BoxProcessedFiles
                FROM ScopedRows
                GROUP BY ProcessingBoxKey
            )
            SELECT ProcessingBoxKey AS ProcessingBox, FileCount, UnassignedFiles, PendingFiles, PendingPages, UnknownPageFiles,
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

            DROP TABLE #inventory_evidence;
            """;
        var rows = await db.Database.SqlQueryRaw<ProductionInventoryBoxAggregate>(sql,
            InventoryParameters(query, selectedUserId, visibleUserIds, allUsers, includeUnassigned, fromUtc, toUtc,
                assignmentState, reviewState, processingBox, null, collectionId, loadStatus, page, pageSize, boxState)).ToListAsync(cancellationToken);
        return (rows, rows.FirstOrDefault()?.TotalCount ?? 0);
    }

    public async Task<(IReadOnlyList<ProductionInventoryFileQueryRow> Items, int Total)> GetInventoryFilesForBoxAsync(
        string processingBox, string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds,
        bool allUsers, bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        string assignmentState, string reviewState, string? collectionId, string? loadStatus,
        int page, int pageSize, CancellationToken cancellationToken, string? boxState = null, string? boxSearch = null)
    {
        if (db.CurrentEmpresaId <= 0) return ([], 0);
        var sql = InventoryFilesCte + """
            SELECT id AS Id, FileName, Pages AS TotalPages, AuditStatus, assigned_user_id AS AssignedUserId,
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
            ORDER BY id
            OFFSET @pageOffset ROWS FETCH NEXT @pageSize ROWS ONLY;

            DROP TABLE #inventory_evidence;
            """;
        var parameters = InventoryParameters(query, selectedUserId, visibleUserIds, allUsers, includeUnassigned,
            fromUtc, toUtc, assignmentState, reviewState, boxSearch, processingBox, collectionId, loadStatus, page, pageSize, boxState);
        var rows = await db.Database.SqlQueryRaw<ProductionInventoryFileQueryRow>(sql, parameters).ToListAsync(cancellationToken);
        return (rows, rows.FirstOrDefault()?.TotalCount ?? 0);
    }

    private SqlParameter[] InventoryParameters(string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds,
        bool allUsers, bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        string assignmentState, string reviewState, string? boxSearch, string? processingBox, string? collectionId, string? loadStatus,
        int page, int pageSize, string? boxState = null) =>
    [
        new("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
        new("@query", SqlDbType.NVarChar, 4000) { Value = string.IsNullOrWhiteSpace(query) ? DBNull.Value : query.Trim() },
        new("@selectedUserId", SqlDbType.Int) { Value = selectedUserId is null ? DBNull.Value : selectedUserId.Value },
        new("@visibleUserIds", SqlDbType.NVarChar, -1) { Value = JsonSerializer.Serialize(visibleUserIds) },
        new("@allUsers", SqlDbType.Bit) { Value = allUsers },
        new("@includeUnassigned", SqlDbType.Bit) { Value = includeUnassigned },
        new("@fromDate", SqlDbType.DateTime2) { Value = fromUtc is null ? DBNull.Value : DateOnly.FromDateTime(fromUtc.Value.UtcDateTime).ToDateTime(TimeOnly.MinValue) },
        new("@toDate", SqlDbType.DateTime2) { Value = toUtc is null ? DBNull.Value : DateOnly.FromDateTime(toUtc.Value.UtcDateTime).ToDateTime(TimeOnly.MinValue) },
        new("@assignmentState", SqlDbType.NVarChar, 16) { Value = assignmentState },
        new("@reviewState", SqlDbType.NVarChar, 16) { Value = reviewState },
        new("@boxSearch", SqlDbType.NVarChar, 4000) { Value = string.IsNullOrWhiteSpace(boxSearch) ? DBNull.Value : boxSearch.Trim() },
        new("@processingBox", SqlDbType.NVarChar, 4000) { Value = string.IsNullOrWhiteSpace(processingBox) ? DBNull.Value : processingBox.Trim() },
        new("@collectionId", SqlDbType.NVarChar, 4000) { Value = string.IsNullOrWhiteSpace(collectionId) ? DBNull.Value : collectionId.Trim() },
        new("@loadStatus", SqlDbType.NVarChar, 32) { Value = (object?)loadStatus ?? DBNull.Value },
        new("@boxState", SqlDbType.NVarChar, 16) { Value = (object?)boxState ?? DBNull.Value },
        new("@pageOffset", SqlDbType.Int) { Value = (page - 1) * pageSize },
        new("@pageSize", SqlDbType.Int) { Value = pageSize }
    ];

    public IAsyncEnumerable<InventoryExportRow> ReadInventoryExportAsync(IReadOnlySet<int> scope, bool allUsers)
    {
        var sql = InventoryFilesCte + """

            SELECT CONVERT(bit, CASE WHEN entry.BoxPending = 0 THEN 1 ELSE 0 END) AS BoxCompleted,
                   CONVERT(bit, CASE WHEN entry.EvidenceStatus = 'COMPLETED' THEN 1 ELSE 0 END) AS FileProcessed,
                   entry.ProcessingBoxKey AS ProcessingBox, p.pys_box AS PysBox, p.id AS RecordId,
                   p.reception_date_raw AS ReceptionDate, p.series_or_subseries AS Series, p.storage_unit AS StorageUnit,
                   p.record_type AS RecordType, p.record_number AS RecordNumber, p.observations AS Observations,
                   p.additional AS Additional, p.leader_name AS Leader, u.username AS AssignedTo,
                   entry.result_id AS ResultId, entry.collection_id AS CollectionId, entry.EvidenceStatus AS LoadStatus,
                   f.filename AS FileName, f.file_path AS FilePath, f.source AS Source, f.pages AS Pages,
                   f.size_bytes AS SizeBytes, f.created_at AS FileCreatedAt, f.file_format AS FileFormat,
                   f.dpi_x AS DpiX, f.dpi_y AS DpiY, f.has_ocr AS HasOcr, f.compression AS Compression,
                   f.id AS FileId, f.task_id AS TaskId, entry.empresa_id AS EmpresaId
            FROM DashboardScope entry
            JOIN dbo.production_record p ON p.empresa_id = entry.empresa_id AND p.id = entry.id
            LEFT JOIN dbo.[user] u ON u.id = entry.assigned_user_id
            LEFT JOIN dbo.result_file f ON f.empresa_id = entry.empresa_id AND f.result_id = entry.result_id AND f.id = entry.FileId
            ORDER BY entry.BoxPending, entry.ProcessingBoxKey, p.id;

            DROP TABLE #inventory_evidence;
            """;
        var parameters = InventoryParameters(null, null, scope, allUsers, allUsers, null, null,
            "all", "all", null, null, null, null, 1, 1);
        return db.Database.SqlQueryRaw<InventoryExportRow>(sql, parameters).AsAsyncEnumerable();
    }

    public async Task<ProductionFileMetadata?> GetProductionFileMetadataAsync(string recordId, int resultId, CancellationToken cancellationToken)
    {
        var sql = $"""

            SELECT TOP (1) f.id AS Id, f.result_id AS ResultId, CONVERT(nvarchar(250), f.task_id) AS TaskId,
                   f.filename AS FileName, f.file_path AS FilePath, f.source AS Source,
                   CONVERT(int, f.pages) AS Pages, CONVERT(bigint, f.size_bytes) AS SizeBytes,
                   CONVERT(datetime2, f.created_at) AS CreatedAt, f.file_format AS FileFormat,
                   TRY_CONVERT(float, f.dpi_x) AS DpiX, TRY_CONVERT(float, f.dpi_y) AS DpiY,
                   TRY_CONVERT(bit, f.has_ocr) AS HasOcr, CONVERT(nvarchar(250), f.compression) AS Compression,
                   CASE WHEN overrideEvent.action = 'DPI_OVERRIDE_APPROVED' THEN f.dpi_approved_by_user_id END AS DpiApprovedByUserId,
                   CASE WHEN overrideEvent.action = 'DPI_OVERRIDE_APPROVED' THEN f.dpi_approved_at_utc END AS DpiApprovedAtUtc,
                   CASE WHEN overrideEvent.action = 'DPI_OVERRIDE_APPROVED' THEN f.dpi_approval_reason END AS DpiApprovalReason,
                   f.empresa_id AS EmpresaId
            FROM dbo.result_file f
            {AuditFileKeySql}
            LEFT JOIN dbo.production_file_link link ON link.empresa_id = f.empresa_id AND link.result_file_id = f.id
            OUTER APPLY (
                SELECT TOP (1) e.action
                FROM dbo.activity_event e
                WHERE e.empresa_id = f.empresa_id AND e.result_file_id = f.id
                  AND e.production_record_id = @recordId
                  AND e.action IN ('DPI_OVERRIDE_APPROVED', 'DPI_OVERRIDE_REVOKED')
                ORDER BY e.occurred_at DESC, e.id DESC
            ) overrideEvent
            WHERE f.empresa_id = @empresaId AND f.result_id = @resultId
              AND (link.production_record_id = @recordId OR (link.result_file_id IS NULL
                   AND TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = @recordId COLLATE Latin1_General_100_CI_AS))
            ORDER BY CASE WHEN link.result_file_id IS NULL THEN 1 ELSE 0 END, f.id DESC
            """;
        var rows = await db.Database.SqlQueryRaw<ProductionFileMetadata>(sql,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@resultId", SqlDbType.Int) { Value = resultId },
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
            var predictions = await db.AuditResultPredictions.AsNoTracking()
                .Where(p => p.ResultId == resultId && p.ResultFileId == fileId && p.Page > offset && p.Page <= offset + count)
                .GroupBy(p => p.Page)
                .Select(g => g.OrderByDescending(p => p.Id).First())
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
        var predictedPages = await db.AuditResultPredictions.AsNoTracking()
            .Where(prediction => prediction.ResultId == resultId && prediction.ResultFileId == fileId)
            .Select(prediction => prediction.Page).Distinct().ToListAsync(cancellationToken);
        var predicted = predictedPages.ToHashSet();
        return Enumerable.Range(1, pageCount)
            .Where(page => !pendingOnly || !predicted.Contains(page))
            .Select(page => new ProductionInventoryPageStatus(page,
                predicted.Contains(page) ? "Revisada" : "Pendiente de revisión")).ToArray();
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
                SELECT COUNT(*) AS PagesProcessed, COALESCE(SUM(HasPrediction), 0) AS PagesSucceeded
                FROM (
                    SELECT FileId, Page, MAX(HasPrediction) AS HasPrediction
                    FROM (
                        SELECT p.result_file_id AS FileId, p.pagina AS Page, 1 AS HasPrediction
                        FROM dbo.result_prediction p
                        JOIN dbo.result_file f ON f.empresa_id = p.empresa_id AND f.id = p.result_file_id
                                              AND f.result_id = r.id
                        WHERE p.empresa_id = r.empresa_id AND p.result_id = r.id
                        UNION ALL
                        SELECT f.id, TRY_CONVERT(int, JSON_VALUE(i.[data], '$.pagina')), 0
                        FROM dbo.result_item i
                        CROSS APPLY (
                            SELECT MIN(candidateFile.id) AS Id
                            FROM dbo.result_file candidateFile
                            WHERE candidateFile.empresa_id = i.empresa_id AND candidateFile.result_id = r.id
                              AND (candidateFile.id = i.result_file_id OR (
                                  i.result_file_id IS NULL AND i.result_id = r.id AND candidateFile.task_id = i.task_id
                                  AND candidateFile.filename = COALESCE(JSON_VALUE(i.[data], '$.nombre_archivo'),
                                                               JSON_VALUE(i.[data], '$.filename'))
                              ))
                            HAVING COUNT(*) = 1
                        ) f
                        WHERE i.empresa_id = r.empresa_id AND (i.result_id IS NULL OR i.result_id = r.id)
                    ) candidates
                    WHERE Page IS NOT NULL
                    GROUP BY FileId, Page
                ) distinct_pages
            ) progress
            WHERE r.empresa_id = {db.CurrentEmpresaId} AND r.deleted_at IS NULL
                AND r.id IN (SELECT CONVERT(int, [value]) FROM OPENJSON({System.Text.Json.JsonSerializer.Serialize(resultIds)}))
            """).ToListAsync(cancellationToken);
    }
}
