using Microsoft.EntityFrameworkCore;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class EfProductionRepository(ProductionDbContext db) : IProductionRepository
{
    public Task<AppUser?> FindUserByUsernameAsync(string username, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(user => user.Username == username, cancellationToken);

    public Task<AppUser?> FindUserByIdAsync(int id, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(user => user.Id == id, cancellationToken);

    public async Task<IReadOnlyList<AppUser>> GetUsersAsync(CancellationToken cancellationToken) =>
        await db.Users.AsNoTracking().OrderBy(user => user.Username).ToListAsync(cancellationToken);

    public async Task<IReadOnlySet<int>> GetManagedUserIdsAsync(int managerId, CancellationToken cancellationToken) =>
        (await db.ManagerUsers.AsNoTracking().Where(link => link.ManagerId == managerId)
            .Select(link => link.UserId).ToListAsync(cancellationToken)).ToHashSet();

    public async Task SaveManagerUserLinkAsync(int managerId, int userId, bool add, CancellationToken cancellationToken)
    {
        var link = await db.ManagerUsers.SingleOrDefaultAsync(item => item.ManagerId == managerId && item.UserId == userId, cancellationToken);
        if (add && link is null) db.ManagerUsers.Add(new ManagerUser { ManagerId = managerId, UserId = userId });
        else if (!add && link is not null) db.ManagerUsers.Remove(link);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveUserAsync(AppUser user, CancellationToken cancellationToken)
    {
        if (user.Id == 0)
        {
            user.CreatedAt = DateTime.UtcNow;
            user.UpdatedAt = user.CreatedAt;
            db.Users.Add(user);
        }
        else
        {
            var existing = await db.Users.SingleOrDefaultAsync(item => item.Id == user.Id, cancellationToken)
                ?? throw new InvalidOperationException("La cuenta no existe.");
            existing.Username = user.Username;
            existing.PasswordHash = user.PasswordHash;
            existing.Role = user.Role;
            existing.IsAdmin = user.IsAdmin;
            existing.IsActive = user.IsActive;
            existing.UpdatedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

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
        db.Entries.AsNoTracking().SingleOrDefaultAsync(entry => entry.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ProductionEntry>> SearchEntriesAsync(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, int take,
        CancellationToken cancellationToken)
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
        return await entries.OrderBy(entry => entry.Id).Take(take).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProductionNote>> GetNotesAsync(
        string id, IReadOnlyCollection<int> visibleUserIds, bool allCreators, CancellationToken cancellationToken)
    {
        var notes = db.Notes.AsNoTracking().Where(note => note.ReferenceId == id);
        if (!allCreators)
        {
            var recordIsVisible = await db.Entries.AsNoTracking().AnyAsync(entry => entry.Id == id
                && entry.AssignedUserId != null && visibleUserIds.Contains(entry.AssignedUserId.Value), cancellationToken);
            if (!recordIsVisible) notes = notes.Where(note => visibleUserIds.Contains(note.CreatedByUserId));
        }
        return await notes.OrderByDescending(note => note.CreatedAt).ToListAsync(cancellationToken);
    }

    public async Task SaveInventoryImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionEntry> entries, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        db.Imports.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var entry in entries) entry.ImportBatchId = batch.Id;
        db.Entries.AddRange(entries);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task SaveNotesImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionNote> notes, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        db.Imports.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var note in notes) note.ImportBatchId = batch.Id;
        db.Notes.AddRange(notes);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task SaveNoteAsync(ProductionNote note, CancellationToken cancellationToken)
    {
        db.Notes.Add(note);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProductionNote>> GetNotesForImportAsync(int importId, CancellationToken cancellationToken) =>
        await db.Notes.AsNoTracking().Where(note => note.ImportBatchId == importId).OrderBy(note => note.Id).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<LeaderUserMapping>> GetLeaderMappingsAsync(CancellationToken cancellationToken) =>
        await db.LeaderMappings.AsNoTracking().OrderBy(mapping => mapping.LeaderName).ToListAsync(cancellationToken);

    public async Task SaveLeaderMappingAsync(LeaderUserMapping mapping, CancellationToken cancellationToken)
    {
        var existing = await db.LeaderMappings.SingleOrDefaultAsync(item => item.LeaderKey == mapping.LeaderKey, cancellationToken);
        if (existing is null) db.LeaderMappings.Add(mapping);
        else { existing.LeaderName = mapping.LeaderName; existing.UserId = mapping.UserId; }
        var matchingRecords = await db.Entries.Where(entry => entry.LeaderName.ToUpper() == mapping.LeaderKey).ToListAsync(cancellationToken);
        foreach (var record in matchingRecords) record.AssignedUserId = mapping.UserId;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> AssignEntryAsync(string id, int? userId, CancellationToken cancellationToken)
    {
        var entry = await db.Entries.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (entry is null || entry.WorkStartedAt is not null) return false;
        entry.AssignedUserId = userId;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> StartWorkAsync(string id, int userId, DateTimeOffset startedAt, bool canOverrideAssignment, CancellationToken cancellationToken)
    {
        var entry = await db.Entries.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (entry is null || entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null || (!canOverrideAssignment && entry.AssignedUserId != userId)) return false;
        entry.WorkStartedAt = startedAt;
        if (entry.AssignedUserId is null && canOverrideAssignment) entry.AssignedUserId = userId;
        try { await db.SaveChangesAsync(cancellationToken); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
    }

    public async Task<bool> CompleteWorkAsync(string id, int userId, DateTimeOffset completedAt, bool canOverrideAssignment, CancellationToken cancellationToken)
    {
        var entry = await db.Entries.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (entry is null || entry.WorkStartedAt is null || entry.WorkCompletedAt is not null || (!canOverrideAssignment && entry.AssignedUserId != userId)) return false;
        entry.WorkCompletedAt = completedAt;
        entry.WorkCompletedByUserId = userId;
        try { await db.SaveChangesAsync(cancellationToken); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
    }

    public async Task<IReadOnlyList<ProductionEntry>> GetDashboardEntriesAsync(
        IReadOnlyCollection<int> visibleUserIds, bool allUsers, int? selectedUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        var entries = db.Entries.AsNoTracking().AsQueryable();
        if (!allUsers) entries = entries.Where(entry => entry.AssignedUserId != null && visibleUserIds.Contains(entry.AssignedUserId.Value));
        if (selectedUserId is int userId) entries = entries.Where(entry => entry.AssignedUserId == userId);
        if (fromUtc is not null) entries = entries.Where(entry => entry.WorkCompletedAt >= fromUtc);
        if (toUtc is not null) entries = entries.Where(entry => entry.WorkCompletedAt < toUtc);
        return await entries.ToListAsync(cancellationToken);
    }
}
