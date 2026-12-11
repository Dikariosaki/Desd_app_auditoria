using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class AssignmentRepository(ProductionDbContext db) : IAssignmentRepository
{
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
        if (query.CoordinatorUserId is int coordinatorFilter) entries = entries.Where(entry => entry.CoordinatorUserId == coordinatorFilter);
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
        int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken, int? coordinatorScope = null)
    {
        var result = new List<AssignmentOutcome>(ids.Count);
        foreach (var id in ids)
        {
            var entry = await db.Entries.SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
            if (entry is null) { result.Add(new(id, "unavailable")); continue; }
            if (coordinatorScope is int scope && entry.CoordinatorUserId != scope) { result.Add(new(id, "forbidden")); continue; }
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

    public async Task<BoxQualityBatchResult> AssignBoxesToQualityAsync(IReadOnlyList<string> boxCodes, int userId,
        int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken, int? coordinatorScope = null)
    {
        var results = new List<BoxQualityOutcome>(boxCodes.Count);
        foreach (var code in boxCodes)
        {
            var box = code.Trim();
            var entries = await db.Entries.Where(entry => entry.ProcessingBox.Trim() == box).ToListAsync(cancellationToken);
            if (entries.Count == 0) { results.Add(new(code, "unavailable", 0, 0)); continue; }
            var owned = coordinatorScope is int scope ? entries.Where(entry => entry.CoordinatorUserId == scope).ToList() : entries;
            if (owned.Count == 0) { results.Add(new(code, "forbidden", 0, 0)); continue; }

            var locked = owned.Count(entry => entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null);
            var changes = new List<ProductionAssignmentChange>();
            foreach (var entry in owned.Where(entry => entry.WorkStartedAt is null && entry.WorkCompletedAt is null
                && entry.AssignedUserId != userId))
            {
                var change = new ProductionAssignmentChange
                {
                    EmpresaId = entry.EmpresaId, ProductionRecordId = entry.Id, ChangedByUserId = changedByUserId,
                    PreviousAssignedUserId = entry.AssignedUserId, PreviousAssignedAt = entry.AssignedAt,
                    NewAssignedUserId = userId, ChangedAtUtc = now
                };
                entry.AssignedUserId = userId;
                entry.AssignedAt = now;
                changes.Add(change);
            }
            db.AssignmentChanges.AddRange(changes);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                var status = changes.Count > 0 ? "assigned" : locked == owned.Count ? "locked" : "unchanged";
                results.Add(new(code, status, changes.Count, locked));
            }
            catch (DbUpdateConcurrencyException)
            {
                foreach (var change in changes) db.Entry(change).State = EntityState.Detached;
                results.Add(new(code, "conflict", 0, locked));
            }
            finally
            {
                foreach (var entry in entries) db.Entry(entry).State = EntityState.Detached;
            }
        }
        return new BoxQualityBatchResult(results);
    }

    public async Task<AssignmentImportSummary> ImportAssignmentsAsync(string fileName,
        IReadOnlyList<AssignmentSpreadsheetRow> rows, int changedByUserId, DateTimeOffset now,
        CancellationToken cancellationToken, int? coordinatorScope = null)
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
            if (error is null && coordinatorScope is int scope && targets.Any(entry => entry.CoordinatorUserId != scope))
                error = "La caja no está asignada a tu coordinación.";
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

    public async Task<IReadOnlyList<CoordinatorOption>> GetCoordinatorOptionsAsync(CancellationToken cancellationToken)
    {
        var members = await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive && !user.IsSuperAdmin
            select new { user.Id, user.Username, membership.Role }).ToListAsync(cancellationToken);
        return members.Where(member => member.Role.Trim().Equals("admin", StringComparison.OrdinalIgnoreCase))
            .OrderBy(member => member.Username, StringComparer.OrdinalIgnoreCase)
            .Select(member => new CoordinatorOption(member.Id, member.Username)).ToArray();
    }

    public async Task<IReadOnlyList<CoordinatorBoxAssignment>> GetCoordinatorBoxAssignmentsAsync(
        CoordinatorBoxAssignmentQuery query, CancellationToken cancellationToken)
    {
        var records = db.Entries.AsNoTracking().Where(entry => entry.ProcessingBox.Trim() != "");
        if (!string.IsNullOrWhiteSpace(query.Query))
        {
            var term = query.Query.Trim();
            records = records.Where(entry => entry.ProcessingBox.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(query.Leader))
        {
            var leader = query.Leader.Trim().ToUpper();
            records = records.Where(entry => entry.LeaderName.Trim().ToUpper() == leader);
        }
        var rows = await records.Select(entry => new
        {
            entry.ProcessingBox, entry.LeaderName, entry.CoordinatorUserId, entry.CoordinatorAssignedAt,
            entry.AssignedUserId, entry.WorkStartedAt, entry.WorkCompletedAt
        }).ToListAsync(cancellationToken);
        var coordinatorIds = rows.Where(row => row.CoordinatorUserId != null).Select(row => row.CoordinatorUserId!.Value)
            .Distinct().ToArray();
        var names = coordinatorIds.Length == 0 ? new Dictionary<int, string>()
            : await db.Users.IgnoreQueryFilters().AsNoTracking().Where(user => coordinatorIds.Contains(user.Id))
                .ToDictionaryAsync(user => user.Id, user => user.Username, cancellationToken);
        var boxes = rows.GroupBy(row => row.ProcessingBox.Trim(), StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            var items = group.ToArray();
            var distinct = items.Where(item => item.CoordinatorUserId != null).Select(item => item.CoordinatorUserId!.Value)
                .Distinct().ToArray();
            var mixed = distinct.Length > 1 || (distinct.Length == 1 && items.Any(item => item.CoordinatorUserId == null));
            int? coordinator = distinct.Length == 1 && !mixed ? distinct[0] : null;
            return new CoordinatorBoxAssignment(group.Key, items.Length,
                items.Select(item => item.LeaderName.Trim()).Where(name => name.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                coordinator, coordinator is int id ? names.GetValueOrDefault(id) : null,
                items.Max(item => item.CoordinatorAssignedAt), items.Count(item => item.AssignedUserId != null),
                items.Count(item => item.WorkStartedAt != null || item.WorkCompletedAt != null), mixed);
        });
        if (query.State == "unassigned") boxes = boxes.Where(box => box.CoordinatorUserId is null && !box.MixedCoordinators);
        else if (query.State == "assigned") boxes = boxes.Where(box => box.CoordinatorUserId is not null || box.MixedCoordinators);
        if (query.CoordinatorUserId is int filter)
            boxes = boxes.Where(box => box.CoordinatorUserId == filter);
        return boxes.OrderBy(box => box.BoxCode, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<BoxAssignmentBatchResult> AssignBoxesToCoordinatorAsync(IReadOnlyList<string> boxCodes,
        int? coordinatorUserId, int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken,
        bool removeQualityAssignments = false)
    {
        var results = new List<BoxAssignmentOutcome>(boxCodes.Count);
        foreach (var boxCode in boxCodes.Select(code => code.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
            results.Add(new(boxCode, await AssignBoxAsync(boxCode, coordinatorUserId, changedByUserId, now, removeQualityAssignments, cancellationToken)));
        return new BoxAssignmentBatchResult(results);
    }

    private async Task<string> AssignBoxAsync(string boxCode, int? coordinatorUserId, int changedByUserId,
        DateTimeOffset now, bool removeQualityAssignments, CancellationToken cancellationToken)
    {
        var entries = await db.Entries.Where(entry => entry.ProcessingBox.Trim() == boxCode).ToListAsync(cancellationToken);
        if (entries.Count == 0) return "unavailable";
        // Quitar coordinador: por defecto se respetan los expedientes ya asignados a un usuario de calidad;
        // con removeQualityAssignments también se libera su asignación (salvo los ya iniciados o cerrados).
        var removing = coordinatorUserId is null;
        bool Keeps(ProductionEntry entry) => removing && entry.AssignedUserId is not null
            && (!removeQualityAssignments || entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null);
        var changing = entries.Where(entry => entry.CoordinatorUserId != coordinatorUserId && !Keeps(entry)).ToArray();
        if (changing.Length == 0) return "unchanged";
        var released = removing && removeQualityAssignments ? changing.Count(entry => entry.AssignedUserId is not null) : 0;
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        foreach (var entry in changing)
        {
            if (removing && removeQualityAssignments && entry.AssignedUserId is not null)
            {
                entry.AssignedUserId = null;
                entry.AssignedAt = null;
            }
            entry.CoordinatorUserId = coordinatorUserId;
            entry.CoordinatorAssignedAt = coordinatorUserId is null ? null : now;
            entry.CoordinatorAssignedByUserId = coordinatorUserId is null ? null : changedByUserId;
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (db.Database.IsRelational())
            {
                var actorName = await db.Users.IgnoreQueryFilters().Where(user => user.Id == changedByUserId)
                    .Select(user => user.Username).SingleAsync(cancellationToken);
                var action = coordinatorUserId is null ? "COORDINATOR_UNASSIGNED" : "COORDINATOR_ASSIGNED";
                var target = coordinatorUserId?.ToString() ?? boxCode;
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                        event_source, empresa_id, box_code)
                    VALUES ({now.UtcDateTime}, {changedByUserId}, {actorName}, {action}, {target}, 200,
                        'HTTP', {db.CurrentEmpresaId}, {boxCode})
                    """, cancellationToken);
                if (released > 0)
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                            event_source, empresa_id, box_code)
                        VALUES ({now.UtcDateTime}, {changedByUserId}, {actorName}, 'QUALITY_UNASSIGNED', {released.ToString()}, 200,
                            'HTTP', {db.CurrentEmpresaId}, {boxCode})
                        """, cancellationToken);
            }
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return "assigned";
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return "conflict";
        }
        finally
        {
            foreach (var entry in entries) if (db.Entry(entry).State != EntityState.Detached) db.Entry(entry).State = EntityState.Detached;
        }
    }

    public async Task<AssignmentImportSummary> ImportCoordinatorAssignmentsAsync(string fileName,
        IReadOnlyList<AssignmentSpreadsheetRow> rows, int changedByUserId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var errors = new List<ImportRowError>();
        var boxNames = (await db.Entries.AsNoTracking().Where(entry => entry.ProcessingBox.Trim() != "")
            .Select(entry => entry.ProcessingBox.Trim()).Distinct().ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var coordinators = await GetCoordinatorOptionsAsync(cancellationToken);
        var repeated = rows.GroupBy(row => row.Box.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var accepted = new List<(string Box, int CoordinatorId)>();
        foreach (var row in rows)
        {
            var box = row.Box.Trim();
            var userText = row.User.Trim();
            string? error = null;
            if (row.HasFormula) error = "No se admiten fórmulas; pega los valores antes de cargar el archivo.";
            else if (box.Length is 0 or > 4000 || userText.Length is 0 or > 250) error = "Indica una Caja PROC y un coordinador válidos.";
            else if (repeated.Contains(box)) error = "La caja aparece más de una vez en el archivo; ninguna de sus filas se aplicó.";
            else if (!boxNames.Contains(box)) error = "La caja no existe en esta empresa.";
            var destination = error is null
                ? coordinators.FirstOrDefault(user => int.TryParse(userText, out var id) ? user.UserId == id
                    : user.Username.Equals(userText, StringComparison.OrdinalIgnoreCase))
                : null;
            if (error is null && destination is null) error = "El coordinador no está activo con rol de Coordinador en esta empresa.";
            if (error is not null) { errors.Add(new(row.RowNumber, null, error)); continue; }
            accepted.Add((box, destination!.UserId));
        }

        var applied = 0;
        foreach (var (box, coordinatorId) in accepted)
        {
            var status = await AssignBoxAsync(box, coordinatorId, changedByUserId, now, false, cancellationToken);
            if (status == "conflict")
                errors.Add(new(rows.First(row => row.Box.Trim().Equals(box, StringComparison.OrdinalIgnoreCase)).RowNumber, null,
                    "La caja cambió durante la importación; vuelve a cargarla."));
            else applied++;
        }
        db.Imports.Add(new ProductionImport
        {
            EmpresaId = db.CurrentEmpresaId, Kind = "coordinator", FileName = SafeImportFileName(fileName),
            ImportedAt = now, ImportedByUserId = changedByUserId, AcceptedRows = applied, RejectedRows = errors.Count
        });
        await db.SaveChangesAsync(cancellationToken);
        return new(applied, errors.Count, errors);
    }

    private static string SafeImportFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        return name.Length <= 260 ? name : name[..260];
    }
}
