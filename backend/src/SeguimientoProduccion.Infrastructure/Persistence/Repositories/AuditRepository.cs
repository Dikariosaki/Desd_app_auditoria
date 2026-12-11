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

    public async Task<bool> LinkAuditFileAsync(int fileId, string recordId, int userId, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return false;
        var sql = $$"""
            INSERT dbo.production_file_link (result_file_id, record_id, es_manual, linked_by_user_id)
            SELECT f.id, p.id, 1, @userId
            FROM dbo.result_file f
            JOIN dbo.[result] r ON r.empresa_id = f.empresa_id AND r.id = f.result_id AND r.deleted_at IS NULL
            JOIN dbo.production_record p ON p.empresa_id = f.empresa_id AND p.codigo = @recordId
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
            new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = recordId },
            new SqlParameter("@userId", SqlDbType.Int) { Value = userId }
        ], cancellationToken);
        return affected == 1;
    }

    public async Task<bool> ApproveDpiOverrideAsync(int fileId, string recordId, int userId, string reason,
        DateTimeOffset approvedAt, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return false;
        if (!db.Database.IsRelational())
            return await SetDpiOverrideInMemoryAsync(fileId, recordId, userId, approvedAt, reason, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var recordExists = await db.Entries.AnyAsync(record => record.Id == recordId, cancellationToken);
        var file = await db.AuditResultFiles.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == fileId, cancellationToken);
        if (!recordExists || file is null) return false;
        var isLinked = await db.Database.SqlQueryRaw<int>($"""
            SELECT COUNT(*) AS Value
            FROM dbo.result_file f
            {AuditFileKeys.Sql}
            LEFT JOIN dbo.production_file_link link ON link.result_file_id = f.id
            LEFT JOIN dbo.production_record linked ON linked.id = link.record_id
            WHERE f.empresa_id = @empresaId AND f.id = @fileId AND
                (linked.codigo = @recordId OR
                 (link.result_file_id IS NULL AND f.result_id = @resultId
                  AND TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = @recordId COLLATE Latin1_General_100_CI_AS))
            """,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@fileId", SqlDbType.Int) { Value = fileId },
            new SqlParameter("@resultId", SqlDbType.Int) { Value = file.ResultId },
            new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = recordId })
            .SingleAsync(cancellationToken);
        if (isLinked == 0) return false;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.production_file_link SET dpi_ok_by = {userId}, dpi_ok_at = {approvedAt}, dpi_ok_motivo = {reason}
            WHERE result_file_id = {fileId}
            """, cancellationToken);
        // Archivo vinculado solo por nombre (sin fila en production_file_link): se crea el vínculo para guardar la aprobación.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.production_file_link (result_file_id, record_id, es_manual, linked_by_user_id, dpi_ok_by, dpi_ok_at, dpi_ok_motivo)
            SELECT {fileId}, p.id, 0, {userId}, {userId}, {approvedAt}, {reason}
            FROM dbo.production_record p
            WHERE p.empresa_id = {db.CurrentEmpresaId} AND p.codigo = {recordId}
              AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WHERE l.result_file_id = {fileId})
            """, cancellationToken);
        var username = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
            .Select(user => user.Username).SingleAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                event_source, result_id, result_file_id, empresa_id, box_code, production_record_id)
            SELECT {approvedAt.UtcDateTime}, {userId}, {username}, 'DPI_OVERRIDE_APPROVED', {recordId}, 200,
                'HTTP', f.result_id, f.id, {db.CurrentEmpresaId}, TRIM(b.codigo), {recordId}
            FROM dbo.result_file f
            JOIN dbo.production_record p ON p.empresa_id = f.empresa_id AND p.codigo = {recordId}
            JOIN dbo.production_box b ON b.id = p.box_id
            WHERE f.empresa_id = {db.CurrentEmpresaId} AND f.id = {fileId}
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> RevokeDpiOverrideAsync(int fileId, string recordId, int userId,
        DateTimeOffset revokedAt, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return false;
        if (!db.Database.IsRelational())
            return await SetDpiOverrideInMemoryAsync(fileId, recordId, null, null, null, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var username = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
            .Select(user => user.Username).SingleOrDefaultAsync(cancellationToken);
        var file = await db.AuditResultFiles.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == fileId, cancellationToken);
        if (username is null || file is null) return false;
        var isLinked = await db.Database.SqlQueryRaw<int>($"""
            SELECT COUNT(*) AS Value
            FROM dbo.result_file f
            {AuditFileKeys.Sql}
            LEFT JOIN dbo.production_file_link link ON link.result_file_id = f.id
            LEFT JOIN dbo.production_record linked ON linked.id = link.record_id
            WHERE f.empresa_id = @empresaId AND f.id = @fileId AND
                (linked.codigo = @recordId OR
                 (link.result_file_id IS NULL AND f.result_id = @resultId
                  AND TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = @recordId COLLATE Latin1_General_100_CI_AS))
            """,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@fileId", SqlDbType.Int) { Value = fileId },
            new SqlParameter("@resultId", SqlDbType.Int) { Value = file.ResultId },
            new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = recordId })
            .SingleAsync(cancellationToken);
        if (isLinked == 0) return false;
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.production_file_link SET dpi_ok_by = NULL, dpi_ok_at = NULL, dpi_ok_motivo = NULL
            WHERE result_file_id = {fileId} AND dpi_ok_by IS NOT NULL
            """, cancellationToken);
        if (updated == 0) return false;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                event_source, result_id, result_file_id, empresa_id, box_code, production_record_id)
            SELECT {revokedAt.UtcDateTime}, {userId}, {username}, 'DPI_OVERRIDE_REVOKED', {recordId}, 200,
                'HTTP', f.result_id, f.id, {db.CurrentEmpresaId}, TRIM(b.codigo), {recordId}
            FROM dbo.result_file f
            JOIN dbo.production_record p ON p.empresa_id = f.empresa_id AND p.codigo = {recordId}
            JOIN dbo.production_box b ON b.id = p.box_id
            WHERE f.empresa_id = {db.CurrentEmpresaId} AND f.id = {fileId}
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>Non-relational twin of the DPI override approve/revoke (no activity_event table there).</summary>
    private async Task<bool> SetDpiOverrideInMemoryAsync(int fileId, string recordId, int? userId,
        DateTimeOffset? at, string? reason, CancellationToken cancellationToken)
    {
        var record = await db.Entries.AsNoTracking().Include(entry => entry.Evidence)
            .SingleOrDefaultAsync(entry => entry.Id == recordId, cancellationToken);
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
            {{AuditFileKeys.Sql}}
            WHERE f.empresa_id = @empresaId AND (@owner IS NULL OR r.user_id = @owner)
              AND (@query IS NULL OR CHARINDEX(@query, f.filename) > 0 OR CHARINDEX(@query, r.collection_id) > 0)
              AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WHERE l.result_file_id = f.id)
              AND NOT EXISTS (
                  SELECT 1 FROM dbo.production_record p WHERE p.empresa_id = f.empresa_id
                    AND p.codigo COLLATE Latin1_General_100_CI_AS = TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS
              )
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
        var files = await db.AuditResultFiles.AsNoTracking().CountAsync(file => results.Any(result => result.Id == file.ResultId), cancellationToken);
        var items = await db.AuditResultFiles.AsNoTracking()
            .Where(file => results.Any(result => result.Id == file.ResultId))
            .SumAsync(file => (int?)file.Pages, cancellationToken) ?? 0;
        var latestStatuses = await db.AuditResultStatuses.AsNoTracking()
            .Where(status => results.Any(result => result.Id == status.ResultId))
            .GroupBy(status => status.ResultId)
            .Select(group => group.OrderByDescending(status => status.LastUpdated).ThenByDescending(status => status.Id).First())
            .ToListAsync(cancellationToken);
        var filesProcessed = latestStatuses.Sum(status => status.TotalFilesProcessed ?? 0);
        var itemsProcessed = latestStatuses.Sum(status => status.TotalItemsProcessed);
        var predictedPages = await db.AuditResultPredictions.AsNoTracking()
            .CountAsync(prediction => results.Any(result => result.Id == prediction.ResultId), cancellationToken);
        var duplicates = await db.AuditResultDuplicates.AsNoTracking()
            .CountAsync(duplicate => db.AuditResultItems.Any(item => item.Id == duplicate.ResultItemId
                && item.ResultId != null && results.Any(result => result.Id == item.ResultId)), cancellationToken);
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
                db.AuditResultPredictions.Count(prediction => prediction.ResultId == result.Id),
                db.AuditResultDuplicates.Count(duplicate => db.AuditResultItems.Any(item => item.Id == duplicate.ResultItemId && item.ResultId == result.Id))))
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
                db.AuditResultPredictions.Count(prediction => prediction.ResultFileId == file.Id),
                db.AuditResultItems.Count(item => item.ResultFileId == file.Id),
                db.AuditResultDuplicates.Count(duplicate => db.AuditResultItems.Any(item => item.Id == duplicate.ResultItemId && item.ResultFileId == file.Id))))
            .ToListAsync(cancellationToken);
        return files;
    }

    public async Task<IReadOnlyList<AuditResultPageRow>?> GetAuditResultPagesAsync(
        int resultId, int fileId, IReadOnlyCollection<int> visibleUserIds, CancellationToken cancellationToken)
    {
        var fileIsAccessible = await db.AuditResultFiles.AsNoTracking().AnyAsync(file => file.Id == fileId && file.ResultId == resultId
            && db.AuditResults.Any(result => result.Id == file.ResultId && result.DeletedAt == null && visibleUserIds.Contains(result.UserId)), cancellationToken);
        if (!fileIsAccessible) return null;
        return await db.AuditResultPredictions.AsNoTracking().Where(prediction => prediction.ResultFileId == fileId && prediction.ResultId == resultId)
            .OrderBy(prediction => prediction.Page)
            .Select(prediction => new AuditResultPageRow(prediction.Page, prediction.Rotation, prediction.RotationConfidence,
                prediction.Inclination, prediction.InclinationConfidence, prediction.Crop, prediction.CropConfidence,
                prediction.Legibility, prediction.LegibilityConfidence, prediction.Blank, prediction.BlankConfidence,
                prediction.InferenceTime)).ToListAsync(cancellationToken);
    }
}
