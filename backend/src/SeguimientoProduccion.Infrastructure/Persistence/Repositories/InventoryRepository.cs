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
                -- Páginas procesadas = filas de result_page (una por página); duplicados = pares de result_duplicate.
                SELECT scopedFile.FileId,
                       (SELECT COUNT(*) FROM dbo.result_page page
                        WHERE page.result_file_id = scopedFile.FileId AND page.pagina BETWEEN 1 AND scopedFile.Pages) AS Processed,
                       (SELECT COUNT(*) FROM dbo.result_duplicate duplicate
                        WHERE duplicate.result_file_id = scopedFile.FileId) AS Duplicates
                FROM #production_files scopedFile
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
                -- Una fila por carga (result); si un resultado trae varios estados, manda el peor.
                SELECT ResultId, MAX(CollectionId) AS CollectionId, MAX(CreatedAt) AS CreatedAt, MAX(UserId) AS UserId,
                       CASE WHEN SUM(CASE WHEN Status = 'FAILED' THEN 1 ELSE 0 END) > 0 THEN 'FAILED'
                            WHEN SUM(CASE WHEN Status <> 'COMPLETED' THEN 1 ELSE 0 END) = 0 THEN 'COMPLETED'
                            ELSE COALESCE(MAX(CASE WHEN Status NOT IN ('COMPLETED', 'FAILED') THEN Status END), 'SIN ESTADO') END AS Status
                FROM (SELECT DISTINCT result_id AS ResultId, collection_id AS CollectionId, created_at AS CreatedAt,
                             result_user_id AS UserId, COALESCE(EvidenceStatus, 'SIN ESTADO') AS Status
                      FROM #production_scope WHERE HasResult = 1) scoped
                GROUP BY ResultId
            ), CollectionParts AS
            (
                -- Una colección puede llegar en partes (I2208_20261215_115905_b01, ..._b02): se agrupan por carga
                -- quitando el sufijo _bNN y solo se muestra el código de la caja (primer segmento).
                SELECT c.*, CASE WHEN part.Name LIKE '[bB][0-9]%' AND part.Name NOT LIKE '[bB]%[^0-9]%'
                                 THEN LEFT(c.CollectionId, part.LastUnderscore - 1) ELSE c.CollectionId END AS RunKey
                FROM Collections c
                CROSS APPLY (SELECT LEN(c.CollectionId) - CHARINDEX(N'_', REVERSE(c.CollectionId)) + 1 AS LastUnderscore) position
                CROSS APPLY (SELECT CASE WHEN CHARINDEX(N'_', c.CollectionId) > 0
                                         THEN SUBSTRING(c.CollectionId, position.LastUnderscore + 1, 50) ELSE N'' END AS Name,
                                    position.LastUnderscore AS LastUnderscore) part
            ), PartRows AS
            (
                SELECT c.*, COALESCE(f.Files, 0) AS Files, COALESCE(f.FilesProcessed, 0) AS FilesProcessed,
                       COALESCE(f.Pages, 0) AS Pages, COALESCE(f.ItemsProcessed, 0) AS ItemsProcessed,
                       COALESCE(f.PredictedPages, 0) AS PredictedPages, COALESCE(f.Duplicates, 0) AS Duplicates
                FROM CollectionParts c
                LEFT JOIN CollectionFiles f ON f.result_id = c.ResultId
            )
            SELECT MIN(p.ResultId) AS ResultId,
                   LEFT(p.RunKey, CHARINDEX(N'_', p.RunKey + N'_') - 1) AS CollectionId,
                   MIN(p.CreatedAt) AS CreatedAt, MIN(p.UserId) AS UserId,
                   -- Completada solo cuando todas sus partes están completadas.
                   CASE WHEN SUM(CASE WHEN p.Status = 'FAILED' THEN 1 ELSE 0 END) > 0 THEN 'FAILED'
                        WHEN SUM(CASE WHEN p.Status <> 'COMPLETED' THEN 1 ELSE 0 END) = 0 THEN 'COMPLETED'
                        ELSE COALESCE(MAX(CASE WHEN p.Status NOT IN ('COMPLETED', 'FAILED') THEN p.Status END), 'SIN ESTADO') END AS Status,
                   COALESCE(MAX(u.username), N'Usuario no disponible') AS Username,
                   CONVERT(int, SUM(p.Files)) AS Files, CONVERT(int, SUM(p.FilesProcessed)) AS FilesProcessed,
                   CONVERT(int, SUM(p.Pages)) AS Pages, CONVERT(int, SUM(p.Pages)) AS Items,
                   CONVERT(int, SUM(p.ItemsProcessed)) AS ItemsProcessed, CONVERT(int, SUM(p.PredictedPages)) AS PredictedPages,
                   CONVERT(int, SUM(p.Duplicates)) AS Duplicates
            INTO #production_activity
            FROM PartRows p
            LEFT JOIN dbo.[user] u ON u.id = p.UserId
            GROUP BY p.RunKey;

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
                   COUNT(CASE WHEN (@activityStatus IS NULL OR @activityStatus IN (N'', N'all') OR (@activityStatus = N'COMPLETED' AND Status = 'COMPLETED')
                       OR (@activityStatus = N'FAILED' AND Status = 'FAILED')
                       OR (@activityStatus = N'IN_PROGRESS' AND Status NOT IN ('COMPLETED', 'FAILED'))) THEN 1 END) AS RecentTotal,
                   JSON_QUERY(COALESCE((SELECT * FROM #production_activity
                               WHERE (@activityStatus IS NULL OR @activityStatus IN (N'', N'all') OR (@activityStatus = N'COMPLETED' AND Status = 'COMPLETED')
                       OR (@activityStatus = N'FAILED' AND Status = 'FAILED')
                       OR (@activityStatus = N'IN_PROGRESS' AND Status NOT IN ('COMPLETED', 'FAILED')))
                               ORDER BY CreatedAt DESC, ResultId DESC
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
                       SUM(CASE WHEN EvidenceStatus = 'COMPLETED' THEN 1 ELSE 0 END) AS BoxProcessedFiles
                FROM #scoped_rows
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

    public IAsyncEnumerable<InventoryExportRow> ReadInventoryExportAsync(IReadOnlySet<int> scope, bool allUsers)
    {
        var sql = InventorySql.FilesCte + """

            SELECT CONVERT(bit, CASE WHEN entry.BoxPending = 0 THEN 1 ELSE 0 END) AS BoxCompleted,
                   CONVERT(bit, CASE WHEN entry.EvidenceStatus = 'COMPLETED' THEN 1 ELSE 0 END) AS FileProcessed,
                   entry.ProcessingBoxKey AS ProcessingBox, entry.pys_box AS PysBox, p.codigo AS RecordId,
                   COALESCE(p.reception_date_raw, CONVERT(nvarchar(10), p.reception_date, 103), N'') AS ReceptionDate,
                   p.series_or_subseries AS Series, p.storage_unit AS StorageUnit,
                   p.record_type AS RecordType, p.record_number AS RecordNumber, p.observations AS Observations,
                   p.additional AS Additional, p.leader_name AS Leader, u.username AS AssignedTo,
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
        string? processingBox, int? coordinatorUserId, CancellationToken cancellationToken)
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
            var rows = new List<BoxReportRow>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                rows.Add(new BoxReportRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
                    reader.GetInt32(4), reader.GetInt64(5),
                    reader.IsDBNull(6) ? null : DateOnly.FromDateTime(reader.GetDateTime(6)),
                    reader.GetString(7), reader.GetString(8)));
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
