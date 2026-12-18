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
        var sql = InventorySql.FilesCte + """

            SELECT record_pk AS [Key], id AS Id, ProcessingBoxKey AS Box, FileName, collection_id AS Collection,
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
                       ORDER BY CASE State WHEN N'in-progress' THEN 0 WHEN N'pending' THEN 1 ELSE 2 END, Box, Id, [Key]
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
            TotalImages = metrics.TotalImages
        };
    }

    // Al llegar el primer expediente, la asignación se consulta en los expedientes de la caja.
    private IQueryable<ProductionBox> AssignedEmptyBoxes(int userId, DateTimeOffset? fromUtc, DateTimeOffset? toUtc) =>
        db.EmptyBoxes().AsNoTracking().Where(box => box.AssignedUserId == userId
            && (fromUtc == null || box.AssignedAt >= fromUtc)
            && (toUtc == null || box.AssignedAt < toUtc));

    public async Task<QualityWorkMetrics> GetQualityWorkMetricsAsync(int userId, DateOnly? from, DateOnly? to,
        CancellationToken cancellationToken)
    {
        var (fromUtc, toUtc) = ProductionService.DateRange(from, to);
        var metrics = await GetRecordMetricsAsync(userId, from, to, cancellationToken);
        var emptyCount = await AssignedEmptyBoxes(userId, fromUtc, toUtc).CountAsync(cancellationToken);
        return metrics with { AssignedBoxes = metrics.AssignedBoxes + emptyCount };
    }

    private async Task<QualityWorkMetrics> GetRecordMetricsAsync(int userId, DateOnly? from, DateOnly? to,
        CancellationToken cancellationToken)
    {
        DateTimeOffset? fromUtc = from is DateOnly start ? new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
        DateTimeOffset? toUtc = to is DateOnly end ? new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
        if (!db.Database.IsRelational())
        {
            var records = await coordinatorData.GetKpiRecordsAsync(null, null, null, null, false, cancellationToken);
            var own = records.Where(item => item.Record.AssignedUserId == userId || item.Record.WorkCompletedByUserId == userId).ToArray();
            var files = await coordinatorData.GetRecordFileLinksAsync(own.Select(item => (item.Record.RecordId, item.Code, item.ResultId)).ToArray(), cancellationToken);
            return ProductionKpis.BuildQualityWorkMetrics(records.Select(item => item.Record).ToArray(), files, userId, fromUtc, toUtc);
        }
        var metricsSql = $"""
            -- Para cajas abiertas sin anexos el último evento determina si el cierre sigue vigente.
            WITH History AS (
                SELECT b.id, ev.accion, ev.[at], ROW_NUMBER() OVER (PARTITION BY b.id ORDER BY ev.id DESC) AS rn
                FROM dbo.production_box b
                JOIN dbo.production_event ev ON ev.box_id = b.id AND ev.empresa_id = b.empresa_id
                WHERE b.empresa_id = @empresaId AND b.assigned_user_id = @userId AND ev.user_id = @userId
                  AND ev.record_id IS NULL AND ev.accion IN ('BOX_OPENED','BOX_STARTED','BOX_COMPLETED','BOX_REOPENED')
                  AND (b.assigned_at IS NULL OR ev.[at] >= b.assigned_at)
            )
            SELECT id, CASE WHEN accion = 'BOX_COMPLETED' THEN [at] END AS ClosedAt
            INTO #tracked_boxes FROM History WHERE rn = 1;

            SELECT p.empresa_id, p.id AS record_pk, p.codigo AS id, b.codigo AS processing_box, p.assigned_user_id, p.assigned_at,
                   CASE WHEN t.id IS NULL THEN p.work_completed_at ELSE t.ClosedAt END AS work_completed_at,
                   -- Las cargas cierran el expediente sin autor: cuenta el digitalizador asignado.
                   CASE WHEN t.id IS NULL THEN COALESCE(p.work_completed_by_user_id,
                            CASE WHEN p.work_completed_at IS NOT NULL THEN p.assigned_user_id END)
                        WHEN t.ClosedAt IS NOT NULL THEN @userId END AS work_completed_by_user_id, e.ResultId
            INTO #own_records
            FROM dbo.production_record p
            JOIN dbo.production_box b ON b.id = p.box_id
            LEFT JOIN #tracked_boxes t ON t.id = b.id AND p.assigned_user_id = @userId
            LEFT JOIN dbo.production_load_evidence e ON e.EmpresaId = p.empresa_id AND e.RecordId = p.id
            WHERE p.empresa_id = @empresaId
              AND (p.assigned_user_id = @userId OR p.work_completed_by_user_id = @userId);

            SELECT DISTINCT ResultId INTO #own_results FROM #own_records WHERE ResultId IS NOT NULL;

            -- La clave de archivo se calcula una sola vez por archivo (no por pareja registro-archivo).
            SELECT f.id AS FileId, f.result_id AS ResultId, TRY_CONVERT(bigint, f.pages) AS Pages,
                   TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS AS FileKey,
                   CASE WHEN EXISTS (SELECT 1 FROM dbo.production_file_link link
                       WHERE link.result_file_id = f.id) THEN 1 ELSE 0 END AS HasLink
            INTO #result_files
            FROM dbo.result_file_vigente f
            {AuditFileKeys.Sql}
            WHERE f.empresa_id = @empresaId AND f.result_id IN (SELECT ResultId FROM #own_results);

            SELECT record.id AS RecordId, record.assigned_user_id, record.assigned_at, record.work_completed_at,
                   record.work_completed_by_user_id, f.id AS FileId, TRY_CONVERT(bigint, f.pages) AS Pages
            INTO #own_files
            FROM #own_records record
            JOIN dbo.production_file_link link ON link.record_id = record.record_pk
            JOIN dbo.result_file_vigente f ON f.id = link.result_file_id
            WHERE {LinkedFileScope.Matches("f", "link", "record.processing_box")}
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
                  AND NOT EXISTS (SELECT 1 FROM #tracked_boxes t WHERE t.id = b.id)
                GROUP BY TRIM(b.codigo)
            ), LastBoxActor AS
            (
                SELECT TRIM(b.codigo) AS BoxCode, COALESCE(r.work_completed_by_user_id, r.assigned_user_id) AS work_completed_by_user_id,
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
                (SELECT COUNT(DISTINCT record_pk) FROM #own_records WHERE assigned_user_id = @userId AND assigned_at IS NOT NULL AND
                   (@fromDate IS NULL OR assigned_at >= @fromDate) AND (@toDate IS NULL OR assigned_at < @toDate)) AS AssignedFiles,
                (SELECT COUNT(*) FROM BoxCompletion box
                 JOIN LastBoxActor actor ON actor.BoxCode = box.BoxCode AND actor.Position = 1
                 WHERE box.PendingCount = 0 AND actor.work_completed_by_user_id = @userId
                   AND (@fromDate IS NULL OR box.CompletedAt >= @fromDate) AND (@toDate IS NULL OR box.CompletedAt < @toDate))
                + (SELECT COUNT(*) FROM #tracked_boxes WHERE ClosedAt IS NOT NULL
                   AND (@fromDate IS NULL OR ClosedAt >= @fromDate) AND (@toDate IS NULL OR ClosedAt < @toDate)) AS ProcessedBoxes,
                (SELECT COUNT(DISTINCT FileId) FROM #own_files WHERE work_completed_by_user_id = @userId
                   AND (@fromDate IS NULL OR work_completed_at >= @fromDate) AND (@toDate IS NULL OR work_completed_at < @toDate)) AS ProcessedFiles,
                (SELECT COALESCE(SUM(Pages), 0) FROM (SELECT FileId, MAX(Pages) AS Pages FROM #own_files
                   WHERE assigned_user_id = @userId AND assigned_at IS NOT NULL AND (@fromDate IS NULL OR assigned_at >= @fromDate)
                     AND (@toDate IS NULL OR assigned_at < @toDate) GROUP BY FileId) assigned) AS TotalImages;

            DROP TABLE #own_records, #own_results, #result_files, #own_files, #tracked_boxes;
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
        var results = new List<QualityBoxSummary>();
        var timelines = await BoxLoadTracking.ReadAsync(db, userId, cancellationToken);
        if (timelines.Count > 0 || state is "all" or "pending" or "empty")
        {
            var empty = await AssignedEmptyBoxes(userId, fromUtc, toUtc)
                .Where(box => query == null || box.Code.Contains(query) || box.PysBox.Contains(query))
                .OrderBy(box => box.Code)
                .Select(box => new { box.Id, box.Code, box.AssignedAt })
                .ToListAsync(cancellationToken);
            foreach (var box in empty)
            {
                var trace = timelines.GetValueOrDefault(box.Id);
                var status = trace?.State ?? "empty";
                if (state is not ("all" or "empty") && state != status &&
                    !(state == "pending" && status is "empty" or "open")) continue;
                results.Add(new(box.Code.Trim(), 0, 0, 0, box.AssignedAt, status,
                    trace?.Opened, trace?.Opened, trace?.Started, trace?.Completed, false, 0, 0, false, []));
            }
            if (state == "empty") return results;
        }
        var trackedIds = timelines.Keys.ToArray();
        var records = await db.Entries.AsNoTracking().Include(entry => entry.Evidence)
            .Where(entry => entry.AssignedUserId == userId && entry.Box!.Code != "")
            .Where(entry => query == null || entry.Box!.Code.Contains(query) || entry.Box.PysBox.Contains(query) || entry.Id.Contains(query))
            .Where(entry => trackedIds.Contains(entry.BoxId) || (entry.WorkCompletedAt != null
                ? (fromUtc == null || entry.WorkCompletedAt >= fromUtc) && (toUtc == null || entry.WorkCompletedAt < toUtc)
                : (fromUtc == null || entry.AssignedAt >= fromUtc) && (toUtc == null || entry.AssignedAt < toUtc)))
            .OrderBy(entry => entry.Box!.Code).ThenBy(entry => entry.Id).ToListAsync(cancellationToken);
        records.RemoveAll(entry =>
        {
            if (!timelines.TryGetValue(entry.BoxId, out var timeline)) return false;
            var date = timeline.Completed ?? entry.AssignedAt;
            return (fromUtc.HasValue && !(date >= fromUtc)) || (toUtc.HasValue && !(date < toUtc));
        });
        if (records.Count == 0) return results;
        // min_dpi and actor names are loaded once for the whole inbox instead of once per record.
        var minDpi = await qualityFileReader.GetCurrentMinDpiAsync(cancellationToken);
        var validationsById = (await BuildQualityValidationsAsync(records, minDpi, cancellationToken))
            .ToDictionary(validation => validation.Key);
        var groups = records.GroupBy(entry => entry.ProcessingBox.Trim(), StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var entries = group.ToArray();
            var validations = entries.Select(entry => validationsById.GetValueOrDefault(entry.RecordId))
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
            var trace = timelines.GetValueOrDefault(entries[0].BoxId);
            var boxState = trace?.State ?? (completed == entries.Length ? "completed" : started > 0 ? "in-progress"
                : entries.Any(entry => entry.WorkOpenedAt is not null) ? "open" : "pending");
            if (state != "all" && boxState != state) continue;
            results.Add(new(group.Key, entries.Length, fileIds.Count, pages,
                entries.Max(entry => entry.AssignedAt), boxState,
                trace?.Opened ?? entries.Min(entry => entry.WorkOpenedAt),
                entries.Max(entry => entry.WorkOpenedAt) ?? trace?.Opened,
                trace is null ? entries.Min(entry => entry.WorkStartedAt) : trace.Started,
                trace is not null ? trace.Completed : completed == entries.Length ? entries.Max(entry => entry.WorkCompletedAt) : null,
                invalid, lowDpi, overrides, !invalid && validations.All(validation => validation.CanClose),
                entries.Select(entry => entry.RecordId).ToArray()));
        }
        return results.OrderBy(box => box.State == "completed" ? 2 : box.State == "in-progress" ? 1 : 0)
            .ThenBy(box => box.BoxCode, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<QualityRecordValidation?> GetQualityValidationAsync(long recordKey, int? assignedUserId,
        CancellationToken cancellationToken)
    {
        var record = await db.Entries.Include(entry => entry.Evidence)
            .SingleOrDefaultAsync(entry => entry.RecordId == recordKey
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
            .Where(user => actorIds.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => user.DisplayName, cancellationToken);
        var validator = new QualityValidationService();
        var result = new List<QualityRecordValidation>(records.Count);
        // Archivos de todos los expedientes en una sola consulta (antes una o dos por expediente).
        var filesByRecord = await qualityFileReader.GetQualityFilesForEntriesAsync(records, cancellationToken);
        foreach (var record in records)
        {
            var files = filesByRecord.GetValueOrDefault(record.RecordId) ?? [];
            var validations = files.Select(file => (File: file, Validation: validator.ValidateFile(QualityFiles.ToAuditResultFile(file), minDpi)))
                .Select(item => new QualityFileValidationResponse(item.File.Id, item.File.ResultId,
                    item.File.FileName ?? "", item.File.Pages, item.Validation.NormalizedFormat, item.Validation.DetectedDpiX,
                    item.Validation.DetectedDpiY, item.Validation.RequiredMinDpi, item.Validation.HasInvalidFormat,
                    item.Validation.HasLowDpi, item.Validation.HasUnknownDpi, item.Validation.HasApprovedDpiOverride,
                    item.Validation.BlockingCode, item.File.SizeBytes, item.File.HasOcr, item.File.Compression)).ToArray();
            var hasInvalidFormat = validations.Any(file => file.HasInvalidFormat);
            var blockedByDpi = validations.Any(file => file.HasLowDpi && !file.HasApprovedDpiOverride);
            result.Add(new QualityRecordValidation(record.RecordId, record.Id, hasInvalidFormat,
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

    public async Task<string> RecordQualityOpenAsync(long recordKey, int userId, DateTimeOffset openedAt,
        CancellationToken cancellationToken)
    {
        var record = await db.Entries.SingleOrDefaultAsync(entry => entry.RecordId == recordKey
            && entry.AssignedUserId == userId, cancellationToken);
        if (record is null) return "unavailable";
        if (record.WorkOpenedAt is not null) return "unchanged";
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

        db.Events.Add(ProductionEvents.ForAction(ProductionEventActions.BoxOpened, userId, openedAt,
            recordId: record.RecordId, boxId: record.BoxId));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return "opened";
    }

    public async Task<string> RecordQualityBoxOpenAsync(string boxCode, int userId, DateTimeOffset openedAt,
        CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        // Serializar las aperturas de la misma caja, incluso cuando aún no hay filas con rowversion.
        var boxes = db.Database.IsSqlServer()
            ? db.Boxes.FromSqlInterpolated($"SELECT * FROM dbo.production_box WITH (UPDLOCK, HOLDLOCK) WHERE empresa_id = {db.CurrentEmpresaId} AND codigo = {boxCode}")
            : db.Boxes.AsQueryable();
        var box = await boxes.AsNoTracking().FirstOrDefaultAsync(b => b.Code.Trim() == boxCode.Trim(), cancellationToken);
        if (box is null) return "unavailable";
        var entries = await db.Entries.Where(entry => entry.AssignedUserId == userId
                && entry.Box!.Code.Trim() == boxCode.Trim())
            .OrderBy(entry => entry.Id).ToListAsync(cancellationToken);
        if (entries.Count == 0 && (box.AssignedUserId != userId ||
            await db.Entries.AnyAsync(entry => entry.BoxId == box.Id, cancellationToken))) return "unavailable";
        var firstOpen = await db.Events.Where(e => e.BoxId == box.Id && e.UserId == userId
                && e.Action == ProductionEventActions.BoxOpened && e.RecordId == null
                && (box.AssignedAt == null || e.At >= box.AssignedAt))
            .MinAsync(e => (DateTimeOffset?)e.At, cancellationToken);
        if (entries.Count == 0 ? firstOpen != null : entries.All(entry => entry.WorkOpenedAt is not null)) return "unchanged";
        foreach (var entry in entries.Where(entry => entry.WorkOpenedAt is null))
        {
            entry.WorkOpenedAt = firstOpen ?? openedAt;
            entry.WorkOpenedByUserId = userId;
        }
        if (firstOpen is null)
            db.Events.Add(ProductionEvents.ForAction(ProductionEventActions.BoxOpened, userId, openedAt,
                recordId: entries.FirstOrDefault()?.RecordId, boxId: box.Id));
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            return "conflict";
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
        var pendingInBox = complete ? await db.Entries.CountAsync(entry => entry.Box!.Code.Trim() == boxCode.Trim()
            && entry.WorkCompletedAt == null, cancellationToken) : 1;
        if (!complete || pendingInBox == 0)
        {
            db.Events.Add(ProductionEvents.ForAction(
                complete ? ProductionEventActions.BoxCompleted : ProductionEventActions.BoxStarted, userId, now,
                recordId: changed[0].RecordId, boxId: changed[0].BoxId));
            await db.SaveChangesAsync(cancellationToken);
        }
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return "saved";
    }

    public async Task<string> SaveReviewAsync(long recordKey, int userId, bool complete, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var entry = await db.Entries.SingleOrDefaultAsync(row => row.RecordId == recordKey && row.AssignedUserId == userId,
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
            if (shouldAudit)
            {
                db.Events.Add(ProductionEvents.ForAction(
                    complete ? ProductionEventActions.BoxCompleted : ProductionEventActions.BoxStarted, userId, now,
                    recordId: entry.RecordId, boxId: entry.BoxId));
                await db.SaveChangesAsync(cancellationToken);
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
