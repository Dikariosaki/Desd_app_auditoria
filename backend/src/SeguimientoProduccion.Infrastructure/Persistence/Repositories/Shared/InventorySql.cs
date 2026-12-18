using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

internal static class InventorySql
{
    internal static readonly string FilesCte = $"""
        SELECT RecordId, ResultId, [Status], RecordedAt
        INTO #inventory_evidence
        FROM dbo.production_load_evidence
        WHERE EmpresaId = @empresaId;

        CREATE UNIQUE CLUSTERED INDEX IX_inventory_evidence ON #inventory_evidence (RecordId);

        WITH Filtered AS
        (
            SELECT p.empresa_id, p.id AS record_pk, p.codigo AS id, b.codigo AS processing_box, b.pys_box AS pys_box, p.assigned_user_id, p.assigned_at,
                   p.reception_date, CASE WHEN @query IS NULL OR CHARINDEX(@query, p.codigo) > 0
                       OR CHARINDEX(@query, b.codigo) > 0 OR CHARINDEX(@query, b.pys_box) > 0
                       OR CHARINDEX(@query, p.series_or_subseries) > 0 OR CHARINDEX(@query, p.storage_unit) > 0
                       OR CHARINDEX(@query, p.record_type) > 0 OR CHARINDEX(@query, p.record_number) > 0
                       OR CHARINDEX(@query, p.observations) > 0 OR CHARINDEX(@query, p.additional) > 0
                       OR CHARINDEX(@query, p.leader_name) > 0 THEN 1 ELSE 0 END AS RecordMatches, e.ResultId AS result_id, e.[Status] AS EvidenceStatus, e.RecordedAt AS recorded_at,
                   r.collection_id, r.created_at, p.work_started_at, p.work_completed_at,
                   -- Caja realizada: al menos un expediente con carga completa y ninguno con carga sin terminar.
                   -- Un expediente sin archivo subido no la bloquea (la otra aplicación sube solo parte de cada caja).
                   CASE WHEN MAX(CASE WHEN e.[Status] = 'COMPLETED' THEN 1 ELSE 0 END) OVER (
                            PARTITION BY COALESCE(NULLIF(TRIM(b.codigo), N''), N'Sin caja')) = 0
                          OR MAX(CASE WHEN e.[Status] IS NOT NULL AND e.[Status] <> 'COMPLETED' THEN 1 ELSE 0 END) OVER (
                            PARTITION BY COALESCE(NULLIF(TRIM(b.codigo), N''), N'Sin caja')) = 1
                        THEN 1 ELSE 0 END AS BoxPending, r.user_id AS result_user_id,
                   CASE WHEN e.ResultId IS NOT NULL AND r.id IS NOT NULL THEN 1 ELSE 0 END AS HasResult
            FROM dbo.production_record p
            JOIN dbo.production_box b ON b.id = p.box_id
            LEFT JOIN #inventory_evidence e ON e.RecordId = p.id
            LEFT JOIN dbo.[result] r ON r.empresa_id = p.empresa_id AND r.id = e.ResultId AND r.deleted_at IS NULL
            WHERE p.empresa_id = @empresaId
              AND ((@allUsers = 1 AND (@selectedUserId IS NULL OR p.assigned_user_id = @selectedUserId))
                   OR (@allUsers = 0 AND p.assigned_user_id IS NOT NULL
                       AND p.assigned_user_id IN (SELECT TRY_CONVERT(int, [value]) FROM OPENJSON(@visibleUserIds)))
                   OR (@includeUnassigned = 1 AND @selectedUserId IS NULL AND p.assigned_user_id IS NULL))
              AND (@selectedUserId IS NULL OR p.assigned_user_id = @selectedUserId)
              AND (@coordinatorUserId IS NULL OR p.coordinator_user_id = @coordinatorUserId)
              AND (@fromDate IS NULL OR p.reception_date >= @fromDate)
              AND (@toDate IS NULL OR p.reception_date < @toDate)
              AND (@processingBox IS NULL OR COALESCE(NULLIF(TRIM(b.codigo), N''), N'Sin caja') = @processingBox)
        ), Matched AS
        (
            SELECT entry.*,
                   COALESCE(NULLIF(TRIM(entry.processing_box), N''), N'Sin caja') AS ProcessingBoxKey,
                   auditFile.FileId, auditFile.FileName, auditFile.Pages, auditFile.AuditStatus,
                   COALESCE(predictions.PredictedPages, 0) AS PredictedPages,
                   CASE WHEN auditFile.FileId IS NULL OR auditFile.Pages <= 0
                              OR COALESCE(predictions.PredictedPages, 0) < auditFile.Pages THEN CAST(1 AS bit)
                        ELSE CAST(0 AS bit) END AS PendingReview,
                   CASE WHEN auditFile.FileId IS NULL THEN CAST(NULL AS int)
                        WHEN auditFile.Pages - COALESCE(predictions.PredictedPages, 0) > 0
                            THEN CONVERT(int, auditFile.Pages - COALESCE(predictions.PredictedPages, 0))
                        ELSE 0 END AS PendingPages
            FROM Filtered entry
            OUTER APPLY
            (
                -- Archivo vinculado al expediente en su carga de evidencia. Los vínculos por nombre los guarda
                -- dbo.production_sync_evidence (paso 3), así que aquí basta la búsqueda por índice.
                SELECT TOP (1) f.id AS FileId, f.filename AS FileName, f.pages AS Pages, latest.[status] AS AuditStatus
                FROM dbo.production_file_link link
                JOIN dbo.result_file_vigente f ON f.id = link.result_file_id AND f.empresa_id = entry.empresa_id AND f.result_id = entry.result_id
                OUTER APPLY
                (
                    SELECT TOP (1) s.[status]
                    FROM dbo.result_status s
                    WHERE s.empresa_id = f.empresa_id AND s.result_id = f.result_id
                    ORDER BY s.last_updated DESC, s.id DESC
                ) latest
                WHERE link.record_id = entry.record_pk
                  AND {LinkedFileScope.Matches("f", "link", "entry.processing_box")}
                ORDER BY f.id DESC
            ) auditFile
            OUTER APPLY
            (
                -- auditFile ya es de la empresa; result_page tiene una fila por página (fallo = 0: con predicción).
                SELECT CONVERT(int, COUNT(*)) AS PredictedPages
                FROM dbo.result_page page
                WHERE page.result_file_id = auditFile.FileId AND page.fallo = 0
                  AND page.pagina >= 1
            ) predictions
            WHERE entry.RecordMatches = 1 OR entry.result_id IS NOT NULL
        ), DashboardScope AS
        (
            SELECT * FROM Matched
            WHERE (RecordMatches = 1 OR CHARINDEX(@query, FileName) > 0)
              AND (@boxSearch IS NULL OR CHARINDEX(@boxSearch, ProcessingBoxKey COLLATE Latin1_General_100_CI_AS) > 0
                   OR CHARINDEX(@boxSearch, pys_box COLLATE Latin1_General_100_CI_AS) > 0)
              AND (@collectionId IS NULL OR CHARINDEX(@collectionId, collection_id) > 0)
              AND (@loadStatus IS NULL OR COALESCE(EvidenceStatus, N'NO_LOAD') = @loadStatus
                   OR (@loadStatus = N'NOT_COMPLETED' AND COALESCE(EvidenceStatus, N'NO_LOAD') <> N'COMPLETED'))
              AND (@boxState IS NULL OR (@boxState = N'completed' AND BoxPending = 0)
                   OR (@boxState = N'pending' AND BoxPending = 1))
              AND (@assignmentState = N'all' OR (@assignmentState = N'unassigned' AND assigned_user_id IS NULL)
                   OR (@assignmentState = N'assigned' AND assigned_user_id IS NOT NULL))
              AND (@reviewState = N'all' OR (@reviewState = N'pending' AND PendingReview = 1)
                   OR (@reviewState = N'reviewed' AND PendingReview = 0))
        )
        """;

    internal static SqlParameter[] Parameters(int empresaId, string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds,
        bool allUsers, bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        string assignmentState, string reviewState, string? boxSearch, string? processingBox, string? collectionId, string? loadStatus,
        int page, int pageSize, string? boxState = null, int? coordinatorUserId = null) =>
    [
        new("@empresaId", SqlDbType.Int) { Value = empresaId },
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
        new("@coordinatorUserId", SqlDbType.Int) { Value = (object?)coordinatorUserId ?? DBNull.Value },
        new("@pageOffset", SqlDbType.Int) { Value = (page - 1) * pageSize },
        new("@pageSize", SqlDbType.Int) { Value = pageSize }
    ];
}
