using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class AuditRepository(ProductionDbContext db) : IAuditRepository
{
    private readonly QualityFiles qualityFileReader = new(db);

    public async Task<bool> LinkAuditFileAsync(int fileId, long recordKey, int userId, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return false;
        var sql = $$"""
            INSERT dbo.production_file_link (result_file_id, record_id, es_manual, linked_by_user_id)
            SELECT f.id, p.id, 1, @userId
            FROM dbo.result_file f
            JOIN dbo.[result] r ON r.empresa_id = f.empresa_id AND r.id = f.result_id AND r.deleted_at IS NULL
            JOIN dbo.production_record p ON p.empresa_id = f.empresa_id AND p.id = @recordKey
            {{AuditFileKeys.Sql}}
            WHERE f.empresa_id = @empresaId AND f.id = @fileId
              AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WITH (UPDLOCK, HOLDLOCK)
                  WHERE l.result_file_id = f.id)
              AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WITH (UPDLOCK, HOLDLOCK)
                  WHERE l.record_id = p.id)
              AND NOT EXISTS (SELECT 1 FROM dbo.production_record existing
                  WHERE existing.empresa_id = f.empresa_id
                  AND existing.codigo COLLATE Latin1_General_100_CI_AS = TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS)
            """;
        var affected = await db.Database.ExecuteSqlRawAsync(sql,
        [
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@fileId", SqlDbType.Int) { Value = fileId },
            new SqlParameter("@recordKey", SqlDbType.BigInt) { Value = recordKey },
            new SqlParameter("@userId", SqlDbType.Int) { Value = userId }
        ], cancellationToken);
        if (affected == 1) await WorkStateSync.RunAsync(db, cancellationToken);
        return affected == 1;
    }

    public async Task<bool> ApproveDpiOverrideAsync(int fileId, long recordKey, int userId, string reason,
        DateTimeOffset approvedAt, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return false;
        if (!db.Database.IsRelational())
            return await SetDpiOverrideInMemoryAsync(fileId, recordKey, userId, approvedAt, reason, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var record = await db.Entries.AsNoTracking().Where(entry => entry.RecordId == recordKey)
            .Select(entry => new { entry.Id, entry.BoxId }).SingleOrDefaultAsync(cancellationToken);
        var file = await db.AuditResultFiles.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == fileId, cancellationToken);
        if (record is null || file is null) return false;
        if (!await IsFileOfRecordAsync(fileId, file.ResultId, recordKey, record.Id, cancellationToken)) return false;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.production_file_link SET dpi_ok_by = {userId}, dpi_ok_at = {approvedAt}, dpi_ok_motivo = {reason}
            WHERE result_file_id = {fileId}
            """, cancellationToken);
        // Archivo vinculado solo por nombre (sin fila en production_file_link): se crea el vínculo para guardar la aprobación.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.production_file_link (result_file_id, record_id, es_manual, linked_by_user_id, dpi_ok_by, dpi_ok_at, dpi_ok_motivo)
            SELECT {fileId}, p.id, 0, {userId}, {userId}, {approvedAt}, {reason}
            FROM dbo.production_record p
            WHERE p.empresa_id = {db.CurrentEmpresaId} AND p.id = {recordKey}
              AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WHERE l.result_file_id = {fileId})
            """, cancellationToken);
        await AddDpiEventAsync(ProductionEventActions.DpiOverrideApproved, fileId, recordKey, record.BoxId, userId, approvedAt, reason, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await WorkStateSync.RunAsync(db, cancellationToken);
        return true;
    }

    /// <summary>
    /// El archivo es del expediente: vinculado a él o, sin vínculo, de su carga y con su ID como nombre.
    /// </summary>
    private async Task<bool> IsFileOfRecordAsync(int fileId, int resultId, long recordKey, string recordId,
        CancellationToken cancellationToken) =>
        await db.Database.SqlQueryRaw<int>($"""
            SELECT COUNT(*) AS Value
            FROM dbo.result_file f
            {AuditFileKeys.Sql}
            LEFT JOIN dbo.production_file_link link ON link.result_file_id = f.id
            WHERE f.empresa_id = @empresaId AND f.id = @fileId AND
                (link.record_id = @recordKey OR
                 (link.result_file_id IS NULL AND f.result_id = @resultId
                  AND TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = @recordId COLLATE Latin1_General_100_CI_AS))
            """,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@fileId", SqlDbType.Int) { Value = fileId },
            new SqlParameter("@resultId", SqlDbType.Int) { Value = resultId },
            new SqlParameter("@recordKey", SqlDbType.BigInt) { Value = recordKey },
            new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = recordId })
            .SingleAsync(cancellationToken) > 0;

    private async Task AddDpiEventAsync(string action, int fileId, long recordKey, int boxId, int userId, DateTimeOffset at,
        string? reason, CancellationToken cancellationToken)
    {
        db.Events.Add(ProductionEvents.ForAction(action, userId, at, recordId: recordKey, boxId: boxId,
            resultFileId: fileId, text: reason));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> RevokeDpiOverrideAsync(int fileId, long recordKey, int userId,
        DateTimeOffset revokedAt, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return false;
        if (!db.Database.IsRelational())
            return await SetDpiOverrideInMemoryAsync(fileId, recordKey, null, null, null, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var userExists = await db.Users.IgnoreQueryFilters().AnyAsync(user => user.Id == userId, cancellationToken);
        var record = await db.Entries.AsNoTracking().Where(entry => entry.RecordId == recordKey)
            .Select(entry => new { entry.Id, entry.BoxId }).SingleOrDefaultAsync(cancellationToken);
        var file = await db.AuditResultFiles.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == fileId, cancellationToken);
        if (!userExists || record is null || file is null) return false;
        if (!await IsFileOfRecordAsync(fileId, file.ResultId, recordKey, record.Id, cancellationToken)) return false;
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.production_file_link SET dpi_ok_by = NULL, dpi_ok_at = NULL, dpi_ok_motivo = NULL
            WHERE result_file_id = {fileId} AND dpi_ok_by IS NOT NULL
            """, cancellationToken);
        if (updated == 0) return false;
        await AddDpiEventAsync(ProductionEventActions.DpiOverrideRevoked, fileId, recordKey, record.BoxId, userId, revokedAt, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>Non-relational twin of the DPI override approve/revoke (approval kept on the file entity).</summary>
    private async Task<bool> SetDpiOverrideInMemoryAsync(int fileId, long recordKey, int? userId,
        DateTimeOffset? at, string? reason, CancellationToken cancellationToken)
    {
        var record = await db.Entries.AsNoTracking().Include(entry => entry.Evidence)
            .SingleOrDefaultAsync(entry => entry.RecordId == recordKey, cancellationToken);
        var file = await db.AuditResultFiles.SingleOrDefaultAsync(candidate => candidate.Id == fileId, cancellationToken);
        if (record is null || file is null) return false;
        var linked = await qualityFileReader.GetQualityFilesForEntryAsync(record, cancellationToken);
        if (linked.All(candidate => candidate.Id != fileId)) return false;
        if (userId is null && file.DpiApprovedByUserId is null) return false;
        file.DpiApprovedByUserId = userId;
        file.DpiApprovedAtUtc = at;
        file.DpiApprovalReason = reason;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<UnlinkedAuditFilePage> GetUnlinkedAuditFilesAsync(int? owner, string? query, int page,
        CancellationToken cancellationToken)
    {
        const int pageSize = 25;
        if (db.CurrentEmpresaId <= 0) return new([], page, pageSize, 0);
        var sql = $$"""
            SELECT f.id AS FileId, f.result_id AS ResultId, f.filename AS FileName,
                   r.collection_id AS CollectionId, f.pages AS Pages, f.created_at AS CreatedAt, COUNT(*) OVER() AS TotalCount
            FROM dbo.result_file f
            JOIN dbo.[result] r ON r.empresa_id = f.empresa_id AND r.id = f.result_id AND r.deleted_at IS NULL
            WHERE f.empresa_id = @empresaId AND (@owner IS NULL OR r.user_id = @owner)
              AND (@query IS NULL OR CHARINDEX(@query, f.filename) > 0 OR CHARINDEX(@query, r.collection_id) > 0)
              -- production_sync_evidence ya vinculó los archivos cuyo nombre o carpeta coincide con el inventario.
              AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WHERE l.result_file_id = f.id)
            ORDER BY f.created_at DESC, f.id DESC
            OFFSET @offset ROWS FETCH NEXT 25 ROWS ONLY
            """;
        var items = await db.Database.SqlQueryRaw<UnlinkedAuditFile>(sql,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@owner", SqlDbType.Int) { Value = (object?)owner ?? DBNull.Value },
            new SqlParameter("@query", SqlDbType.NVarChar, 250) { Value = string.IsNullOrEmpty(query) ? DBNull.Value : query },
            new SqlParameter("@offset", SqlDbType.Int) { Value = (page - 1) * pageSize })
            .ToListAsync(cancellationToken);
        return new(items, page, pageSize, items.FirstOrDefault()?.TotalCount ?? 0);
    }

    public async Task<AuditResultsDashboard> GetAuditResultsDashboardAsync(
        IReadOnlyCollection<int> visibleUserIds, int? selectedUserId, DateOnly? from, DateOnly? to,
        string? collectionId, CancellationToken cancellationToken)
    {
        var results = db.AuditResults.AsNoTracking()
            .Where(result => result.DeletedAt == null && visibleUserIds.Contains(result.UserId));
        if (selectedUserId is int userId) results = results.Where(result => result.UserId == userId);
        if (from is DateOnly start) results = results.Where(result => result.CreatedAt >= start.ToDateTime(TimeOnly.MinValue));
        if (to is DateOnly end) results = results.Where(result => result.CreatedAt < end.AddDays(1).ToDateTime(TimeOnly.MinValue));
        if (!string.IsNullOrWhiteSpace(collectionId)) results = results.Where(result => result.CollectionId.Contains(collectionId));
        var collections = await results.CountAsync(cancellationToken);
        // Los totales cuentan una sola copia de cada archivo por caja; el detalle por carga muestra todo lo subido.
        var uniqueFiles = db.Database.IsRelational()
            ? db.AuditResultFiles.FromSqlRaw("SELECT * FROM dbo.result_file_vigente AS v")
            : db.AuditResultFiles;
        var files = await uniqueFiles.AsNoTracking().CountAsync(file => results.Any(result => result.Id == file.ResultId), cancellationToken);
        var items = await uniqueFiles.AsNoTracking()
            .Where(file => results.Any(result => result.Id == file.ResultId))
            .SumAsync(file => (int?)file.Pages, cancellationToken) ?? 0;
        var latestStatuses = await db.AuditResultStatuses.AsNoTracking()
            .Where(status => results.Any(result => result.Id == status.ResultId))
            .GroupBy(status => status.ResultId)
            .Select(group => group.OrderByDescending(status => status.LastUpdated).ThenByDescending(status => status.Id).First())
            .ToListAsync(cancellationToken);
        var completedIds = latestStatuses.Where(status => status.Status == "COMPLETED").Select(status => status.ResultId).ToArray();
        var processed = uniqueFiles.AsNoTracking()
            .Where(file => results.Any(result => result.Id == file.ResultId) && completedIds.Contains(file.ResultId));
        var filesProcessed = await processed.CountAsync(cancellationToken);
        var itemsProcessed = await processed.SumAsync(file => (int?)file.Pages, cancellationToken) ?? 0;
        var predictedPages = await db.AuditResultPages.AsNoTracking()
            .CountAsync(page => !page.Failed && uniqueFiles.Any(file => file.Id == page.ResultFileId
                && results.Any(result => result.Id == file.ResultId)), cancellationToken);
        var duplicates = await db.AuditResultDuplicates.AsNoTracking()
            .CountAsync(duplicate => uniqueFiles.Any(file => file.Id == duplicate.ResultFileId
                && results.Any(result => result.Id == file.ResultId)), cancellationToken);
        var failedCollections = latestStatuses.Count(status => status.Status == "FAILED");
        var activeCollections = latestStatuses.Count(status => status.Status != "FAILED" && status.Status != "COMPLETED");

        var recent = await results.OrderByDescending(result => result.CreatedAt).ThenByDescending(result => result.Id)
            .Select(result => new RecentAuditResult(
                result.Id,
                result.CollectionId,
                result.UserId,
                db.Users.Where(user => user.Id == result.UserId).Select(user => user.Username).FirstOrDefault() ?? "Usuario no disponible",
                result.CreatedAt,
                db.AuditResultStatuses.Where(status => status.ResultId == result.Id).OrderByDescending(status => status.LastUpdated)
                    .ThenByDescending(status => status.Id).Select(status => status.Status).FirstOrDefault() ?? "SIN ESTADO",
                db.AuditResultFiles.Count(file => file.ResultId == result.Id),
                db.AuditResultFiles.Where(file => file.ResultId == result.Id).Sum(file => (int?)file.Pages) ?? 0,
                db.AuditResultStatuses.Where(status => status.ResultId == result.Id).OrderByDescending(status => status.LastUpdated)
                    .ThenByDescending(status => status.Id).Select(status => status.TotalFilesProcessed).FirstOrDefault() ?? 0,
                db.AuditResultFiles.Where(file => file.ResultId == result.Id).Sum(file => (int?)file.Pages) ?? 0,
                db.AuditResultStatuses.Where(status => status.ResultId == result.Id).OrderByDescending(status => status.LastUpdated)
                    .ThenByDescending(status => status.Id).Select(status => status.TotalItemsProcessed).FirstOrDefault(),
                db.AuditResultPages.Count(page => !page.Failed && page.File!.ResultId == result.Id),
                db.AuditResultDuplicates.Count(duplicate => duplicate.File!.ResultId == result.Id)))
            .Take(10).ToListAsync(cancellationToken);

        return new AuditResultsDashboard(collections, activeCollections, files, filesProcessed, items, itemsProcessed,
            predictedPages, duplicates, failedCollections, recent);
    }

    public async Task<IReadOnlyList<AuditResultFileRow>?> GetAuditResultFilesAsync(
        int resultId, IReadOnlyCollection<int> visibleUserIds, CancellationToken cancellationToken)
    {
        var resultExists = await db.AuditResults.AsNoTracking().AnyAsync(result => result.Id == resultId
            && result.DeletedAt == null && visibleUserIds.Contains(result.UserId), cancellationToken);
        if (!resultExists) return null;
        var files = await db.AuditResultFiles.AsNoTracking().Where(file => file.ResultId == resultId)
            .OrderBy(file => file.FileName).Select(file => new AuditResultFileRow(
                file.Id, file.FileName, file.Pages, file.SizeBytes,
                db.AuditResultPages.Count(page => page.ResultFileId == file.Id && !page.Failed),
                db.AuditResultPages.Count(page => page.ResultFileId == file.Id),
                db.AuditResultDuplicates.Count(duplicate => duplicate.ResultFileId == file.Id)))
            .ToListAsync(cancellationToken);
        return files;
    }

    public async Task<IReadOnlyList<AuditResultPageRow>?> GetAuditResultPagesAsync(
        int resultId, int fileId, IReadOnlyCollection<int> visibleUserIds, CancellationToken cancellationToken)
    {
        var fileIsAccessible = await db.AuditResultFiles.AsNoTracking().AnyAsync(file => file.Id == fileId && file.ResultId == resultId
            && db.AuditResults.Any(result => result.Id == file.ResultId && result.DeletedAt == null && visibleUserIds.Contains(result.UserId)), cancellationToken);
        if (!fileIsAccessible) return null;
        return await db.AuditResultPages.AsNoTracking().Where(page => page.ResultFileId == fileId && !page.Failed)
            .OrderBy(page => page.Page)
            .Select(page => new AuditResultPageRow(page.Page, page.Rotation, page.RotationConfidence,
                page.Inclination, page.InclinationConfidence, page.Crop, page.CropConfidence,
                page.Legibility, page.LegibilityConfidence, page.Blank, page.BlankConfidence,
                page.InferenceTime)).ToListAsync(cancellationToken);
    }
}
