using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class QualityRepository(ProductionDbContext db) : IQualityRepository
{
    private readonly QualityFiles qualityFileReader = new(db);
    private readonly CoordinatorData coordinatorData = new(db);

    public async Task<QualityWorkPage> GetQualityWorkAsync(QualityWorkQuery query, int userId, CancellationToken cancellationToken)
    {
        await WorkStateSync.RunAsync(db, cancellationToken);
        var sql = InventorySql.FilesCte + """

            SELECT id AS Id, ProcessingBoxKey AS Box, FileName, collection_id AS Collection,
                   Pages, PendingPages, reception_date AS ReceptionDate, review.State
            INTO #quality_work
            FROM DashboardScope
            CROSS APPLY (VALUES (CASE WHEN work_completed_at IS NOT NULL THEN N'completed'
                WHEN work_started_at IS NOT NULL THEN N'in-progress' ELSE N'pending' END)) review(State)
            WHERE (@workState = N'all' OR review.State = @workState)
              AND ((work_completed_at IS NOT NULL
                    AND (@workFromDate IS NULL OR work_completed_at >= @workFromDate)
                    AND (@workToDate IS NULL OR work_completed_at < @workToDate))
                   OR (work_completed_at IS NULL
                    AND (@workFromDate IS NULL OR assigned_at >= @workFromDate)
                    AND (@workToDate IS NULL OR assigned_at < @workToDate)));

            SELECT (SELECT COUNT(*) AS Total, COUNT(DISTINCT NULLIF(Box, N'Sin caja')) AS Boxes,
                   COUNT(CASE WHEN State <> N'completed' THEN 1 END) AS Pending,
                   COUNT(CASE WHEN State = N'completed' THEN 1 END) AS Completed,
                   COALESCE(SUM(CONVERT(bigint, PendingPages)), 0) AS PendingPages,
                   COUNT(CASE WHEN PendingPages IS NULL THEN 1 END) AS UnknownPages,
                   JSON_QUERY(COALESCE((SELECT * FROM #quality_work
                       ORDER BY CASE State WHEN N'in-progress' THEN 0 WHEN N'pending' THEN 1 ELSE 2 END, Box, Id
                       OFFSET @pageOffset ROWS FETCH NEXT @pageSize ROWS ONLY
                       FOR JSON PATH, INCLUDE_NULL_VALUES), N'[]')) AS Items
            FROM #quality_work FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS [Value];

            DROP TABLE #quality_work, #inventory_evidence;
            """;
        var parameters = InventorySql.Parameters(db.CurrentEmpresaId, query.Query, userId, [userId], false, false, null, null,
            "assigned", "all", null, null, query.Collection, null, query.Page, query.PageSize);
        var rows = await db.Database.SqlQueryRaw<string>(sql, [..parameters,
            new SqlParameter("@workState", SqlDbType.NVarChar, 16) { Value = query.State },
            new SqlParameter("@workFromDate", SqlDbType.Date) { Value = query.From is DateOnly from ? from.ToDateTime(TimeOnly.MinValue) : DBNull.Value },
            new SqlParameter("@workToDate", SqlDbType.Date) { Value = query.To is DateOnly to ? to.AddDays(1).ToDateTime(TimeOnly.MinValue) : DBNull.Value }]).ToListAsync(cancellationToken);
        var page = JsonSerializer.Deserialize<QualityWorkPage>(string.Concat(rows))
            ?? throw new InvalidOperationException("No fue posible leer la bandeja de calidad.");
        var metrics = await GetQualityWorkMetricsAsync(userId, query.From, query.To, cancellationToken);
        return page with
        {
            AssignedBoxes = metrics.AssignedBoxes, AssignedFiles = metrics.AssignedFiles,
            ProcessedBoxes = metrics.ProcessedBoxes, ProcessedFiles = metrics.ProcessedFiles,
            ProcessedImages = metrics.ProcessedImages
        };
    }

    /// <summary>
    /// "Mi Trabajo" KPIs. Assigned boxes and expedientes (production records, i.e. what the boxes bring) are scoped to records assigned to <paramref name="userId"/>
    /// (always within the active empresa); processed images are summed once per file (DISTINCT FileId).
    /// </summary>
    public async Task<QualityWorkMetrics> GetQualityWorkMetricsAsync(int userId, DateOnly? from, DateOnly? to,
        CancellationToken cancellationToken)
    {
        DateTimeOffset? fromUtc = from is DateOnly start ? new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
        DateTimeOffset? toUtc = to is DateOnly end ? new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
        if (!db.Database.IsRelational())
        {
            var records = await coordinatorData.GetKpiRecordsAsync(null, null, null, null, false, cancellationToken);
            var own = records.Where(item => item.Record.AssignedUserId == userId || item.Record.WorkCompletedByUserId == userId).ToArray();
            var files = await coordinatorData.GetRecordFileLinksAsync(own.Select(item => (item.Record.RecordId, item.ResultId)).ToArray(), cancellationToken);
            return ProductionKpis.BuildQualityWorkMetrics(records.Select(item => item.Record).ToArray(), files, userId, fromUtc, toUtc);
        }
        var metricsSql = $"""
            SELECT p.empresa_id, p.id AS record_pk, p.codigo AS id, b.codigo AS processing_box, p.assigned_user_id, p.assigned_at,
                   p.work_completed_at, p.work_completed_by_user_id, e.ResultId
            INTO #own_records
            FROM dbo.production_record p
            JOIN dbo.production_box b ON b.id = p.box_id
            LEFT JOIN dbo.production_load_evidence e ON e.EmpresaId = p.empresa_id AND e.RecordId = p.codigo
            WHERE p.empresa_id = @empresaId
              AND (p.assigned_user_id = @userId OR p.work_completed_by_user_id = @userId);

            SELECT DISTINCT ResultId INTO #own_results FROM #own_records WHERE ResultId IS NOT NULL;

            -- La clave de archivo se calcula una sola vez por archivo (no por pareja registro-archivo).
            SELECT f.id AS FileId, f.result_id AS ResultId, TRY_CONVERT(bigint, f.pages) AS Pages,
                   TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS AS FileKey,
                   CASE WHEN EXISTS (SELECT 1 FROM dbo.production_file_link link
                       WHERE link.result_file_id = f.id) THEN 1 ELSE 0 END AS HasLink
            INTO #result_files
            FROM dbo.result_file f
            {AuditFileKeys.Sql}
            WHERE f.empresa_id = @empresaId AND f.result_id IN (SELECT ResultId FROM #own_results);

            SELECT record.id AS RecordId, record.assigned_user_id, record.assigned_at, record.work_completed_at,
                   record.work_completed_by_user_id, f.id AS FileId, TRY_CONVERT(bigint, f.pages) AS Pages
            INTO #own_files
            FROM #own_records record
            JOIN dbo.production_file_link link ON link.record_id = record.record_pk
            JOIN dbo.result_file f ON f.id = link.result_file_id
            UNION ALL
            SELECT record.id, record.assigned_user_id, record.assigned_at, record.work_completed_at,
                   record.work_completed_by_user_id, rf.FileId, rf.Pages
            FROM #own_records record
            JOIN #result_files rf ON rf.ResultId = record.ResultId
            WHERE rf.HasLink = 0 AND rf.FileKey = record.id COLLATE Latin1_General_100_CI_AS;

            WITH BoxCompletion AS
            (
                SELECT TRIM(b.codigo) AS BoxCode, COUNT(*) AS RecordCount,
                       SUM(CASE WHEN r.work_completed_at IS NULL THEN 1 ELSE 0 END) AS PendingCount,
                       MAX(r.work_completed_at) AS CompletedAt
                FROM dbo.production_record r
                JOIN dbo.production_box b ON b.id = r.box_id
                WHERE r.empresa_id = @empresaId AND TRIM(b.codigo) <> N''
                GROUP BY TRIM(b.codigo)
            ), LastBoxActor AS
            (
                SELECT TRIM(b.codigo) AS BoxCode, r.work_completed_by_user_id,
                       ROW_NUMBER() OVER (PARTITION BY TRIM(b.codigo)
                           ORDER BY r.work_completed_at DESC, r.id DESC) AS Position
                FROM dbo.production_record r
                JOIN dbo.production_box b ON b.id = r.box_id
                WHERE r.empresa_id = @empresaId AND r.work_completed_at IS NOT NULL AND TRIM(b.codigo) <> N''
            )
            SELECT
                (SELECT COUNT(DISTINCT NULLIF(TRIM(processing_box), N'')) FROM #own_records
                 WHERE assigned_user_id = @userId AND assigned_at IS NOT NULL AND
                   (@fromDate IS NULL OR assigned_at >= @fromDate) AND (@toDate IS NULL OR assigned_at < @toDate)) AS AssignedBoxes,
                (SELECT COUNT(DISTINCT id) FROM #own_records WHERE assigned_user_id = @userId AND assigned_at IS NOT NULL AND
                   (@fromDate IS NULL OR assigned_at >= @fromDate) AND (@toDate IS NULL OR assigned_at < @toDate)) AS AssignedFiles,
                (SELECT COUNT(*) FROM BoxCompletion box
                 JOIN LastBoxActor actor ON actor.BoxCode = box.BoxCode AND actor.Position = 1
                 WHERE box.PendingCount = 0 AND actor.work_completed_by_user_id = @userId
                   AND (@fromDate IS NULL OR box.CompletedAt >= @fromDate) AND (@toDate IS NULL OR box.CompletedAt < @toDate)) AS ProcessedBoxes,
                (SELECT COUNT(DISTINCT FileId) FROM #own_files WHERE work_completed_by_user_id = @userId
                   AND (@fromDate IS NULL OR work_completed_at >= @fromDate) AND (@toDate IS NULL OR work_completed_at < @toDate)) AS ProcessedFiles,
                (SELECT COALESCE(SUM(Pages), 0) FROM (SELECT FileId, MAX(Pages) AS Pages FROM #own_files
                   WHERE work_completed_by_user_id = @userId AND (@fromDate IS NULL OR work_completed_at >= @fromDate)
                     AND (@toDate IS NULL OR work_completed_at < @toDate) GROUP BY FileId) processed) AS ProcessedImages;

            DROP TABLE #own_records, #own_results, #result_files, #own_files;
            """;
        var rows = await db.Database.SqlQueryRaw<QualityWorkMetrics>(metricsSql,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@userId", SqlDbType.Int) { Value = userId },
            new SqlParameter("@fromDate", SqlDbType.Date) { Value = from is DateOnly fromDate ? fromDate.ToDateTime(TimeOnly.MinValue) : DBNull.Value },
            new SqlParameter("@toDate", SqlDbType.Date) { Value = to is DateOnly toDate ? toDate.AddDays(1).ToDateTime(TimeOnly.MinValue) : DBNull.Value })
            .ToListAsync(cancellationToken);
        return rows.Single();
    }

    public async Task<IReadOnlyList<QualityBoxSummary>> GetQualityBoxesAsync(int userId, string? query, string state,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        await WorkStateSync.RunAsync(db, cancellationToken);
        var records = await db.Entries.AsNoTracking().Include(entry => entry.Evidence)
            .Where(entry => entry.AssignedUserId == userId && entry.Box!.Code != "")
            .Where(entry => query == null || entry.Box!.Code.Contains(query) || entry.Id.Contains(query))
            .Where(entry => entry.WorkCompletedAt != null
                ? (fromUtc == null || entry.WorkCompletedAt >= fromUtc) && (toUtc == null || entry.WorkCompletedAt < toUtc)
                : (fromUtc == null || entry.AssignedAt >= fromUtc) && (toUtc == null || entry.AssignedAt < toUtc))
            .OrderBy(entry => entry.Box!.Code).ThenBy(entry => entry.Id).ToListAsync(cancellationToken);
        if (records.Count == 0) return [];
        // min_dpi and actor names are loaded once for the whole inbox instead of once per record.
        var minDpi = await qualityFileReader.GetCurrentMinDpiAsync(cancellationToken);
        var validationsById = (await BuildQualityValidationsAsync(records, minDpi, cancellationToken))
            .ToDictionary(validation => validation.RecordId, StringComparer.OrdinalIgnoreCase);
        var groups = records.GroupBy(entry => entry.ProcessingBox.Trim(), StringComparer.OrdinalIgnoreCase);
        var results = new List<QualityBoxSummary>();
        foreach (var group in groups)
        {
            var entries = group.ToArray();
            var validations = entries.Select(entry => validationsById.GetValueOrDefault(entry.Id))
                .OfType<QualityRecordValidation>().ToArray();
            if (validations.Length == 0) continue;
            var fileIds = new HashSet<int>();
            long pages = 0;
            foreach (var file in validations.SelectMany(validation => validation.Files))
                if (fileIds.Add(file.FileId) && file.Pages is int count) pages += count;
            var completed = entries.Count(entry => entry.WorkCompletedAt is not null);
            var started = entries.Count(entry => entry.WorkStartedAt is not null);
            var invalid = validations.Any(validation => validation.HasInvalidFormat);
            var lowDpi = validations.Sum(validation => validation.LowDpiCount);
            var overrides = validations.Sum(validation => validation.ApprovedDpiOverridesCount);
            var boxState = completed == entries.Length ? "completed" : started > 0 ? "in-progress"
                : entries.Any(entry => entry.WorkOpenedAt is not null) ? "open" : "pending";
            if (state != "all" && boxState != state) continue;
            results.Add(new(group.Key, entries.Length, fileIds.Count, pages,
                entries.Max(entry => entry.AssignedAt), boxState,
                entries.Where(entry => entry.WorkOpenedAt is not null).Min(entry => entry.WorkOpenedAt),
                entries.Where(entry => entry.WorkOpenedAt is not null).Max(entry => entry.WorkOpenedAt),
                entries.Where(entry => entry.WorkStartedAt is not null).Min(entry => entry.WorkStartedAt),
                entries.Where(entry => entry.WorkCompletedAt is not null).Max(entry => entry.WorkCompletedAt),
                invalid, lowDpi, overrides, !invalid && validations.All(validation => validation.CanClose),
                entries.Select(entry => entry.Id).ToArray()));
        }
        return results.OrderBy(box => box.State == "completed" ? 2 : box.State == "in-progress" ? 1 : 0)
            .ThenBy(box => box.BoxCode, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<QualityRecordValidation?> GetQualityValidationAsync(string recordId, int? assignedUserId,
        CancellationToken cancellationToken)
    {
        var record = await db.Entries.Include(entry => entry.Evidence)
            .SingleOrDefaultAsync(entry => entry.Id == recordId
                && (assignedUserId == null || entry.AssignedUserId == assignedUserId), cancellationToken);
        if (record is null) return null;
        var minDpi = await qualityFileReader.GetCurrentMinDpiAsync(cancellationToken);
        return (await BuildQualityValidationsAsync([record], minDpi, cancellationToken)).Single();
    }

    /// <summary>Validates several records with a single min_dpi value and a single username lookup.</summary>
    private async Task<IReadOnlyList<QualityRecordValidation>> BuildQualityValidationsAsync(
        IReadOnlyList<ProductionEntry> records, int? minDpi, CancellationToken cancellationToken)
    {
        var actorIds = records.SelectMany(record => new[] { record.WorkOpenedByUserId, record.AssignedUserId, record.WorkCompletedByUserId })
            .Where(id => id is not null).Select(id => id!.Value).Distinct().ToArray();
        var usernames = actorIds.Length == 0 ? new Dictionary<int, string>() : await db.Users.IgnoreQueryFilters()
            .Where(user => actorIds.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => user.Username, cancellationToken);
        var validator = new QualityValidationService();
        var result = new List<QualityRecordValidation>(records.Count);
        foreach (var record in records)
        {
            var files = await qualityFileReader.GetQualityFilesForEntryAsync(record, cancellationToken);
            var validations = files.Select(file => (File: file, Validation: validator.ValidateFile(QualityFiles.ToAuditResultFile(file), minDpi)))
                .Select(item => new QualityFileValidationResponse(item.File.Id, item.File.ResultId,
                    item.File.FileName ?? "", item.File.Pages, item.Validation.NormalizedFormat, item.Validation.DetectedDpiX,
                    item.Validation.DetectedDpiY, item.Validation.RequiredMinDpi, item.Validation.HasInvalidFormat,
                    item.Validation.HasLowDpi, item.Validation.HasUnknownDpi, item.Validation.HasApprovedDpiOverride,
                    item.Validation.BlockingCode, item.File.SizeBytes, item.File.HasOcr, item.File.Compression)).ToArray();
            var hasInvalidFormat = validations.Any(file => file.HasInvalidFormat);
            var blockedByDpi = validations.Any(file => file.HasLowDpi && !file.HasApprovedDpiOverride);
            result.Add(new QualityRecordValidation(record.Id, hasInvalidFormat,
                validations.Count(file => file.HasLowDpi), validations.Count(file => file.HasUnknownDpi),
                validations.Count(file => file.HasApprovedDpiOverride), !hasInvalidFormat,
                !hasInvalidFormat && !blockedByDpi, validations,
                new QualityRecordTracking(record.WorkOpenedAt, record.WorkOpenedByUserId,
                    record.WorkOpenedByUserId is int openedBy ? usernames.GetValueOrDefault(openedBy) : null,
                    record.WorkStartedAt, record.AssignedUserId,
                    record.AssignedUserId is int startedBy ? usernames.GetValueOrDefault(startedBy) : null,
                    record.WorkCompletedAt, record.WorkCompletedByUserId,
                    record.WorkCompletedByUserId is int completedBy ? usernames.GetValueOrDefault(completedBy) : null)));
        }
        return result;
    }

    public async Task<string> RecordQualityOpenAsync(string recordId, int userId, DateTimeOffset openedAt,
        CancellationToken cancellationToken)
    {
        var record = await db.Entries.SingleOrDefaultAsync(entry => entry.Id == recordId
            && entry.AssignedUserId == userId, cancellationToken);
        if (record is null) return "unavailable";
        if (record.WorkOpenedAt is not null) return "unchanged";
        var boxCode = record.ProcessingBox.Trim();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        record.WorkOpenedAt = openedAt;
        record.WorkOpenedByUserId = userId;
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            await db.Entry(record).ReloadAsync(cancellationToken);
            return record.WorkOpenedAt is not null ? "unchanged" : "conflict";
        }

        if (db.Database.IsRelational())
        {
            var username = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
                .Select(user => user.Username).SingleAsync(cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                    event_source, empresa_id, box_code, production_record_id)
                VALUES ({openedAt.UtcDateTime}, {userId}, {username}, 'BOX_OPENED', {recordId}, 200,
                    'HTTP', {db.CurrentEmpresaId}, {boxCode}, {recordId})
                """, cancellationToken);
        }
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return "opened";
    }

    public async Task<string> RecordQualityBoxOpenAsync(string boxCode, int userId, DateTimeOffset openedAt,
        CancellationToken cancellationToken)
    {
        var entries = await db.Entries.Where(entry => entry.AssignedUserId == userId
                && entry.Box!.Code.Trim() == boxCode.Trim())
            .OrderBy(entry => entry.Id).ToListAsync(cancellationToken);
        if (entries.Count == 0) return "unavailable";
        if (entries.All(entry => entry.WorkOpenedAt is not null)) return "unchanged";
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        foreach (var entry in entries.Where(entry => entry.WorkOpenedAt is null))
        {
            entry.WorkOpenedAt = openedAt;
            entry.WorkOpenedByUserId = userId;
        }
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            return "conflict";
        }
        if (db.Database.IsRelational())
        {
            var username = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
                .Select(user => user.Username).SingleAsync(cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                    event_source, empresa_id, box_code, production_record_id)
                VALUES ({openedAt.UtcDateTime}, {userId}, {username}, 'BOX_OPENED', {boxCode}, 200,
                    'HTTP', {db.CurrentEmpresaId}, {boxCode}, {entries[0].Id})
                """, cancellationToken);
        }
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return "opened";
    }

    public async Task<string> SaveQualityBoxReviewAsync(string boxCode, int userId, bool complete, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var entries = await db.Entries.Where(entry => entry.AssignedUserId == userId
                && entry.Box!.Code.Trim() == boxCode.Trim())
            .OrderBy(entry => entry.Id).ToListAsync(cancellationToken);
        if (entries.Count == 0) return "unavailable";
        var validations = await BuildQualityValidationsAsync(entries, await qualityFileReader.GetCurrentMinDpiAsync(cancellationToken),
            cancellationToken);
        if (validations.Any(validation => validation.HasInvalidFormat)) return "invalid-format";
        if (complete && validations.Any(validation => !validation.CanClose)) return "low-dpi";
        if (complete && entries.Any(entry => entry.WorkStartedAt is null && entry.WorkCompletedAt is null)) return "not-started";
        if (!complete && entries.All(entry => entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null)) return "unchanged";

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var changed = new List<ProductionEntry>();
        foreach (var entry in entries)
        {
            if (complete && entry.WorkCompletedAt is not null || !complete && entry.WorkStartedAt is not null) continue;
            if (complete)
            {
                entry.WorkCompletedAt = now < entry.WorkStartedAt ? entry.WorkStartedAt : now;
                entry.WorkCompletedByUserId = userId;
            }
            else entry.WorkStartedAt = now;
            changed.Add(entry);
        }
        if (changed.Count == 0) return "unchanged";
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            foreach (var entry in changed) await db.Entry(entry).ReloadAsync(cancellationToken);
            return "conflict";
        }
        var action = complete ? "BOX_COMPLETED" : "BOX_STARTED";
        var actorRecordId = changed[0].Id;
        var pendingInBox = complete ? await db.Entries.CountAsync(entry => entry.Box!.Code.Trim() == boxCode.Trim()
            && entry.WorkCompletedAt == null, cancellationToken) : 1;
        if ((!complete || pendingInBox == 0) && db.Database.IsRelational())
        {
            var username = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
                .Select(user => user.Username).SingleAsync(cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                    event_source, empresa_id, box_code, production_record_id)
                VALUES ({now.UtcDateTime}, {userId}, {username}, {action}, {boxCode}, 200,
                    'HTTP', {db.CurrentEmpresaId}, {boxCode}, {actorRecordId})
                """, cancellationToken);
        }
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return "saved";
    }

    public async Task<string> SaveReviewAsync(string id, int userId, bool complete, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var entry = await db.Entries.SingleOrDefaultAsync(row => row.Id == id && row.AssignedUserId == userId,
            cancellationToken);
        if (entry is null) return "unavailable";
        var minDpi = await qualityFileReader.GetCurrentMinDpiAsync(cancellationToken);
        var qualityFiles = await qualityFileReader.GetQualityFilesForEntryAsync(entry, cancellationToken);
        var qualityValidation = new QualityValidationService();
        var validations = qualityFiles.Select(file => qualityValidation.ValidateFile(QualityFiles.ToAuditResultFile(file), minDpi)).ToArray();
        if (validations.Any(validation => validation.HasInvalidFormat)) return "invalid-format";
        if (complete && validations.Any(validation => validation.HasLowDpi && !validation.HasApprovedDpiOverride)) return "low-dpi";
        if (complete)
        {
            if (entry.WorkCompletedAt is not null) return "unchanged";
            if (entry.WorkStartedAt is not DateTimeOffset startedAt) return "not-started";
            entry.WorkCompletedAt = now < startedAt ? startedAt : now;
            entry.WorkCompletedByUserId = userId;
        }
        else
        {
            if (entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null) return "unchanged";
            entry.WorkStartedAt = now;
        }

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            var boxCode = entry.ProcessingBox.Trim();
            var shouldAudit = !complete || await db.Entries.CountAsync(row => row.Box!.Code.Trim() == boxCode
                && row.WorkCompletedAt == null, cancellationToken) == 0;
            if (shouldAudit && db.Database.IsRelational())
            {
                var username = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
                    .Select(user => user.Username).SingleAsync(cancellationToken);
                var action = complete ? "BOX_COMPLETED" : "BOX_STARTED";
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                        event_source, empresa_id, box_code, production_record_id)
                    VALUES ({now.UtcDateTime}, {userId}, {username}, {action}, {boxCode}, 200,
                        'HTTP', {db.CurrentEmpresaId}, {boxCode}, {entry.Id})
                    """, cancellationToken);
            }
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return "saved";
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            await db.Entry(entry).ReloadAsync(cancellationToken);
            var persisted = db.Entry(entry).State != EntityState.Detached && entry.AssignedUserId == userId
                && (complete ? entry.WorkCompletedAt is not null : entry.WorkStartedAt is not null);
            return persisted ? "unchanged" : "conflict";
        }
    }
}
