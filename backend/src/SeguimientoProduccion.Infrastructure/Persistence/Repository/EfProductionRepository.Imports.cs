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
        var mappings = await db.LeaderMappings.AsNoTracking().ToListAsync(cancellationToken);
        var activeQualityUsers = await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive
                && !user.IsSuperAdmin && (membership.Role == "user" || membership.Role == "operator")
            select user.Id).ToHashSetAsync(cancellationToken);
        var leaders = mappings.Where(mapping => activeQualityUsers.Contains(mapping.UserId))
            .ToDictionary(mapping => mapping.LeaderKey.Trim().ToUpperInvariant(), mapping => mapping.UserId,
                StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!leaders.TryGetValue(entry.LeaderName.Trim().ToUpperInvariant(), out var leaderUserId)) continue;
            entry.AssignedUserId = leaderUserId;
            entry.AssignedAt = batch.ImportedAt;
        }
        db.Imports.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var entry in entries) entry.ImportBatchId = batch.Id;
        db.Entries.AddRange(entries);
        await db.SaveChangesAsync(cancellationToken);
        db.AssignmentChanges.AddRange(entries.Where(entry => entry.AssignedUserId is not null).Select(entry =>
            new ProductionAssignmentChange
            {
                EmpresaId = entry.EmpresaId, ProductionRecordId = entry.Id,
                ChangedByUserId = batch.ImportedByUserId, NewAssignedUserId = entry.AssignedUserId!.Value,
                ChangedAtUtc = batch.ImportedAt
            }));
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
            entries = entries.Where(entry => entry.Id.ToUpper().Contains(term) || entry.ProcessingBox.ToUpper().Contains(term) || entry.LeaderName.ToUpper().Contains(term));
        }
        if (query.AssignmentState == "assigned") entries = entries.Where(entry => entry.AssignedUserId != null);
        else if (query.AssignmentState == "unassigned") entries = entries.Where(entry => entry.AssignedUserId == null);
        if (query.AssignedUserId is int assignedUserId) entries = entries.Where(entry => entry.AssignedUserId == assignedUserId);
        if (query.EligibleFor is int eligibleFor)
            entries = entries.Where(entry => entry.WorkStartedAt == null && entry.WorkCompletedAt == null
                && (entry.AssignedUserId == null || entry.AssignedUserId != eligibleFor));

        var total = await entries.CountAsync(cancellationToken);
        var records = await entries.Include(entry => entry.Evidence).OrderBy(entry => entry.ImportedAt).ThenBy(entry => entry.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        var ids = records.Where(entry => entry.AssignedUserId != null).Select(entry => entry.AssignedUserId!.Value).Distinct().ToArray();
        var names = ids.Length == 0 ? new Dictionary<int, string>() : await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive && ids.Contains(user.Id)
            select new { user.Id, user.Username }).ToDictionaryAsync(item => item.Id, item => item.Username, cancellationToken);
        return new ProductionAssignmentPage(records.Select(entry => new ProductionAssignmentRow(entry.Id, entry.LeaderName,
            entry.AssignedUserId, entry.AssignedUserId is int id ? names.GetValueOrDefault(id) : null,
            entry.Status, entry.ImportedAt, entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null,
            entry.ProcessingBox, entry.AssignedAt, entry.Evidence)).ToArray(),
            query.Page, query.PageSize, total);
    }

    public async Task<AssignmentBatchResult> AssignEntriesAsync(IReadOnlyList<string> ids, int userId,
        int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var result = new List<AssignmentOutcome>(ids.Count);
        foreach (var id in ids)
        {
            var entry = await db.Entries.SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
            if (entry is null) { result.Add(new(id, "unavailable")); continue; }
            if (entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null) { result.Add(new(id, "locked")); continue; }
            if (entry.AssignedUserId == userId) { result.Add(new(id, "unchanged")); continue; }

            var change = new ProductionAssignmentChange
            {
                EmpresaId = entry.EmpresaId, ProductionRecordId = entry.Id, ChangedByUserId = changedByUserId,
                PreviousAssignedUserId = entry.AssignedUserId, PreviousAssignedAt = entry.AssignedAt,
                NewAssignedUserId = userId, ChangedAtUtc = now
            };
            entry.AssignedUserId = userId;
            entry.AssignedAt = now;
            db.AssignmentChanges.Add(change);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                result.Add(new(id, "assigned"));
            }
            catch (DbUpdateConcurrencyException)
            {
                db.Entry(change).State = EntityState.Detached;
                result.Add(new(id, "conflict"));
            }
            finally
            {
                db.Entry(entry).State = EntityState.Detached;
            }
        }
        return new AssignmentBatchResult(result);
    }

    public async Task<AssignmentImportSummary> ImportAssignmentsAsync(string fileName,
        IReadOnlyList<AssignmentSpreadsheetRow> rows, int changedByUserId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var errors = new List<ImportRowError>();
        var boxNames = rows.Select(row => row.Box.Trim()).Where(box => box.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var entries = boxNames.Length == 0 ? [] : await db.Entries
            .Where(entry => boxNames.Contains(entry.ProcessingBox.Trim()))
            .ToListAsync(cancellationToken);
        var users = await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive
                && !user.IsSuperAdmin && (membership.Role == "user" || membership.Role == "operator")
            select new { user.Id, user.Username }).ToListAsync(cancellationToken);
        var claimedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var accepted = new List<(AssignmentSpreadsheetRow Row, List<ProductionEntry> Entries, int UserId)>();

        foreach (var row in rows)
        {
            string? error = null;
            if (row.HasFormula) error = "No se admiten fórmulas; pega los valores antes de cargar el archivo.";
            else if (row.Box.Trim().Length is 0 or > 4000 || row.User.Trim().Length is 0 or > 250)
                error = "Indica una Caja PROC y un usuario válidos.";
            else if (row.Observation?.Length > 500) error = "La observación no puede superar 500 caracteres.";
            var userText = row.User.Trim();
            var destination = error is null
                ? users.FirstOrDefault(user => int.TryParse(userText, out var id) ? user.Id == id
                    : user.Username.Equals(userText, StringComparison.OrdinalIgnoreCase))
                : null;
            if (error is null && destination is null) error = "El usuario no está activo como Usuario de calidad en esta empresa.";

            var inBox = entries.Where(entry => entry.ProcessingBox.Trim().Equals(row.Box.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (error is null && inBox.Count == 0) error = "La caja no existe en esta empresa.";
            var targets = string.IsNullOrWhiteSpace(row.Id) ? inBox
                : inBox.Where(entry => entry.Id.Equals(row.Id.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (error is null && targets.Count == 0) error = "El ID no pertenece a la Caja PROC indicada en esta empresa.";
            if (error is null && targets.Any(entry => entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null))
                error = "La fila incluye expedientes con revisión iniciada o finalizada.";
            if (error is not null)
            {
                errors.Add(new(row.RowNumber, row.Id, error));
                continue;
            }
            if (targets.Any(entry => claimedIds.Contains(entry.Id)))
            {
                var overlappingRows = accepted.Where(item => item.Entries.Any(previous =>
                    targets.Any(target => target.Id.Equals(previous.Id, StringComparison.OrdinalIgnoreCase)))).ToArray();
                foreach (var previous in overlappingRows)
                {
                    accepted.Remove(previous);
                    errors.Add(new(previous.Row.RowNumber, previous.Row.Id,
                        "La fila se solapa con otra asignación del archivo; ninguna de las filas solapadas se aplicó."));
                }
                foreach (var target in targets) claimedIds.Add(target.Id);
                errors.Add(new(row.RowNumber, row.Id,
                    "La fila se solapa con otra asignación del archivo; ninguna de las filas solapadas se aplicó."));
                continue;
            }
            foreach (var target in targets) claimedIds.Add(target.Id);
            accepted.Add((row, targets, destination!.Id));
        }

        var batch = new ProductionImport
        {
            EmpresaId = db.CurrentEmpresaId, Kind = "assignment", FileName = SafeImportFileName(fileName),
            ImportedAt = now, ImportedByUserId = changedByUserId, AcceptedRows = accepted.Count,
            RejectedRows = errors.Count
        };
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        foreach (var (row, records, destinationId) in accepted)
        foreach (var entry in records)
        {
            if (entry.AssignedUserId == destinationId) continue;
            db.AssignmentChanges.Add(new ProductionAssignmentChange
            {
                EmpresaId = entry.EmpresaId, ProductionRecordId = entry.Id, ChangedByUserId = changedByUserId,
                PreviousAssignedUserId = entry.AssignedUserId, PreviousAssignedAt = entry.AssignedAt,
                NewAssignedUserId = destinationId, ChangedAtUtc = now,
                Observation = string.IsNullOrWhiteSpace(row.Observation) ? null : row.Observation.Trim()
            });
            entry.AssignedUserId = destinationId;
            entry.AssignedAt = now;
        }
        db.Imports.Add(batch);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return new(accepted.Count, errors.Count, errors);
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
                await transaction.DisposeAsync();
            }
            db.ChangeTracker.Clear();
            errors.AddRange(accepted.Select(item => new ImportRowError(item.Row.RowNumber, item.Row.Id,
                "Conflicto de concurrencia: no se aplicó ninguna asignación del lote. Actualiza y vuelve a cargar el archivo.")));
            var failedBatch = new ProductionImport
            {
                EmpresaId = db.CurrentEmpresaId, Kind = "assignment", FileName = SafeImportFileName(fileName),
                ImportedAt = now, ImportedByUserId = changedByUserId, AcceptedRows = 0,
                RejectedRows = rows.Count
            };
            db.Imports.Add(failedBatch);
            await db.SaveChangesAsync(cancellationToken);
            return new(0, rows.Count, errors);
        }
    }

    private static string SafeImportFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        return name.Length <= 260 ? name : name[..260];
    }
}
