using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

internal sealed class CoordinatorData(ProductionDbContext db)
{
    /// <summary>
    /// Records of the active empresa used for KPIs, optionally scoped to the boxes assigned to a coordinator
    /// (production_record.coordinator_user_id), an assignee and an assignment date range.
    /// </summary>
    internal async Task<IReadOnlyList<(KpiRecordRow Record, string Code, int? ResultId)>> GetKpiRecordsAsync(int? coordinatorUserId,
        int? assignedUserId, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, bool assignedOnly,
        CancellationToken cancellationToken)
    {
        var entries = db.Entries.AsNoTracking();
        if (coordinatorUserId is int coordinator) entries = entries.Where(entry => entry.CoordinatorUserId == coordinator);
        if (assignedOnly) entries = entries.Where(entry => entry.AssignedUserId != null);
        if (assignedUserId is int assigned) entries = entries.Where(entry => entry.AssignedUserId == assigned);
        if (fromUtc is not null) entries = entries.Where(entry => entry.AssignedAt >= fromUtc);
        if (toUtc is not null) entries = entries.Where(entry => entry.AssignedAt < toUtc);
        var rows = await entries.Select(entry => new
        {
            entry.RecordId, entry.Id, ProcessingBox = entry.Box!.Code, entry.AssignedUserId, entry.AssignedAt, entry.WorkStartedAt,
            entry.WorkCompletedAt, entry.WorkCompletedByUserId,
            ResultId = entry.Evidence == null ? (int?)null : entry.Evidence.ResultId,
            ExternalStatus = entry.Evidence == null ? null : entry.Evidence.Status
        }).ToListAsync(cancellationToken);
        return rows.Select(row => (new KpiRecordRow(row.RecordId, row.ProcessingBox.Trim(), row.AssignedUserId, row.AssignedAt,
            row.WorkStartedAt, row.WorkCompletedAt, row.WorkCompletedByUserId, row.ExternalStatus), row.Id, row.ResultId)).ToArray();
    }

    /// <summary>
    /// Files linked to the given records: explicit production_file_link rows win; otherwise the file of the
    /// record's load (result) whose normalized name equals the record ID. Mirrors <see cref="AuditFileKeys.Sql"/>.
    /// </summary>
    internal async Task<IReadOnlyList<RecordFileLink>> GetRecordFileLinksAsync(
        IReadOnlyCollection<(long RecordId, string Code, int? ResultId)> records, CancellationToken cancellationToken)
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
                    .Where(file => AuditFileKeys.Compute(file.FileName).Equals(record.Code, StringComparison.OrdinalIgnoreCase))
                    .Select(file => new RecordFileLink(record.RecordId, file.Id, file.Pages)))
                .ToArray();
        }
        var links = new List<RecordFileLink>();
        foreach (var chunk in records.Chunk(2_000))
        {
            var payload = JsonSerializer.Serialize(chunk.Select(record => new { r = record.RecordId, c = record.Code, s = record.ResultId }));
            var sql = $"""
                SELECT pr.id AS RecordId, f.id AS FileId, TRY_CONVERT(bigint, f.pages) AS Pages
                FROM OPENJSON(@records) WITH (RecordId bigint '$.r') requested
                JOIN dbo.production_record pr ON pr.empresa_id = @empresaId AND pr.id = requested.RecordId
                JOIN dbo.production_file_link link ON link.record_id = pr.id
                JOIN dbo.result_file_vigente f ON f.id = link.result_file_id
                JOIN dbo.production_box pb ON pb.id = pr.box_id
                WHERE {LinkedFileScope.Matches("f", "link", "pb.codigo")}
                UNION ALL
                SELECT requested.RecordId, f.id, TRY_CONVERT(bigint, f.pages)
                FROM OPENJSON(@records) WITH (RecordId bigint '$.r', Code nvarchar(250) '$.c', ResultId int '$.s') requested
                JOIN dbo.result_file_vigente f ON f.empresa_id = @empresaId AND f.result_id = requested.ResultId
                {AuditFileKeys.Sql}
                WHERE TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = requested.Code COLLATE Latin1_General_100_CI_AS
                  AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link link WHERE link.result_file_id = f.id)
                """;
            links.AddRange(await db.Database.SqlQueryRaw<RecordFileLink>(sql,
                new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
                new SqlParameter("@records", SqlDbType.NVarChar, -1) { Value = payload })
                .ToListAsync(cancellationToken));
        }
        return links;
    }
}
