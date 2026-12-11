using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

internal sealed class QualityFiles(ProductionDbContext db)
{
    internal Task<int?> GetCurrentMinDpiAsync(CancellationToken cancellationToken) =>
        db.Empresas.AsNoTracking().Where(company => company.Id == db.CurrentEmpresaId)
            .Select(company => company.MinDpi).SingleOrDefaultAsync(cancellationToken);

    internal async Task<IReadOnlyList<ProductionFileMetadata>> GetQualityFilesForEntryAsync(
        ProductionEntry entry, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            // Non-relational providers (tests): resolve the load by key and match files by normalized name.
            var loadResultId = entry.Evidence?.ResultId ?? await db.Set<LoadEvidence>().AsNoTracking()
                .Where(load => load.RecordId == entry.Id).Select(load => (int?)load.ResultId)
                .FirstOrDefaultAsync(cancellationToken);
            if (loadResultId is null) return [];
            var candidates = await db.AuditResultFiles.AsNoTracking().Where(file => file.ResultId == loadResultId)
                .OrderByDescending(file => file.Id).ToListAsync(cancellationToken);
            return candidates.Where(file => AuditFileKeys.Compute(file.FileName).Equals(entry.Id, StringComparison.OrdinalIgnoreCase))
                .Select(file => new ProductionFileMetadata(file.Id, file.ResultId, file.TaskId, file.FileName, null, null,
                    file.Pages, file.SizeBytes, null, file.FileFormat, file.DpiX, file.DpiY, file.HasOcr, null,
                    file.EmpresaId, file.DpiApprovedByUserId, file.DpiApprovedAtUtc, file.DpiApprovalReason))
                .ToArray();
        }
        int? resultId = entry.Evidence?.ResultId;
        if (resultId is null)
        {
            var evidenceRows = await db.Database.SqlQueryRaw<int?>("""
                SELECT TOP (1) ResultId AS Value FROM dbo.production_load_evidence
                WHERE EmpresaId = @empresaId AND RecordId = @recordId
                """, new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
                new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = entry.Id })
                .ToListAsync(cancellationToken);
            resultId = evidenceRows.SingleOrDefault();
        }
        var files = await db.Database.SqlQueryRaw<ProductionFileMetadata>($"""
            SELECT f.id AS Id, f.result_id AS ResultId, CONVERT(nvarchar(250), f.task_id) AS TaskId,
                   f.filename AS FileName, f.file_path AS FilePath, f.source AS Source,
                   CONVERT(int, f.pages) AS Pages, CONVERT(bigint, f.size_bytes) AS SizeBytes,
                   CONVERT(datetime2, f.created_at) AS CreatedAt, f.file_format AS FileFormat,
                   TRY_CONVERT(float, f.dpi_x) AS DpiX, TRY_CONVERT(float, f.dpi_y) AS DpiY,
                   TRY_CONVERT(bit, f.has_ocr) AS HasOcr, CONVERT(nvarchar(250), f.compression) AS Compression,
                   CASE WHEN overrideEvent.action = 'DPI_OVERRIDE_APPROVED' THEN link.dpi_ok_by END AS DpiApprovedByUserId,
                   CASE WHEN overrideEvent.action = 'DPI_OVERRIDE_APPROVED' THEN link.dpi_ok_at END AS DpiApprovedAtUtc,
                   CASE WHEN overrideEvent.action = 'DPI_OVERRIDE_APPROVED' THEN link.dpi_ok_motivo END AS DpiApprovalReason,
                   f.empresa_id AS EmpresaId
            FROM dbo.result_file f
            {AuditFileKeys.Sql}
            LEFT JOIN dbo.production_file_link link ON link.result_file_id = f.id
            LEFT JOIN dbo.production_record linked ON linked.id = link.record_id
            OUTER APPLY (
                SELECT TOP (1) e.action
                FROM dbo.activity_event e
                WHERE e.empresa_id = f.empresa_id AND e.result_file_id = f.id
                  AND e.production_record_id = @recordId
                  AND e.action IN ('DPI_OVERRIDE_APPROVED', 'DPI_OVERRIDE_REVOKED')
                ORDER BY e.occurred_at DESC, e.id DESC
            ) overrideEvent
            WHERE f.empresa_id = @empresaId
              AND (linked.codigo = @recordId OR
                   (link.result_file_id IS NULL AND @resultId IS NOT NULL AND f.result_id = @resultId
                    AND TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = @recordId COLLATE Latin1_General_100_CI_AS))
            ORDER BY CASE WHEN link.result_file_id IS NULL THEN 1 ELSE 0 END, f.id DESC
            """,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = entry.Id },
            new SqlParameter("@resultId", SqlDbType.Int) { Value = resultId is int id ? id : DBNull.Value })
            .ToListAsync(cancellationToken);
        return files;
    }

    internal static AuditResultFile ToAuditResultFile(ProductionFileMetadata file) => new()
    {
        EmpresaId = file.EmpresaId, Id = file.Id, ResultId = file.ResultId, FileName = file.FileName ?? "",
        FileFormat = file.FileFormat, DpiX = file.DpiX, DpiY = file.DpiY,
        Pages = file.Pages ?? 0, SizeBytes = file.SizeBytes ?? 0, HasOcr = file.HasOcr,
        DpiApprovedByUserId = file.DpiApprovedByUserId, DpiApprovedAtUtc = file.DpiApprovedAtUtc,
        DpiApprovalReason = file.DpiApprovalReason
    };
}
