using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class EntryRepository(ProductionDbContext db) : IEntryRepository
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
            entries = entries.Where(entry => entry.Id.Contains(term) || entry.Box!.PysBox.Contains(term) || entry.Box!.Code.Contains(term)
                || entry.SeriesOrSubseries.Contains(term) || entry.StorageUnit.Contains(term) || entry.Type.Contains(term)
                || entry.Number.Contains(term) || entry.Observations.Contains(term) || entry.Additional.Contains(term)
                || entry.LeaderName.Contains(term));
        }
        if (fromUtc is not null) entries = entries.Where(entry => entry.ReceptionDate != null && entry.ReceptionDate >= DateOnly.FromDateTime(fromUtc.Value.UtcDateTime));
        if (toUtc is not null) entries = entries.Where(entry => entry.ReceptionDate != null && entry.ReceptionDate < DateOnly.FromDateTime(toUtc.Value.UtcDateTime));
        return entries;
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

    public async Task<ProductionHistory?> GetProductionHistoryAsync(string id, CancellationToken cancellationToken)
    {
        var entry = await db.Entries.AsNoTracking().Include(row => row.Import).SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (entry is null) return null;
        var fileName = await db.Imports.Where(batch => batch.Id == entry.ImportBatchId)
            .Select(batch => batch.FileName).SingleOrDefaultAsync(cancellationToken);
        var assignments = await db.Events.AsNoTracking().Where(item => item.RecordId == entry.RecordId && item.TargetUserId != null
                && item.Action == null)
            .OrderBy(item => item.Id).ToListAsync(cancellationToken);
        // production_event no guarda el responsable anterior: se deduce de la asignación previa de la misma lista.
        var changes = assignments.Select((item, index) => new ProductionAssignmentChange
        {
            Id = item.Id, EmpresaId = item.EmpresaId, ProductionRecordId = entry.Id, ChangedByUserId = item.UserId,
            PreviousAssignedUserId = index == 0 ? null : assignments[index - 1].TargetUserId,
            PreviousAssignedAt = index == 0 ? null : assignments[index - 1].At,
            NewAssignedUserId = item.TargetUserId!.Value, ChangedAtUtc = item.At, Observation = item.Text
        }).ToList();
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

    public async Task<IReadOnlyList<ProductionNote>> GetNotesAsync(
        string id, IReadOnlyCollection<int> visibleUserIds, bool allCreators, CancellationToken cancellationToken)
    {
        var recordId = await db.Entries.AsNoTracking().Where(entry => entry.Id == id).Select(entry => (long?)entry.RecordId)
            .SingleOrDefaultAsync(cancellationToken);
        var notes = db.Events.AsNoTracking().Where(item => item.TargetUserId == null && item.Action == null
            && (recordId != null ? item.RecordId == recordId : item.RecordId == null && item.Code == id));
        if (!allCreators)
        {
            var recordIsVisible = await db.Entries.AsNoTracking().AnyAsync(entry => entry.Id == id
                && entry.AssignedUserId != null && visibleUserIds.Contains(entry.AssignedUserId.Value), cancellationToken);
            if (!recordIsVisible) notes = notes.Where(item => visibleUserIds.Contains(item.UserId));
        }
        var events = await notes.OrderByDescending(item => item.At).ToListAsync(cancellationToken);
        return events.Select(item => ProductionEvents.ToNote(item, id)).ToArray();
    }

    public async Task SaveNoteAsync(ProductionNote note, CancellationToken cancellationToken)
    {
        var recordId = await db.Entries.AsNoTracking().Where(entry => entry.Id == note.ReferenceId)
            .Select(entry => (long?)entry.RecordId).SingleOrDefaultAsync(cancellationToken);
        var item = ProductionEvents.Note(note, recordId);
        db.Events.Add(item);
        await db.SaveChangesAsync(cancellationToken);
        note.Id = item.Id;
    }
}
