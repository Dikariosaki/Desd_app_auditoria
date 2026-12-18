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
    /// <summary>Fila de <see cref="GetQualityFilesForEntriesAsync"/>: el archivo y el expediente (codigo) al que pertenece.</summary>
    internal sealed record QualityFileRow(long RecordPk, int Id, int ResultId, string? TaskId, string? FileName,
        string? FilePath, string? Source, int? Pages, long? SizeBytes, DateTime? CreatedAt, string? FileFormat,
        double? DpiX, double? DpiY, bool? HasOcr, string? Compression, int EmpresaId,
        int? DpiApprovedByUserId, DateTimeOffset? DpiApprovedAtUtc, string? DpiApprovalReason, int Linked);

    internal Task<int?> GetCurrentMinDpiAsync(CancellationToken cancellationToken) =>
        db.Empresas.AsNoTracking().Where(company => company.Id == db.CurrentEmpresaId)
            .Select(company => company.MinDpi).SingleOrDefaultAsync(cancellationToken);

    internal async Task<IReadOnlyList<ProductionFileMetadata>> GetQualityFilesForEntryAsync(
        ProductionEntry entry, CancellationToken cancellationToken) =>
        (await GetQualityFilesForEntriesAsync([entry], cancellationToken)).GetValueOrDefault(entry.RecordId) ?? [];

    /// <summary>
    /// Archivos de varios expedientes en UNA consulta (antes era una o dos por expediente). Primero los vinculados en
    /// production_file_link al expediente; después, los de su carga cuyo nombre es el ID y aún no tienen vínculo
    /// (production_sync_evidence los vincula en segundos). Clave del diccionario: production_record.id.
    /// </summary>
    internal async Task<IReadOnlyDictionary<long, IReadOnlyList<ProductionFileMetadata>>> GetQualityFilesForEntriesAsync(
        IReadOnlyCollection<ProductionEntry> entries, CancellationToken cancellationToken)
    {
        if (entries.Count == 0) return new Dictionary<long, IReadOnlyList<ProductionFileMetadata>>();
        if (!db.Database.IsRelational()) return await GetInMemoryAsync(entries, cancellationToken);
        var rows = new List<QualityFileRow>();
        foreach (var chunk in entries.Select(entry => entry.RecordId).Distinct().Chunk(2_000))
        {
            rows.AddRange(await db.Database.SqlQueryRaw<QualityFileRow>($"""
                WITH Requested AS
                (
                    SELECT p.id AS RecordPk, p.codigo, e.ResultId, b.codigo AS BoxCode
                    FROM OPENJSON(@records) WITH (Pk bigint '$') req
                    JOIN dbo.production_record p ON p.id = req.Pk AND p.empresa_id = @empresaId
                    JOIN dbo.production_box b ON b.id = p.box_id
                    LEFT JOIN dbo.production_load_evidence e ON e.EmpresaId = p.empresa_id AND e.RecordId = p.id
                ), Files AS
                (
                    SELECT r.RecordPk, link.result_file_id AS FileId, 1 AS Linked
                    FROM Requested r
                    JOIN dbo.production_file_link link ON link.record_id = r.RecordPk
                    JOIN dbo.result_file_vigente lf ON lf.id = link.result_file_id
                    WHERE {LinkedFileScope.Matches("lf", "link", "r.BoxCode")}
                    UNION ALL
                    SELECT r.RecordPk, f.id, 0
                    FROM Requested r
                    JOIN dbo.result_file_vigente f ON f.empresa_id = @empresaId AND f.result_id = r.ResultId
                    {AuditFileKeys.Sql}
                    WHERE NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WHERE l.result_file_id = f.id)
                      AND TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = r.codigo COLLATE Latin1_General_100_CI_AS
                )
                SELECT x.RecordPk, f.id AS Id, f.result_id AS ResultId, CONVERT(nvarchar(250), f.task_id) AS TaskId,
                       f.filename AS FileName, f.file_path AS FilePath, f.source AS Source,
                       CONVERT(int, f.pages) AS Pages, CONVERT(bigint, f.size_bytes) AS SizeBytes,
                       CONVERT(datetime2, f.created_at) AS CreatedAt, f.file_format AS FileFormat,
                       TRY_CONVERT(float, f.dpi_x) AS DpiX, TRY_CONVERT(float, f.dpi_y) AS DpiY,
                       TRY_CONVERT(bit, f.has_ocr) AS HasOcr, CONVERT(nvarchar(250), f.compression) AS Compression,
                       f.empresa_id AS EmpresaId, link.dpi_ok_by AS DpiApprovedByUserId, link.dpi_ok_at AS DpiApprovedAtUtc,
                       link.dpi_ok_motivo AS DpiApprovalReason, x.Linked
                FROM Files x
                JOIN dbo.result_file f ON f.id = x.FileId AND f.empresa_id = @empresaId
                LEFT JOIN dbo.production_file_link link ON link.result_file_id = f.id
                """,
                new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
                new SqlParameter("@records", SqlDbType.NVarChar, -1) { Value = JsonSerializer.Serialize(chunk) })
                .ToListAsync(cancellationToken));
        }
        return rows.GroupBy(row => row.RecordPk).ToDictionary(group => group.Key,
            group => (IReadOnlyList<ProductionFileMetadata>)group
                .OrderByDescending(row => row.Linked).ThenByDescending(row => row.Id)
                .Select(row => new ProductionFileMetadata(row.Id, row.ResultId, row.TaskId, row.FileName, row.FilePath,
                    row.Source, row.Pages, row.SizeBytes, row.CreatedAt, row.FileFormat, row.DpiX, row.DpiY, row.HasOcr,
                    row.Compression, row.EmpresaId, row.DpiApprovedByUserId, row.DpiApprovedAtUtc, row.DpiApprovalReason))
                .ToArray());
    }

    /// <summary>Proveedores no relacionales (pruebas): se resuelve la carga por clave y se compara el nombre normalizado.</summary>
    private async Task<IReadOnlyDictionary<long, IReadOnlyList<ProductionFileMetadata>>> GetInMemoryAsync(
        IReadOnlyCollection<ProductionEntry> entries, CancellationToken cancellationToken)
    {
        var result = new Dictionary<long, IReadOnlyList<ProductionFileMetadata>>();
        foreach (var entry in entries)
        {
            var loadResultId = entry.Evidence?.ResultId ?? await db.Set<LoadEvidence>().AsNoTracking()
                .Where(load => load.RecordId == entry.RecordId).Select(load => (int?)load.ResultId)
                .FirstOrDefaultAsync(cancellationToken);
            if (loadResultId is null) { result[entry.RecordId] = []; continue; }
            var candidates = await db.AuditResultFiles.AsNoTracking().Where(file => file.ResultId == loadResultId)
                .OrderByDescending(file => file.Id).ToListAsync(cancellationToken);
            result[entry.RecordId] = candidates
                .Where(file => AuditFileKeys.Compute(file.FileName).Equals(entry.Id, StringComparison.OrdinalIgnoreCase))
                .Select(file => new ProductionFileMetadata(file.Id, file.ResultId, file.TaskId, file.FileName, null, null,
                    file.Pages, file.SizeBytes, null, file.FileFormat, file.DpiX, file.DpiY, file.HasOcr, null,
                    file.EmpresaId, file.DpiApprovedByUserId, file.DpiApprovedAtUtc, file.DpiApprovalReason))
                .ToArray();
        }
        return result;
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
