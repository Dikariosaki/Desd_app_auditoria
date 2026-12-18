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
        await db.LeaderMappings(asTracking: false).OrderBy(mapping => mapping.LeaderName).ToListAsync(cancellationToken);

    public async Task SaveLeaderMappingAsync(LeaderUserMapping mapping, CancellationToken cancellationToken)
    {
        // El líder vive en empresa_usuario.leader_key: un usuario tiene un solo líder y un líder pertenece a un solo usuario.
        var key = mapping.LeaderKey.Trim();
        var empresaId = db.CurrentEmpresaId;
        var holder = await db.EmpresaUsuarios.SingleOrDefaultAsync(item => item.EmpresaId == empresaId && item.LeaderKey == key, cancellationToken);
        if (holder is not null && holder.UserId != mapping.UserId) holder.LeaderKey = null;
        var membership = await db.EmpresaUsuarios.SingleOrDefaultAsync(item => item.EmpresaId == empresaId && item.UserId == mapping.UserId, cancellationToken);
        if (membership is null) return;
        membership.LeaderKey = key;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DeleteLeaderMappingAsync(string leaderKey, CancellationToken cancellationToken)
    {
        var key = leaderKey.Trim();
        var empresaId = db.CurrentEmpresaId;
        var holder = await db.EmpresaUsuarios.SingleOrDefaultAsync(item => item.EmpresaId == empresaId && item.LeaderKey == key, cancellationToken);
        if (holder is null) return false;
        holder.LeaderKey = null;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<ProductionAssignmentPage> GetAssignmentsAsync(ProductionAssignmentQuery query, CancellationToken cancellationToken)
    {
        var entries = db.Entries.AsNoTracking();
        if (query.IdFrom is long from && query.IdTo is long to)
        {
            entries = db.Entries.FromSqlInterpolated($"""
                SELECT * FROM dbo.production_record
                WHERE [codigo] <> ''
                  AND [codigo] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9]%'
                  AND TRY_CONVERT(bigint, [codigo]) BETWEEN {from} AND {to}
                """).AsNoTracking();
        }
        if (!string.IsNullOrWhiteSpace(query.Query))
        {
            var term = query.Query.Trim().ToUpper();
            entries = entries.Where(entry => entry.Id.ToUpper().Contains(term) || entry.Box!.Code.ToUpper().Contains(term) || entry.LeaderName.ToUpper().Contains(term));
        }
        if (query.AssignmentState == "assigned") entries = entries.Where(entry => entry.AssignedUserId != null);
        else if (query.AssignmentState == "unassigned") entries = entries.Where(entry => entry.AssignedUserId == null);
        if (query.AssignedUserId is int assignedUserId) entries = entries.Where(entry => entry.AssignedUserId == assignedUserId);
        if (query.CoordinatorUserId is int coordinatorFilter) entries = entries.Where(entry => entry.CoordinatorUserId == coordinatorFilter);
        if (query.EligibleFor is int eligibleFor)
            entries = entries.Where(entry => entry.WorkStartedAt == null && entry.WorkCompletedAt == null
                && (entry.AssignedUserId == null || entry.AssignedUserId != eligibleFor));

        var total = await entries.CountAsync(cancellationToken);
        var records = await entries.Include(entry => entry.Evidence).Include(entry => entry.Import).OrderBy(entry => entry.Import!.ImportedAt).ThenBy(entry => entry.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        var ids = records.Where(entry => entry.AssignedUserId != null).Select(entry => entry.AssignedUserId!.Value).Distinct().ToArray();
        var names = ids.Length == 0 ? new Dictionary<int, string>() : await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive && ids.Contains(user.Id)
            select new { user.Id, user.Username, user.FirstName, user.LastName })
            .ToDictionaryAsync(item => item.Id, item => UserNames.Display(item.Username, item.FirstName, item.LastName), cancellationToken);
        return new ProductionAssignmentPage(records.Select(entry => new ProductionAssignmentRow(entry.RecordId, entry.Id, entry.LeaderName,
            entry.AssignedUserId, entry.AssignedUserId is int id ? names.GetValueOrDefault(id) : null,
            entry.Status, entry.ImportedAt, entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null,
            entry.ProcessingBox, entry.AssignedAt, entry.Evidence)).ToArray(),
            query.Page, query.PageSize, total);
    }

    public async Task<AssignmentBatchResult> AssignEntriesAsync(IReadOnlyList<long> recordKeys, int userId,
        int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken, int? coordinatorScope = null)
    {
        var result = new List<AssignmentOutcome>(recordKeys.Count);
        foreach (var key in recordKeys)
        {
            var entry = await db.Entries.SingleOrDefaultAsync(row => row.RecordId == key, cancellationToken);
            if (entry is null) { result.Add(new(key, "", "unavailable")); continue; }
            if (coordinatorScope is int scope && entry.CoordinatorUserId != scope) { result.Add(new(key, entry.Id, "forbidden")); continue; }
            if (entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null) { result.Add(new(key, entry.Id, "locked")); continue; }
            if (entry.AssignedUserId == userId) { result.Add(new(key, entry.Id, "unchanged")); continue; }

            var change = ProductionEvents.Assignment(entry, changedByUserId, userId, now);
            entry.AssignedUserId = userId;
            entry.AssignedAt = now;
            db.Events.Add(change);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                result.Add(new(key, entry.Id, "assigned"));
            }
            catch (DbUpdateConcurrencyException)
            {
                db.Entry(change).State = EntityState.Detached;
                result.Add(new(key, entry.Id, "conflict"));
            }
            finally
            {
                db.Entry(entry).State = EntityState.Detached;
            }
        }
        if (result.Any(outcome => outcome.Status == "assigned")) await WorkStateSync.RunAsync(db, cancellationToken);
        return new AssignmentBatchResult(result);
    }

    public async Task<BoxQualityBatchResult> AssignBoxesToQualityAsync(IReadOnlyList<string> boxCodes, int userId,
        int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken, int? coordinatorScope = null)
    {
        var results = new List<BoxQualityOutcome>(boxCodes.Count);
        foreach (var code in boxCodes)
        {
            var box = code.Trim();
            var entries = await db.Entries.Where(entry => entry.Box!.Code.Trim() == box).ToListAsync(cancellationToken);
            var stored = await db.Boxes.FirstOrDefaultAsync(item => item.Code.Trim() == box, cancellationToken);
            if (entries.Count == 0)
            {
                // Caja sin anexos: el digitalizador queda en la caja.
                var boxStatus = stored is null ? "unavailable"
                    : coordinatorScope is int boxScope && stored.CoordinatorUserId != boxScope ? "forbidden"
                    : stored.AssignedUserId == userId ? "unchanged" : "assigned";
                if (boxStatus == "assigned")
                {
                    stored!.AssignedUserId = userId;
                    stored.AssignedAt = now;
                    await db.SaveChangesAsync(cancellationToken);
                }
                results.Add(new(code, boxStatus, 0, 0));
                continue;
            }
            var owned = coordinatorScope is int scope ? entries.Where(entry => entry.CoordinatorUserId == scope).ToList() : entries;
            if (owned.Count == 0) { results.Add(new(code, "forbidden", 0, 0)); continue; }

            var locked = owned.Count(entry => entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null);
            var changes = new List<ProductionEvent>();
            foreach (var entry in owned.Where(entry => entry.WorkStartedAt is null && entry.WorkCompletedAt is null
                && entry.AssignedUserId != userId))
            {
                var change = ProductionEvents.Assignment(entry, changedByUserId, userId, now);
                entry.AssignedUserId = userId;
                entry.AssignedAt = now;
                changes.Add(change);
            }
            db.Events.AddRange(changes);
            // Si toda la caja es suya, los expedientes que lleguen después van al mismo digitalizador.
            if (stored is not null && owned.Count == entries.Count && stored.AssignedUserId != userId)
            {
                stored.AssignedUserId = userId;
                stored.AssignedAt = now;
            }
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
        if (results.Any(outcome => outcome.Status == "assigned")) await WorkStateSync.RunAsync(db, cancellationToken);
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
            .Where(entry => boxNames.Contains(entry.Box!.Code.Trim()))
            .ToListAsync(cancellationToken);
        var emptyBoxes = boxNames.Length == 0 ? [] : await db.EmptyBoxes()
            .Where(box => boxNames.Contains(box.Code.Trim())).ToListAsync(cancellationToken);
        var users = await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive
                && !user.IsSuperAdmin && (membership.Role == "user" || membership.Role == "operator")
            select new { user.Id, user.Username }).ToListAsync(cancellationToken);
        var emptyAccepted = new List<(ProductionBox Box, int UserId)>();
        var claimedIds = new HashSet<long>();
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
                ? users.FirstOrDefault(user => user.Username.Equals(userText, StringComparison.OrdinalIgnoreCase))
                    ?? (int.TryParse(userText, out var id) ? users.FirstOrDefault(user => user.Id == id) : null)
                : null;
            if (error is null && destination is null) error = "El usuario no está activo como Digitalizador en esta empresa.";

            var inBox = entries.Where(entry => entry.ProcessingBox.Trim().Equals(row.Box.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            var emptyBox = error is null && inBox.Count == 0 && string.IsNullOrWhiteSpace(row.Id)
                ? emptyBoxes.FirstOrDefault(box => box.Code.Trim().Equals(row.Box.Trim(), StringComparison.OrdinalIgnoreCase)) : null;
            if (emptyBox is not null)
            {
                if (coordinatorScope is int boxScope && emptyBox.CoordinatorUserId != boxScope)
                    errors.Add(new(row.RowNumber, row.Id, "La caja no está asignada a tu coordinación."));
                else emptyAccepted.Add((emptyBox, destination!.Id));
                continue;
            }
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
            if (targets.Any(entry => claimedIds.Contains(entry.RecordId)))
            {
                var overlappingRows = accepted.Where(item => item.Entries.Any(previous =>
                    targets.Any(target => target.RecordId == previous.RecordId))).ToArray();
                foreach (var previous in overlappingRows)
                {
                    accepted.Remove(previous);
                    errors.Add(new(previous.Row.RowNumber, previous.Row.Id,
                        "La fila se solapa con otra asignación del archivo; ninguna de las filas solapadas se aplicó."));
                }
                foreach (var target in targets) claimedIds.Add(target.RecordId);
                errors.Add(new(row.RowNumber, row.Id,
                    "La fila se solapa con otra asignación del archivo; ninguna de las filas solapadas se aplicó."));
                continue;
            }
            foreach (var target in targets) claimedIds.Add(target.RecordId);
            accepted.Add((row, targets, destination!.Id));
        }

        var batch = new ProductionImport
        {
            EmpresaId = db.CurrentEmpresaId, Kind = "assignment", FileName = SafeImportFileName(fileName),
            ImportedAt = now, ImportedByUserId = changedByUserId, AcceptedRows = accepted.Count + emptyAccepted.Count,
            RejectedRows = errors.Count
        };
        // Cajas asignadas completas (sin ID): los expedientes que lleguen después van al mismo digitalizador.
        foreach (var (box, destinationId) in emptyAccepted.Concat(accepted
            .Where(item => string.IsNullOrWhiteSpace(item.Row.Id) && item.Entries[0].Box is not null)
            .Select(item => (Box: item.Entries[0].Box!, item.UserId))))
        {
            if (box.AssignedUserId == destinationId) continue;
            box.AssignedUserId = destinationId;
            box.AssignedAt = now;
        }
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        foreach (var (row, records, destinationId) in accepted)
        foreach (var entry in records)
        {
            if (entry.AssignedUserId == destinationId) continue;
            db.Events.Add(ProductionEvents.Assignment(entry, changedByUserId, destinationId, now,
                string.IsNullOrWhiteSpace(row.Observation) ? null : row.Observation.Trim()));
            entry.AssignedUserId = destinationId;
            entry.AssignedAt = now;
        }
        db.Imports.Add(batch);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            if (accepted.Count > 0) await WorkStateSync.RunAsync(db, cancellationToken);
            return new(accepted.Count + emptyAccepted.Count, errors.Count, errors);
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
            select new { user.Id, user.Username, user.FirstName, user.LastName, membership.Role }).ToListAsync(cancellationToken);
        return members.Where(member => RoleNames.IsAdministrator(member.Role))
            .OrderBy(member => member.Username, StringComparer.OrdinalIgnoreCase)
            .Select(member => new CoordinatorOption(member.Id, member.Username,
                UserNames.Display(member.Username, member.FirstName, member.LastName))).ToArray();
    }

    public async Task<IReadOnlyList<CoordinatorBoxAssignment>> GetCoordinatorBoxAssignmentsAsync(
        CoordinatorBoxAssignmentQuery query, CancellationToken cancellationToken)
    {
        var records = db.Entries.AsNoTracking().Where(entry => entry.Box!.Code.Trim() != "");
        if (!string.IsNullOrWhiteSpace(query.Query))
        {
            var term = query.Query.Trim();
            records = records.Where(entry => entry.Box!.Code.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(query.Leader))
        {
            var leader = query.Leader.Trim().ToUpper();
            records = records.Where(entry => entry.LeaderName.Trim().ToUpper() == leader);
        }
        var rows = await records.Select(entry => new
        {
            ProcessingBox = entry.Box!.Code, entry.LeaderName, entry.CoordinatorUserId, entry.CoordinatorAssignedAt,
            entry.AssignedUserId, entry.WorkStartedAt, entry.WorkCompletedAt
        }).ToListAsync(cancellationToken);
        var coordinatorIds = rows.Where(row => row.CoordinatorUserId != null).Select(row => row.CoordinatorUserId!.Value)
            .Distinct().ToArray();
        var empty = db.EmptyBoxes().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Query))
        {
            var term = query.Query.Trim();
            empty = empty.Where(box => box.Code.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(query.Leader))
        {
            var leader = query.Leader.Trim().ToUpper();
            empty = empty.Where(box => box.LeaderName.Trim().ToUpper() == leader);
        }
        var emptyRows = await empty.ToListAsync(cancellationToken);
        coordinatorIds = coordinatorIds.Concat(emptyRows.Where(box => box.CoordinatorUserId != null)
            .Select(box => box.CoordinatorUserId!.Value)).Distinct().ToArray();
        var names = coordinatorIds.Length == 0 ? new Dictionary<int, string>()
            : await db.Users.IgnoreQueryFilters().AsNoTracking().Where(user => coordinatorIds.Contains(user.Id))
                .ToDictionaryAsync(user => user.Id, user => user.DisplayName, cancellationToken);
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
        }).Concat(emptyRows.Select(box => new CoordinatorBoxAssignment(box.Code.Trim(), 0,
            box.LeaderName.Trim().Length > 0 ? [box.LeaderName.Trim()] : [], box.CoordinatorUserId,
            box.CoordinatorUserId is int owner ? names.GetValueOrDefault(owner) : null, box.CoordinatorAssignedAt, 0, 0, false)));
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
        var box = await db.Boxes.FirstOrDefaultAsync(item => item.Code.Trim() == boxCode, cancellationToken);
        if (box is null) return "unavailable";
        var entries = await db.Entries.Where(entry => entry.Box!.Code.Trim() == boxCode).ToListAsync(cancellationToken);
        // Quitar coordinador: por defecto se respetan los expedientes ya asignados a un digitalizador;
        // con removeQualityAssignments también se libera su asignación (salvo los ya iniciados o cerrados).
        var removing = coordinatorUserId is null;
        bool Keeps(ProductionEntry entry) => removing && entry.AssignedUserId is not null
            && (!removeQualityAssignments || entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null);
        var changing = entries.Where(entry => entry.CoordinatorUserId != coordinatorUserId && !Keeps(entry)).ToArray();
        // La caja guarda el líder operativo para los expedientes que todavía no han llegado.
        var boxChanges = box.CoordinatorUserId != coordinatorUserId
            && !(removing && box.AssignedUserId is not null && !removeQualityAssignments);
        // Al asignar un líder, el nombre en texto (leader_name) de la caja y de sus expedientes pasa al del líder
        // (su leader_key en empresa_usuario), para que los reportes y vistas que lo leen coincidan con la cuenta asignada.
        var leaderName = coordinatorUserId is int leaderId
            ? (await db.EmpresaUsuarios.AsNoTracking()
                .Where(item => item.EmpresaId == db.CurrentEmpresaId && item.UserId == leaderId)
                .Select(item => item.LeaderKey).FirstOrDefaultAsync(cancellationToken))?.Trim()
            : null;
        var syncName = !string.IsNullOrEmpty(leaderName);
        if (changing.Length == 0 && !boxChanges)
        {
            var namesDiffer = syncName && (box.LeaderName != leaderName || entries.Any(entry => entry.LeaderName != leaderName));
            if (!namesDiffer) return "unchanged";
            try
            {
                box.LeaderName = leaderName!;
                foreach (var entry in entries) entry.LeaderName = leaderName!;
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                return "conflict";
            }
            finally
            {
                foreach (var entry in entries) if (db.Entry(entry).State != EntityState.Detached) db.Entry(entry).State = EntityState.Detached;
            }
            return "unchanged";
        }
        var released = removing && removeQualityAssignments ? changing.Count(entry => entry.AssignedUserId is not null) : 0;
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        if (boxChanges)
        {
            if (removing && removeQualityAssignments)
            {
                box.AssignedUserId = null;
                box.AssignedAt = null;
            }
            box.CoordinatorUserId = coordinatorUserId;
            box.CoordinatorAssignedAt = coordinatorUserId is null ? null : now;
        }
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
        if (syncName)
        {
            box.LeaderName = leaderName!;
            foreach (var entry in entries) entry.LeaderName = leaderName!;
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            // Si los expedientes ya estaban así, solo se actualizó la caja para los que falten por llegar.
            if (changing.Length == 0 && entries.Count > 0)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return "unchanged";
            }
            var boxId = box.Id;
            db.Events.Add(ProductionEvents.ForAction(
                coordinatorUserId is null ? ProductionEventActions.CoordinatorUnassigned : ProductionEventActions.CoordinatorAssigned,
                changedByUserId, now, boxId: boxId, targetUserId: coordinatorUserId));
            if (released > 0)
                db.Events.Add(ProductionEvents.ForAction(ProductionEventActions.QualityUnassigned, changedByUserId, now,
                    boxId: boxId, text: released.ToString()));
            await db.SaveChangesAsync(cancellationToken);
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
        var boxNames = (await db.Boxes.AsNoTracking().Where(box => box.Code.Trim() != "")
            .Select(box => box.Code.Trim()).ToListAsync(cancellationToken))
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
            else if (box.Length is 0 or > 4000 || userText.Length is 0 or > 250) error = "Indica una Caja PROC y un líder operativo válidos.";
            else if (repeated.Contains(box)) error = "La caja aparece más de una vez en el archivo; ninguna de sus filas se aplicó.";
            else if (!boxNames.Contains(box)) error = "La caja no existe en esta empresa.";
            var destination = error is null
                ? coordinators.FirstOrDefault(user => user.Username.Equals(userText, StringComparison.OrdinalIgnoreCase))
                    ?? (int.TryParse(userText, out var id) ? coordinators.FirstOrDefault(user => user.UserId == id) : null)
                : null;
            if (error is null && destination is null) error = "El líder operativo no está activo con rol de Líder operativo en esta empresa.";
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

    public async Task<AssignmentImportSummary> ImportLoadedBoxesAsync(string fileName, IReadOnlyList<LoadedBoxRow> rows,
        int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var errors = new List<ImportRowError>();
        var warnings = new List<ImportRowError>();
        var boxNames = rows.Select(row => row.Box.Trim()).Where(box => box.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var entries = boxNames.Length == 0 ? [] : await db.Entries
            .Where(entry => boxNames.Contains(entry.Box!.Code.Trim()))
            .ToListAsync(cancellationToken);
        var boxes = boxNames.Length == 0 ? [] : await db.Boxes
            .Where(box => boxNames.Contains(box.Code.Trim())).ToListAsync(cancellationToken);
        // DOCUMENTO = username del digitalizador (la cédula); el líder operativo sale de la referencia de líder de su cuenta.
        var typists = await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive && !user.IsSuperAdmin
                && (membership.Role == "user" || membership.Role == "operator")
            select new { user.Id, user.Username }).ToListAsync(cancellationToken);
        var coordinators = await db.CoordinatorsByLeaderAsync(cancellationToken);
        var repeated = rows.GroupBy(row => row.Box.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var details = new List<LoadedBoxOutcome>(rows.Count);
        var missing = new Dictionary<string, (string Name, int Rows, HashSet<string> Boxes)>(StringComparer.OrdinalIgnoreCase);
        var accepted = 0;
        var assignedAny = false;

        foreach (var row in rows)
        {
            var box = row.Box.Trim();
            var document = row.Document.Trim();
            var leader = row.Leader.Trim();
            string? error = null;
            if (row.HasFormula) error = "No se admiten fórmulas; pega los valores antes de cargar el archivo.";
            else if (box.Length is 0 or > 50 || row.PysBox.Trim().Length == 0 || document.Length is 0 or > 250)
                error = "Indica Caja PROC, CAJA PYS y DOCUMENTO válidos.";
            else if (leader.Length > 200) error = "El líder no puede superar 200 caracteres.";
            else if (repeated.Contains(box)) error = "La caja aparece más de una vez en el archivo; ninguna de sus filas se aplicó.";
            var inBox = error is null
                ? entries.Where(entry => entry.ProcessingBox.Trim().Equals(box, StringComparison.OrdinalIgnoreCase)).ToList() : [];
            var stored = error is null
                ? boxes.FirstOrDefault(item => item.Code.Trim().Equals(box, StringComparison.OrdinalIgnoreCase)) : null;
            if (error is null && stored is null && inBox.Count == 0) error = "La caja no existe en esta empresa ni está en la planimetría.";
            var pys = inBox.Count > 0 ? inBox[0].PysBox : stored?.PysBox ?? "";
            if (error is null && !BoxCodes.SamePys(pys, row.PysBox))
                error = $"CAJA PYS no coincide: la caja {box} es la PYS {pys.Trim()}.";
            var typist = error is null
                ? typists.FirstOrDefault(member => member.Username.Trim().Equals(document, StringComparison.OrdinalIgnoreCase)) : null;
            if (error is null && typist is null)
            {
                error = $"No hay un digitalizador activo con documento {document}{(row.Name.Trim().Length > 0 ? $" ({row.Name.Trim()})" : "")}.";
                var known = missing.GetValueOrDefault(document, (row.Name.Trim(), 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
                known.Item3.Add(box);
                missing[document] = (known.Item1, known.Item2 + 1, known.Item3);
            }
            if (error is not null)
            {
                errors.Add(new(row.RowNumber, null, error));
                details.Add(new(row.RowNumber, box, row.PysBox.Trim(), document, row.Name.Trim(), leader, "Rechazada", error));
                continue;
            }

            int? coordinatorId = leader.Length > 0 && coordinators.TryGetValue(leader.ToUpperInvariant(), out var found) ? found : null;
            int assigned = 0, otherUser = 0, leaderSet = 0, otherLeader = 0, coordinatorSet = 0, otherCoordinator = 0;
            foreach (var entry in inBox)
            {
                if (entry.AssignedUserId is null)
                {
                    db.Events.Add(ProductionEvents.Assignment(entry, changedByUserId, typist!.Id, now));
                    entry.AssignedUserId = typist.Id;
                    entry.AssignedAt = now;
                    assigned++;
                }
                else if (entry.AssignedUserId != typist!.Id) otherUser++;

                if (leader.Length > 0)
                {
                    if (entry.LeaderName.Trim().Length == 0) { entry.LeaderName = leader; leaderSet++; }
                    else if (!entry.LeaderName.Trim().Equals(leader, StringComparison.OrdinalIgnoreCase)) otherLeader++;
                }
                if (coordinatorId is int coordinator)
                {
                    if (entry.CoordinatorUserId is null)
                    {
                        entry.CoordinatorUserId = coordinator;
                        entry.CoordinatorAssignedAt = now;
                        entry.CoordinatorAssignedByUserId = changedByUserId;
                        coordinatorSet++;
                    }
                    else if (entry.CoordinatorUserId != coordinator) otherCoordinator++;
                }
            }
            // La caja guarda lo mismo (solo vacíos) para los expedientes que todavía no han llegado.
            var boxChanged = false;
            var boxCoordinated = false;
            var notes = new List<string>();
            if (stored is not null)
            {
                if (stored.AssignedUserId is null)
                {
                    stored.AssignedUserId = typist!.Id;
                    stored.AssignedAt = now;
                    boxChanged = true;
                }
                else if (inBox.Count == 0 && stored.AssignedUserId != typist!.Id) notes.Add("la caja ya tenía otro usuario y se conservó");
                if (leader.Length > 0)
                {
                    if (stored.LeaderName.Trim().Length == 0) { stored.LeaderName = leader; boxChanged = true; }
                    else if (inBox.Count == 0 && !stored.LeaderName.Trim().Equals(leader, StringComparison.OrdinalIgnoreCase))
                        notes.Add("la caja ya tenía otro líder y se conservó");
                }
                if (coordinatorId is int boxCoordinator)
                {
                    if (stored.CoordinatorUserId is null)
                    {
                        stored.CoordinatorUserId = boxCoordinator;
                        stored.CoordinatorAssignedAt = now;
                        boxChanged = boxCoordinated = true;
                    }
                    else if (inBox.Count == 0 && stored.CoordinatorUserId != boxCoordinator)
                        notes.Add("la caja ya tenía otro líder operativo y se conservó");
                }
                if (coordinatorSet > 0 || boxCoordinated)
                    db.Events.Add(ProductionEvents.ForAction(ProductionEventActions.CoordinatorAssigned, changedByUserId, now,
                        boxId: stored.Id, targetUserId: coordinatorId));
            }
            assignedAny |= assigned > 0;
            accepted++;

            if (otherUser > 0) notes.Add($"{otherUser} expedientes ya tenían otro usuario y no se tocaron");
            if (otherLeader > 0) notes.Add($"{otherLeader} expedientes ya tenían otro líder y no se tocaron");
            if (otherCoordinator > 0) notes.Add($"la caja ya tiene otro líder operativo en {otherCoordinator} expedientes");
            if (leader.Length > 0 && coordinatorId is null)
                notes.Add($"«{leader}» no tiene cuenta de líder operativo (créala en «Referencias de líderes del Excel»); solo se guardó como texto");
            var changed = assigned > 0 || leaderSet > 0 || coordinatorSet > 0 || boxChanged && inBox.Count == 0;
            if (!changed) notes.Add("sin cambios: la caja ya tenía todo asignado");
            if (notes.Count > 0) warnings.Add(new(row.RowNumber, null, $"Caja {box}: {string.Join("; ", notes)}."));
            var summary = inBox.Count == 0
                ? "Caja sin anexos: la asignación queda en la caja para los expedientes que lleguen"
                : $"{assigned} de {inBox.Count} expedientes asignados a {document}";
            details.Add(new(row.RowNumber, box, row.PysBox.Trim(), document, row.Name.Trim(), leader,
                changed ? "Asignada" : "Sin cambios",
                $"{summary}{(notes.Count > 0 ? "; " + string.Join("; ", notes) : "")}",
                assigned, leaderSet, coordinatorSet));
        }

        var batch = new ProductionImport
        {
            EmpresaId = db.CurrentEmpresaId, Kind = "loaded", FileName = SafeImportFileName(fileName),
            ImportedAt = now, ImportedByUserId = changedByUserId, AcceptedRows = accepted, RejectedRows = errors.Count
        };
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        db.Imports.Add(batch);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
                await transaction.DisposeAsync();
            }
            db.ChangeTracker.Clear();
            return new(0, rows.Count, [new ImportRowError(0, null,
                "Conflicto de concurrencia: no se aplicó ninguna fila. Actualiza y vuelve a cargar el archivo.")], []);
        }
        // Los expedientes asignados con evidencia COMPLETED pasan a contar como completados de ese usuario.
        if (assignedAny) await WorkStateSync.RunAsync(db, cancellationToken);
        return new(accepted, errors.Count, errors, warnings, details,
            missing.Select(item => new MissingUser(item.Key, item.Value.Name, item.Value.Rows, item.Value.Boxes.Order().ToArray()))
                .OrderBy(item => item.Document, StringComparer.Ordinal).ToArray());
    }

    public async Task<IReadOnlySet<string>> GetTypistUsernamesAsync(CancellationToken cancellationToken)
    {
        var names = await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive && !user.IsSuperAdmin
                && (membership.Role == "user" || membership.Role == "operator")
            select user.Username).ToListAsync(cancellationToken);
        return names.Select(name => name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string SafeImportFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        return name.Length <= 260 ? name : name[..260];
    }
}
