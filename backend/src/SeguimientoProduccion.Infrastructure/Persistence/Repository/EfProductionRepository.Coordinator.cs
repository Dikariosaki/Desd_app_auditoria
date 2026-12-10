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
    public async Task<IReadOnlyList<CoordinatorAnalystLoad>> GetCoordinatorAnalystsAsync(int? leaderUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        var records = await GetKpiRecordsAsync(leaderUserId, null, fromUtc, toUtc, true, cancellationToken);
        if (records.Count == 0) return [];
        var files = await GetRecordFileLinksAsync(records.Select(item => (item.Record.RecordId, item.ResultId)).ToArray(),
            cancellationToken);
        var userIds = records.Select(item => item.Record.AssignedUserId!.Value).Distinct().ToArray();
        var usernames = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(user => userIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.Username, cancellationToken);
        return ProductionKpis.BuildAnalystLoads(records.Select(item => item.Record).ToArray(), files, usernames);
    }

    /// <summary>
    /// Records of the active empresa used for KPIs, optionally scoped to the boxes of a leader (same rule as the
    /// coordinator dashboard: production_leader_user.leader_key = production_record.leader_name), an assignee
    /// and an assignment date range.
    /// </summary>
    private async Task<IReadOnlyList<(KpiRecordRow Record, int? ResultId)>> GetKpiRecordsAsync(int? leaderUserId,
        int? assignedUserId, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, bool assignedOnly,
        CancellationToken cancellationToken)
    {
        var entries = db.Entries.AsNoTracking();
        if (leaderUserId is int leader)
        {
            var keys = (await db.LeaderMappings.AsNoTracking().Where(mapping => mapping.UserId == leader)
                    .Select(mapping => mapping.LeaderKey).ToListAsync(cancellationToken))
                .Select(key => key.Trim().ToUpperInvariant()).Distinct().ToArray();
            if (keys.Length == 0) return [];
            entries = entries.Where(entry => keys.Contains(entry.LeaderName.Trim().ToUpper()));
        }
        if (assignedOnly) entries = entries.Where(entry => entry.AssignedUserId != null);
        if (assignedUserId is int assigned) entries = entries.Where(entry => entry.AssignedUserId == assigned);
        if (fromUtc is not null) entries = entries.Where(entry => entry.AssignedAt >= fromUtc);
        if (toUtc is not null) entries = entries.Where(entry => entry.AssignedAt < toUtc);
        var rows = await entries.Select(entry => new
        {
            entry.Id, entry.ProcessingBox, entry.AssignedUserId, entry.AssignedAt, entry.WorkStartedAt,
            entry.WorkCompletedAt, entry.WorkCompletedByUserId,
            ResultId = entry.Evidence == null ? (int?)null : entry.Evidence.ResultId,
            ExternalStatus = entry.Evidence == null ? null : entry.Evidence.Status
        }).ToListAsync(cancellationToken);
        return rows.Select(row => (new KpiRecordRow(row.Id, row.ProcessingBox.Trim(), row.AssignedUserId, row.AssignedAt,
            row.WorkStartedAt, row.WorkCompletedAt, row.WorkCompletedByUserId, row.ExternalStatus), row.ResultId)).ToArray();
    }

    /// <summary>
    /// Files linked to the given records: explicit production_file_link rows win; otherwise the file of the
    /// record's load (result) whose normalized name equals the record ID. Mirrors <see cref="AuditFileKeySql"/>.
    /// </summary>
    private async Task<IReadOnlyList<RecordFileLink>> GetRecordFileLinksAsync(
        IReadOnlyCollection<(string RecordId, int? ResultId)> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0) return [];
        if (!db.Database.IsRelational())
        {
            var resultIds = records.Where(record => record.ResultId is not null).Select(record => record.ResultId!.Value)
                .Distinct().ToArray();
            var files = await db.AuditResultFiles.AsNoTracking().Where(file => resultIds.Contains(file.ResultId))
                .ToListAsync(cancellationToken);
            var filesByResult = files.ToLookup(file => file.ResultId);
            return records.Where(record => record.ResultId is not null)
                .SelectMany(record => filesByResult[record.ResultId!.Value]
                    .Where(file => AuditFileKey(file.FileName).Equals(record.RecordId, StringComparison.OrdinalIgnoreCase))
                    .Select(file => new RecordFileLink(record.RecordId, file.Id, file.Pages)))
                .ToArray();
        }
        var links = new List<RecordFileLink>();
        foreach (var chunk in records.Chunk(2_000))
        {
            var payload = JsonSerializer.Serialize(chunk.Select(record => new { r = record.RecordId, s = record.ResultId }));
            var sql = $"""
                SELECT link.production_record_id AS RecordId, f.id AS FileId, TRY_CONVERT(bigint, f.pages) AS Pages
                FROM OPENJSON(@records) WITH (RecordId nvarchar(250) '$.r') requested
                JOIN dbo.production_file_link link ON link.empresa_id = @empresaId
                    AND link.production_record_id = requested.RecordId COLLATE DATABASE_DEFAULT
                JOIN dbo.result_file f ON f.empresa_id = link.empresa_id AND f.id = link.result_file_id
                UNION ALL
                SELECT requested.RecordId, f.id, TRY_CONVERT(bigint, f.pages)
                FROM OPENJSON(@records) WITH (RecordId nvarchar(250) '$.r', ResultId int '$.s') requested
                JOIN dbo.result_file f ON f.empresa_id = @empresaId AND f.result_id = requested.ResultId
                {AuditFileKeySql}
                WHERE TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = requested.RecordId COLLATE Latin1_General_100_CI_AS
                  AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link link
                      WHERE link.empresa_id = f.empresa_id AND link.result_file_id = f.id)
                """;
            links.AddRange(await db.Database.SqlQueryRaw<RecordFileLink>(sql,
                new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
                new SqlParameter("@records", SqlDbType.NVarChar, -1) { Value = payload })
                .ToListAsync(cancellationToken));
        }
        return links;
    }

    public async Task<CoordinatorDashboardMetrics> GetCoordinatorDashboardAsync(int? leaderUserId, int? assignedUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            var records = await GetKpiRecordsAsync(leaderUserId, assignedUserId, fromUtc, toUtc, false, cancellationToken);
            var files = await GetRecordFileLinksAsync(records.Select(item => (item.Record.RecordId, item.ResultId)).ToArray(),
                cancellationToken);
            return ProductionKpis.BuildCoordinatorMetrics(records.Select(item => item.Record).ToArray(), files);
        }
        var sql = $"""
            SET NOCOUNT ON;
            SELECT f.empresa_id AS EmpresaId, f.id AS FileId, f.result_id AS ResultId,
                   TRY_CONVERT(bigint, f.pages) AS Pages, fileKey.Value AS RecordKey
            INTO #CoordinatorFiles
            FROM dbo.result_file f
            {AuditFileKeySql}
            WHERE f.empresa_id = @empresaId;
            CREATE INDEX IX_CoordinatorFiles_Record ON #CoordinatorFiles(empresaId, ResultId, RecordKey) INCLUDE(FileId, Pages);
            -- La vista de evidencia se evalua una sola vez; unirla directamente la volvia a evaluar dentro del plan.
            SELECT RecordId, ResultId, [Status]
            INTO #CoordinatorEvidence
            FROM dbo.production_load_evidence
            WHERE EmpresaId = @empresaId;
            CREATE UNIQUE CLUSTERED INDEX IX_CoordinatorEvidence ON #CoordinatorEvidence (RecordId);
            SELECT p.empresa_id, p.id, TRIM(p.processing_box) AS BoxCode, p.assigned_user_id,
                   p.work_completed_at, e.ResultId, e.[Status] AS ExternalStatus
            INTO #CoordinatorRecords
            FROM dbo.production_record p
            LEFT JOIN #CoordinatorEvidence e ON e.RecordId = p.id
            WHERE p.empresa_id = @empresaId
              AND (@assignedUserId IS NULL OR p.assigned_user_id = @assignedUserId)
              AND (@fromUtc IS NULL OR p.assigned_at >= @fromUtc)
              AND (@toUtc IS NULL OR p.assigned_at < @toUtc)
              AND (@leaderUserId IS NULL OR EXISTS
                (SELECT 1 FROM dbo.production_leader_user leader
                 WHERE leader.empresa_id = p.empresa_id AND leader.user_id = @leaderUserId
                   AND UPPER(TRIM(leader.leader_key)) = UPPER(TRIM(p.leader_name))));
            CREATE INDEX IX_CoordinatorRecords_Id ON #CoordinatorRecords(empresa_id, id);
            SELECT record.id AS RecordId, record.BoxCode, record.work_completed_at,
                   record.ExternalStatus, coordinatorFile.FileId, coordinatorFile.Pages
            INTO #CoordinatorFileRows
            FROM #CoordinatorRecords record
            JOIN dbo.production_file_link link ON link.empresa_id = record.empresa_id
                AND link.production_record_id = record.id
            JOIN #CoordinatorFiles coordinatorFile ON coordinatorFile.EmpresaId = record.empresa_id
                AND coordinatorFile.FileId = link.result_file_id
            UNION ALL
            SELECT record.id, record.BoxCode, record.work_completed_at, record.ExternalStatus,
                   coordinatorFile.FileId, coordinatorFile.Pages
            FROM #CoordinatorRecords record
            JOIN #CoordinatorFiles coordinatorFile ON coordinatorFile.EmpresaId = record.empresa_id
                AND coordinatorFile.ResultId = record.ResultId
                AND coordinatorFile.RecordKey COLLATE Latin1_General_100_CI_AS = record.id COLLATE Latin1_General_100_CI_AS
            WHERE NOT EXISTS (SELECT 1 FROM dbo.production_file_link link
                WHERE link.empresa_id = coordinatorFile.EmpresaId AND link.result_file_id = coordinatorFile.FileId);
            SELECT FileId, MAX(Pages) AS Pages,
                   MAX(CASE WHEN work_completed_at IS NOT NULL THEN 1 ELSE 0 END) AS Processed,
                   MAX(CASE WHEN ExternalStatus = N'COMPLETED' THEN 1 ELSE 0 END) AS ExternallyCompleted
            INTO #CoordinatorUniqueFiles FROM #CoordinatorFileRows GROUP BY FileId;
            SELECT BoxCode, MAX(CASE WHEN work_completed_at IS NULL THEN 1 ELSE 0 END) AS HasPending
            INTO #CoordinatorBoxStates FROM #CoordinatorRecords
            WHERE BoxCode <> N'' GROUP BY BoxCode;
            SELECT (SELECT COUNT(*) FROM #CoordinatorBoxStates) AS TotalBoxes,
                   (SELECT COUNT(*) FROM #CoordinatorBoxStates WHERE HasPending = 0) AS CompletedBoxes,
                   (SELECT COUNT(*) FROM #CoordinatorBoxStates WHERE HasPending = 1) AS PendingBoxes,
                   (SELECT COUNT(*) FROM #CoordinatorUniqueFiles) AS TotalFiles,
                   (SELECT COUNT(*) FROM #CoordinatorUniqueFiles WHERE Processed = 1) AS ProcessedFiles,
                   (SELECT COUNT(*) FROM #CoordinatorUniqueFiles WHERE Processed = 0) AS PendingFiles,
                   COALESCE((SELECT SUM(Pages) FROM #CoordinatorUniqueFiles WHERE Processed = 1), 0) AS ProcessedPages,
                   COALESCE((SELECT SUM(Pages) FROM #CoordinatorUniqueFiles), 0) AS TotalPages,
                   (SELECT COUNT(*) FROM #CoordinatorUniqueFiles WHERE ExternallyCompleted = 1) AS ExternallyCompletedFiles;
            DROP TABLE #CoordinatorEvidence, #CoordinatorFiles, #CoordinatorRecords, #CoordinatorFileRows, #CoordinatorUniqueFiles, #CoordinatorBoxStates;
            """;
        var rows = await db.Database.SqlQueryRaw<CoordinatorDashboardMetrics>(sql,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@leaderUserId", SqlDbType.Int) { Value = leaderUserId is int leader ? leader : DBNull.Value },
            new SqlParameter("@assignedUserId", SqlDbType.Int) { Value = assignedUserId is int assigned ? assigned : DBNull.Value },
            new SqlParameter("@fromUtc", SqlDbType.DateTimeOffset) { Value = fromUtc is DateTimeOffset from ? from : DBNull.Value },
            new SqlParameter("@toUtc", SqlDbType.DateTimeOffset) { Value = toUtc is DateTimeOffset to ? to : DBNull.Value })
            .ToListAsync(cancellationToken);
        return rows.Single();
    }

    public async Task<IReadOnlyList<CoordinatorBoxSummary>> GetCoordinatorBoxesAsync(IReadOnlyCollection<string>? leaderKeys,
        int? assignedUserId, string assignmentState, string? query, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        CancellationToken cancellationToken, bool pendingOnly = false)
    {
        var records = db.Entries.AsNoTracking();
        if (leaderKeys is not null)
        {
            if (leaderKeys.Count == 0) return [];
            var normalizedKeys = leaderKeys.Select(key => key.Trim().ToUpperInvariant()).Distinct().ToArray();
            records = records.Where(entry => normalizedKeys.Contains(entry.LeaderName.Trim().ToUpper()));
        }
        if (assignedUserId is int userId) records = records.Where(entry => entry.AssignedUserId == userId);
        if (pendingOnly) records = records.Where(entry => entry.WorkCompletedAt == null);
        if (assignmentState == "assigned") records = records.Where(entry => entry.AssignedUserId != null);
        else if (assignmentState == "unassigned") records = records.Where(entry => entry.AssignedUserId == null);
        if (!string.IsNullOrWhiteSpace(query)) records = records.Where(entry => entry.ProcessingBox.Contains(query));
        if (fromUtc is not null) records = records.Where(entry => entry.AssignedAt >= fromUtc);
        if (toUtc is not null) records = records.Where(entry => entry.AssignedAt < toUtc);
        var rows = await records.Where(entry => entry.ProcessingBox.Trim() != "")
            .Select(entry => new { entry.ProcessingBox, entry.AssignedUserId, entry.AssignedAt, entry.LeaderName,
                entry.WorkOpenedAt, entry.WorkStartedAt, entry.WorkCompletedAt })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(entry => entry.ProcessingBox.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var boxRows = group.ToArray();
                var completed = boxRows.Count(row => row.WorkCompletedAt is not null);
                return new CoordinatorBoxSummary(group.Key, boxRows.Length, completed, boxRows.Length - completed,
                    boxRows.Count(row => row.AssignedUserId is null), boxRows.Where(row => row.AssignedUserId is not null)
                        .Select(row => row.AssignedUserId!.Value).Distinct().Order().ToArray(),
                    boxRows.Select(row => row.LeaderName.Trim()).Where(name => name.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                    boxRows.Max(row => row.AssignedAt), boxRows.Where(row => row.WorkOpenedAt is not null).Min(row => row.WorkOpenedAt),
                    boxRows.Where(row => row.WorkStartedAt is not null).Min(row => row.WorkStartedAt),
                    boxRows.Where(row => row.WorkCompletedAt is not null).Max(row => row.WorkCompletedAt),
                    completed == boxRows.Length ? "completed" : completed > 0 ? "in-progress" : "pending");
            }).OrderBy(box => box.State == "completed" ? 2 : box.State == "in-progress" ? 1 : 0)
            .ThenBy(box => box.BoxCode, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
