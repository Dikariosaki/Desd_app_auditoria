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
    public async Task<IReadOnlySet<string>> FindExistingEntryIdsAsync(IEnumerable<string> ids, CancellationToken cancellationToken)
    {
        var candidates = ids.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in candidates.Chunk(1_500))
            result.UnionWith(await db.Entries.AsNoTracking().Where(entry => chunk.Contains(entry.Id))
                .Select(entry => entry.Id).ToListAsync(cancellationToken));
        return result;
    }

    public async Task<IReadOnlyList<ProductionEntry>> FindEntriesAsync(IEnumerable<string> ids, CancellationToken cancellationToken)
    {
        var candidates = ids.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var result = new List<ProductionEntry>();
        foreach (var chunk in candidates.Chunk(1_500))
            result.AddRange(await db.Entries.AsNoTracking().Where(entry => chunk.Contains(entry.Id)).ToListAsync(cancellationToken));
        return result;
    }

    public Task<ProductionEntry?> FindEntryAsync(string id, CancellationToken cancellationToken) =>
        db.Entries.AsNoTracking().Include(entry => entry.Evidence).SingleOrDefaultAsync(entry => entry.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ProductionEntry>> SearchEntriesAsync(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, int take,
        CancellationToken cancellationToken)
    {
        return await FilterEntries(query, selectedUserId, visibleUserIds, allUsers, includeUnassigned, fromUtc, toUtc)
            .Include(entry => entry.Evidence).OrderBy(entry => entry.Id).Take(take).ToListAsync(cancellationToken);
    }

    private IQueryable<ProductionEntry> FilterEntries(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc)
    {
        var entries = db.Entries.AsNoTracking().AsQueryable();
        if (allUsers)
        {
            if (selectedUserId is int selected) entries = entries.Where(entry => entry.AssignedUserId == selected);
        }
        else
        {
            entries = entries.Where(entry => entry.AssignedUserId != null && visibleUserIds.Contains(entry.AssignedUserId.Value));
            if (selectedUserId is int selected) entries = entries.Where(entry => entry.AssignedUserId == selected);
        }
        if (includeUnassigned && selectedUserId is null) entries = entries.Union(db.Entries.AsNoTracking().Where(entry => entry.AssignedUserId == null));
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            entries = entries.Where(entry => entry.Id.Contains(term) || entry.PysBox.Contains(term) || entry.ProcessingBox.Contains(term)
                || entry.SeriesOrSubseries.Contains(term) || entry.StorageUnit.Contains(term) || entry.Type.Contains(term)
                || entry.Number.Contains(term) || entry.Observations.Contains(term) || entry.Additional.Contains(term)
                || entry.LeaderName.Contains(term));
        }
        if (fromUtc is not null) entries = entries.Where(entry => entry.ReceptionDate != null && entry.ReceptionDate >= DateOnly.FromDateTime(fromUtc.Value.UtcDateTime));
        if (toUtc is not null) entries = entries.Where(entry => entry.ReceptionDate != null && entry.ReceptionDate < DateOnly.FromDateTime(toUtc.Value.UtcDateTime));
        return entries;
    }

    public async Task<string> SaveReviewAsync(string id, int userId, bool complete, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var entry = await db.Entries.SingleOrDefaultAsync(row => row.Id == id && row.AssignedUserId == userId,
            cancellationToken);
        if (entry is null) return "unavailable";
        var minDpi = await GetCurrentMinDpiAsync(cancellationToken);
        var qualityFiles = await GetQualityFilesForEntryAsync(entry, cancellationToken);
        var qualityValidation = new QualityValidationService();
        var validations = qualityFiles.Select(file => qualityValidation.ValidateFile(ToAuditResultFile(file), minDpi)).ToArray();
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
            var shouldAudit = !complete || await db.Entries.CountAsync(row => row.ProcessingBox.Trim() == boxCode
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

    public async Task<ProductionHistory?> GetProductionHistoryAsync(string id, CancellationToken cancellationToken)
    {
        var entry = await db.Entries.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (entry is null) return null;
        var fileName = await db.Imports.Where(batch => batch.Id == entry.ImportBatchId)
            .Select(batch => batch.FileName).SingleOrDefaultAsync(cancellationToken);
        var changes = await db.AssignmentChanges.AsNoTracking().Where(change => change.ProductionRecordId == entry.Id)
            .OrderBy(change => change.Id).ToListAsync(cancellationToken);
        var events = new List<ProductionHistoryEvent>
        {
            new("imported", entry.ImportedAt, entry.ImportedByUserId, FileName: fileName, ImportBatchId: entry.ImportBatchId)
        };
        var first = changes.FirstOrDefault();
        var legacyUserId = first is null ? entry.AssignedUserId : first.PreviousAssignedUserId;
        if (legacyUserId is not null)
            events.Add(new("historical-assignment", first is null ? entry.AssignedAt : first.PreviousAssignedAt, null,
                AssignedUserId: legacyUserId));
        events.AddRange(changes.Select(change => new ProductionHistoryEvent(
            change.PreviousAssignedUserId is null ? "assigned" : "reassigned", change.ChangedAtUtc,
            change.ChangedByUserId, change.PreviousAssignedUserId, change.NewAssignedUserId,
            Observation: change.Observation)));
        if (entry.WorkStartedAt is not null)
            events.Add(new("review-started", entry.WorkStartedAt, entry.AssignedUserId));
        if (entry.WorkCompletedAt is not null)
            events.Add(new("review-completed", entry.WorkCompletedAt, entry.WorkCompletedByUserId));

        var ids = events.SelectMany(item => new[] { item.ActorId, item.PreviousUserId, item.AssignedUserId })
            .OfType<int>().Distinct().ToArray();
        var usernames = await db.Users.IgnoreQueryFilters().Where(user => ids.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.Username, cancellationToken);
        return new ProductionHistory(events, usernames);
    }

    public async Task<IReadOnlyList<ProductionEntry>> GetDashboardEntriesAsync(
        IReadOnlyCollection<int> visibleUserIds, bool allUsers, int? selectedUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        var entries = db.Entries.AsNoTracking().Include(entry => entry.Evidence).AsQueryable();
        if (!allUsers)
            entries = entries.Where(entry => entry.AssignedUserId != null && visibleUserIds.Contains(entry.AssignedUserId.Value)
                || entry.Evidence != null && visibleUserIds.Contains(entry.Evidence.UserId));
        if (selectedUserId is int userId)
            entries = entries.Where(entry => entry.AssignedUserId == userId || entry.Evidence != null && entry.Evidence.UserId == userId);
        if (fromUtc is not null) entries = entries.Where(entry => entry.Evidence != null && entry.Evidence.RecordedAt >= fromUtc);
        if (toUtc is not null) entries = entries.Where(entry => entry.Evidence != null && entry.Evidence.RecordedAt < toUtc);
        return await entries.ToListAsync(cancellationToken);
    }
}
