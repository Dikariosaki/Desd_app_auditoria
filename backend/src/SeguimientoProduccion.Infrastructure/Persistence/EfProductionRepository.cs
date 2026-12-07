using Microsoft.EntityFrameworkCore;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class EfProductionRepository(ProductionDbContext db) : IProductionRepository
{
    public Task<AppUser?> FindUserByUsernameAsync(string username, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(user => user.Username == username, cancellationToken);

    public Task<AppUser?> FindUserByIdAsync(int id, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(user => user.Id == id, cancellationToken);

    public Task<AppUser?> FindGlobalUserByIdAsync(int id, CancellationToken cancellationToken) =>
        db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(user => user.Id == id, cancellationToken);

    public Task<bool> HasAnyUsersAsync(CancellationToken cancellationToken) =>
        db.Users.IgnoreQueryFilters().AnyAsync(cancellationToken);

    public async Task<IReadOnlyList<EmpresaAccess>> GetEmpresasForUserAsync(int userId, bool isSuperAdmin, CancellationToken cancellationToken)
    {
        var companies = isSuperAdmin
            ? await db.Empresas.AsNoTracking().Where(company => company.IsActive).OrderBy(company => company.Nombre).ToListAsync(cancellationToken)
            : await (from membership in db.EmpresaUsuarios.AsNoTracking()
                     join company in db.Empresas.AsNoTracking() on membership.EmpresaId equals company.Id
                     where membership.UserId == userId && membership.IsActive && company.IsActive
                     orderby company.Nombre
                     select company).ToListAsync(cancellationToken);
        var roles = isSuperAdmin ? new Dictionary<int, string>() : await db.EmpresaUsuarios.AsNoTracking()
            .Where(membership => membership.UserId == userId && membership.IsActive)
            .ToDictionaryAsync(membership => membership.EmpresaId, membership => membership.Role, cancellationToken);
        return companies.Select(company => new EmpresaAccess(company, isSuperAdmin ? "admin" : roles[company.Id])).ToArray();
    }

    public async Task<EmpresaAccess?> GetEmpresaAccessAsync(int userId, int empresaId, bool isSuperAdmin, CancellationToken cancellationToken)
    {
        var company = await db.Empresas.AsNoTracking().SingleOrDefaultAsync(item => item.Id == empresaId && item.IsActive, cancellationToken);
        if (company is null) return null;
        if (isSuperAdmin) return new EmpresaAccess(company, "admin");
        var membership = await db.EmpresaUsuarios.AsNoTracking().SingleOrDefaultAsync(item =>
            item.EmpresaId == empresaId && item.UserId == userId && item.IsActive, cancellationToken);
        return membership is null ? null : new EmpresaAccess(company, membership.Role);
    }

    public async Task<IReadOnlyList<Empresa>> GetEmpresasAsync(CancellationToken cancellationToken) =>
        await db.Empresas.AsNoTracking().OrderBy(company => company.Nombre).ToListAsync(cancellationToken);

    public Task<bool> EmpresaCodeExistsAsync(string code, CancellationToken cancellationToken) =>
        db.Empresas.AnyAsync(company => company.Codigo == code, cancellationToken);

    public async Task<Empresa> CreateEmpresaAsync(Empresa empresa, CancellationToken cancellationToken)
    {
        empresa.IsActive = true;
        db.Empresas.Add(empresa);
        await db.SaveChangesAsync(cancellationToken);
        return empresa;
    }

    public async Task<IReadOnlyList<AppUser>> GetUsersAsync(CancellationToken cancellationToken)
    {
        var users = await (from membership in db.EmpresaUsuarios.AsNoTracking()
                           join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
                           where membership.EmpresaId == db.CurrentEmpresaId
                           orderby user.Username
                           select new { User = user, membership.Role, membership.IsActive }).ToListAsync(cancellationToken);
        return users.Select(item =>
        {
            var copy = new AppUser { Id = item.User.Id, Username = item.User.Username, PasswordHash = item.User.PasswordHash,
                Role = item.Role, IsAdmin = item.Role == "admin", IsActive = item.User.IsActive && item.IsActive,
                IsSuperAdmin = item.User.IsSuperAdmin, CreatedAt = item.User.CreatedAt, UpdatedAt = item.User.UpdatedAt };
            return copy;
        }).ToArray();
    }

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
        var empresaId = db.CurrentEmpresaId;
        if (empresaId <= 0) throw new InvalidOperationException("Se requiere una empresa activa para administrar usuarios.");
        if (user.Id == 0)
        {
            user.IsActive = true;
            user.CreatedAt = DateTime.UtcNow;
            user.UpdatedAt = user.CreatedAt;
            db.Users.Add(user);
            await db.SaveChangesAsync(cancellationToken);
            db.EmpresaUsuarios.Add(new EmpresaUsuario { EmpresaId = empresaId, UserId = user.Id, Role = user.Role, IsActive = user.IsActive });
        }
        else
        {
            var membership = await db.EmpresaUsuarios.SingleOrDefaultAsync(item => item.EmpresaId == empresaId && item.UserId == user.Id, cancellationToken)
                ?? throw new InvalidOperationException("El usuario no pertenece a la empresa activa.");
            var existing = await db.Users.SingleOrDefaultAsync(item => item.Id == user.Id, cancellationToken)
                ?? throw new InvalidOperationException("La cuenta no existe.");
            existing.Username = user.Username;
            existing.PasswordHash = user.PasswordHash;
            membership.Role = user.Role;
            membership.IsActive = user.IsActive;
            user.UpdatedAt = existing.UpdatedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveBootstrapAdminAsync(AppUser user, CancellationToken cancellationToken)
    {
        var existing = await db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(item => item.Username == user.Username, cancellationToken);
        if (existing is not null)
        {
            existing.PasswordHash = user.PasswordHash;
            existing.Role = "admin";
            existing.IsAdmin = false;
            existing.IsSuperAdmin = true;
            existing.IsActive = true;
            existing.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        user.IsAdmin = false;
        user.IsSuperAdmin = true;
        user.CreatedAt = DateTime.UtcNow;
        user.UpdatedAt = user.CreatedAt;
        db.Users.Add(user);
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
        var matchingRecords = await db.Entries.Where(entry => entry.LeaderName.Trim().ToUpper() == mapping.LeaderKey
            && entry.WorkStartedAt == null && entry.WorkCompletedAt == null).ToListAsync(cancellationToken);
        foreach (var record in matchingRecords) record.AssignedUserId = mapping.UserId;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<ProductionAssignmentPage> GetAssignmentsAsync(ProductionAssignmentQuery query, CancellationToken cancellationToken)
    {
        var entries = db.Entries.AsNoTracking();
        if (query.IdFrom is long from && query.IdTo is long to)
        {
            entries = db.Entries.FromSqlInterpolated($"""
                SELECT * FROM dbo.production_record
                WHERE [id] <> ''
                  AND [id] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9]%'
                  AND TRY_CONVERT(bigint, [id]) BETWEEN {from} AND {to}
                """).AsNoTracking();
        }
        if (!string.IsNullOrWhiteSpace(query.Query))
        {
            var term = query.Query.Trim().ToUpper();
            entries = entries.Where(entry => entry.Id.ToUpper().Contains(term) || entry.LeaderName.ToUpper().Contains(term));
        }
        if (query.AssignmentState == "assigned") entries = entries.Where(entry => entry.AssignedUserId != null);
        else if (query.AssignmentState == "unassigned") entries = entries.Where(entry => entry.AssignedUserId == null);
        if (query.AssignedUserId is int assignedUserId) entries = entries.Where(entry => entry.AssignedUserId == assignedUserId);
        if (query.EligibleFor is int eligibleFor)
            entries = entries.Where(entry => entry.WorkStartedAt == null && entry.WorkCompletedAt == null
                && (entry.AssignedUserId == null || entry.AssignedUserId != eligibleFor));

        var total = await entries.CountAsync(cancellationToken);
        var records = await entries.OrderBy(entry => entry.ImportedAt).ThenBy(entry => entry.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        var ids = records.Where(entry => entry.AssignedUserId != null).Select(entry => entry.AssignedUserId!.Value).Distinct().ToArray();
        var names = ids.Length == 0 ? new Dictionary<int, string>() : await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive && ids.Contains(user.Id)
            select new { user.Id, user.Username }).ToDictionaryAsync(item => item.Id, item => item.Username, cancellationToken);
        return new ProductionAssignmentPage(records.Select(entry => new ProductionAssignmentRow(entry.Id, entry.LeaderName,
            entry.AssignedUserId, entry.AssignedUserId is int id ? names.GetValueOrDefault(id) : null,
            entry.Status, entry.ImportedAt, entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null)).ToArray(),
            query.Page, query.PageSize, total);
    }

    public async Task<AssignmentBatchResult> AssignEntriesAsync(IReadOnlyList<string> ids, int userId, CancellationToken cancellationToken)
    {
        var result = new List<AssignmentOutcome>(ids.Count);
        foreach (var id in ids)
        {
            var entry = await db.Entries.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
            if (entry is null) { result.Add(new(id, "unavailable")); continue; }
            if (entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null) { result.Add(new(id, "locked")); continue; }
            if (entry.AssignedUserId == userId) { result.Add(new(id, "unchanged")); continue; }
            var token = entry.ConcurrencyToken;
            var changed = await db.Entries.Where(row => row.Id == id && row.ConcurrencyToken == token
                    && row.WorkStartedAt == null && row.WorkCompletedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.AssignedUserId, (int?)userId), cancellationToken);
            result.Add(new(id, changed == 1 ? "assigned" : "conflict"));
        }
        return new AssignmentBatchResult(result);
    }

    public async Task<LeaderMappingImpact> PreviewLeaderMappingAsync(string leaderKey, CancellationToken cancellationToken)
    {
        var matching = db.Entries.Where(entry => entry.LeaderName.Trim().ToUpper() == leaderKey);
        var eligible = await matching.CountAsync(entry => entry.WorkStartedAt == null && entry.WorkCompletedAt == null, cancellationToken);
        var protectedCount = await matching.CountAsync(entry => entry.WorkStartedAt != null || entry.WorkCompletedAt != null, cancellationToken);
        return new LeaderMappingImpact(eligible, protectedCount);
    }

    public async Task<bool> AssignEntryAsync(string id, int? userId, CancellationToken cancellationToken)
    {
        var entry = await db.Entries.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (entry is null || entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null) return false;
        entry.AssignedUserId = userId;
        try { await db.SaveChangesAsync(cancellationToken); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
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

    public async Task<AuditResultsDashboard> GetAuditResultsDashboardAsync(
        IReadOnlyCollection<int> visibleUserIds, int? selectedUserId, CancellationToken cancellationToken)
    {
        var results = db.AuditResults.AsNoTracking()
            .Where(result => result.DeletedAt == null && visibleUserIds.Contains(result.UserId));
        if (selectedUserId is int userId) results = results.Where(result => result.UserId == userId);
        var collections = await results.CountAsync(cancellationToken);
        var files = await db.AuditResultFiles.AsNoTracking().CountAsync(file => results.Any(result => result.Id == file.ResultId), cancellationToken);
        var filesProcessed = await db.AuditResultStatuses.AsNoTracking()
            .Where(status => results.Any(result => result.Id == status.ResultId))
            .SumAsync(status => (int?)status.TotalFilesProcessed, cancellationToken) ?? 0;
        var items = await db.AuditResultItems.AsNoTracking()
            .CountAsync(item => item.ResultId != null && results.Any(result => result.Id == item.ResultId), cancellationToken);
        var itemsProcessed = await db.AuditResultStatuses.AsNoTracking()
            .Where(status => results.Any(result => result.Id == status.ResultId))
            .SumAsync(status => (int?)status.TotalItemsProcessed, cancellationToken) ?? 0;
        var predictedPages = await db.AuditResultPredictions.AsNoTracking()
            .CountAsync(prediction => results.Any(result => result.Id == prediction.ResultId), cancellationToken);
        var duplicates = await db.AuditResultDuplicates.AsNoTracking()
            .CountAsync(duplicate => db.AuditResultItems.Any(item => item.Id == duplicate.ResultItemId
                && item.ResultId != null && results.Any(result => result.Id == item.ResultId)), cancellationToken);
        var failedCollections = await db.AuditResultStatuses.AsNoTracking()
            .CountAsync(status => status.Status == "FAILED" && results.Any(result => result.Id == status.ResultId), cancellationToken);

        var recent = await results.OrderByDescending(result => result.CreatedAt).ThenByDescending(result => result.Id)
            .Select(result => new RecentAuditResult(
                result.Id,
                result.CollectionId,
                result.UserId,
                db.Users.Where(user => user.Id == result.UserId).Select(user => user.Username).FirstOrDefault() ?? "Usuario no disponible",
                result.CreatedAt,
                db.AuditResultStatuses.Where(status => status.ResultId == result.Id).Select(status => status.Status).FirstOrDefault() ?? "SIN ESTADO",
                db.AuditResultFiles.Count(file => file.ResultId == result.Id),
                db.AuditResultFiles.Where(file => file.ResultId == result.Id).Sum(file => (int?)file.Pages) ?? 0,
                db.AuditResultStatuses.Where(status => status.ResultId == result.Id).Select(status => status.TotalFilesProcessed).FirstOrDefault() ?? 0,
                db.AuditResultItems.Count(item => item.ResultId == result.Id),
                db.AuditResultStatuses.Where(status => status.ResultId == result.Id).Select(status => status.TotalItemsProcessed).FirstOrDefault(),
                db.AuditResultPredictions.Count(prediction => prediction.ResultId == result.Id),
                db.AuditResultDuplicates.Count(duplicate => db.AuditResultItems.Any(item => item.Id == duplicate.ResultItemId && item.ResultId == result.Id))))
            .Take(10).ToListAsync(cancellationToken);

        return new AuditResultsDashboard(collections, files, filesProcessed, items, itemsProcessed,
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
