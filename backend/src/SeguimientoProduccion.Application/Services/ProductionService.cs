using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Application.Services;

public sealed class ProductionService(IProductionRepository repository, TimeProvider clock)
{
    private const int MaximumImportRows = 10_000;
    private const int MaximumTextLength = 4_000;

    public async Task<ImportSummary> ImportInventoryAsync(
        string fileName, IReadOnlyList<ProductionSpreadsheetRow> rows, Actor actor, CancellationToken cancellationToken)
    {
        var errors = new List<ImportRowError>();
        if (rows.Count > MaximumImportRows)
            return FailedImport("Inventario", rows.Count, [new ImportRowError(0, null, $"El archivo supera el límite de {MaximumImportRows} filas.")]);

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var id = row.Id.Trim();
            if (id.Length == 0) errors.Add(new(row.RowNumber, row.Id, "El campo ID es obligatorio."));
            else if (id.Length > 250) errors.Add(new(row.RowNumber, id, "El campo ID no puede superar 250 caracteres."));
            else if (!ids.Add(id)) errors.Add(new(row.RowNumber, id, "El ID está repetido en el archivo."));
            if (Fields(row).Any(value => value.Length > MaximumTextLength))
                errors.Add(new(row.RowNumber, id, $"Ningún campo puede superar {MaximumTextLength} caracteres."));
        }

        if (errors.Count == 0 && ids.Count > 0)
        {
            var existing = await repository.FindExistingEntryIdsAsync(ids, cancellationToken);
            errors.AddRange(rows.Where(row => existing.Contains(row.Id.Trim()))
                .Select(row => new ImportRowError(row.RowNumber, row.Id.Trim(), "El ID ya existe en el inventario.")));
        }

        if (errors.Count > 0) return FailedImport("Inventario", rows.Count, errors);

        var now = clock.GetUtcNow();
        var batch = new ProductionImport
        {
            Kind = "Inventory", FileName = SafeFileName(fileName), ImportedAt = now,
            ImportedByUserId = actor.UserId, AcceptedRows = rows.Count
        };
        var leaderMappings = await repository.GetLeaderMappingsAsync(cancellationToken);
        var activeTenantUserIds = (await repository.GetUsersAsync(cancellationToken))
            .Where(user => user.IsActive).Select(user => user.Id).ToHashSet();
        var byLeader = leaderMappings.Where(mapping => activeTenantUserIds.Contains(mapping.UserId))
            .ToDictionary(mapping => mapping.LeaderKey, mapping => mapping.UserId, StringComparer.OrdinalIgnoreCase);
        var entries = rows.Select(row => new ProductionEntry
        {
            Id = row.Id.Trim(), ReceptionDateRaw = row.ReceptionDate.Trim(), ReceptionDate = ParseFullDate(row.ReceptionDate),
            PysBox = row.PysBox, ProcessingBox = row.ProcessingBox, SeriesOrSubseries = row.SeriesOrSubseries,
            StorageUnit = row.StorageUnit, Type = row.Type, Number = row.Number, Observations = row.Observations,
            Additional = row.Additional, LeaderName = row.Leader,
            AssignedUserId = byLeader.TryGetValue(NormalizeLeader(row.Leader), out var userId) ? userId : null,
            AssignedAt = byLeader.ContainsKey(NormalizeLeader(row.Leader)) ? now : null,
            ImportedAt = now, ImportedByUserId = actor.UserId, ImportBatchId = batch.Id
        }).ToArray();
        try { await repository.SaveInventoryImportAsync(batch, entries, cancellationToken); }
        catch (DuplicateInventoryIdException ex)
        {
            return FailedImport("Inventario", rows.Count, [new ImportRowError(0, null, ex.Message)]);
        }
        return new(true, "Inventario", rows.Count, rows.Count, 0, []);
    }

    public async Task<ServiceResult<string>> CreateInventoryRecordAsync(ProductionSpreadsheetRow row, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!actor.IsAdministrator || actor.IsSuperAdmin || actor.EmpresaId <= 0)
            return ServiceResult<string>.Fail("No tienes permiso para crear registros en este proyecto.", 403);
        var id = row.Id.Trim();
        if (id.Length is 0 or > 250 || Fields(row).Any(value => value.Length > MaximumTextLength))
            return ServiceResult<string>.Fail("Revisa el ID y la longitud de los campos.", 400);

        var result = await ImportInventoryAsync("Registro manual", [row], actor, cancellationToken);
        return result.Succeeded ? ServiceResult<string>.Ok(id) :
            ServiceResult<string>.Fail(result.Errors[0].Message, 409);
    }

    public async Task<ImportSummary> ImportObservationsAsync(
        string fileName, IReadOnlyList<ObservationSpreadsheetRow> rows, Actor actor, CancellationToken cancellationToken)
    {
        if (rows.Count > MaximumImportRows)
            return FailedImport("Observaciones", rows.Count, [new ImportRowError(0, null, $"El archivo supera el límite de {MaximumImportRows} filas.")]);

        var errors = new List<ImportRowError>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (row.HasFormula) errors.Add(new(row.RowNumber, row.Id, "No se admiten fórmulas; pega los valores antes de cargar el archivo."));
            if (string.IsNullOrWhiteSpace(row.Id)) errors.Add(new(row.RowNumber, row.Id, "El campo ID es obligatorio."));
            if (row.Id.Trim().Length > 250) errors.Add(new(row.RowNumber, row.Id, "El campo ID no puede superar 250 caracteres."));
            else if (!string.IsNullOrWhiteSpace(row.Id) && !seenIds.Add(row.Id.Trim()))
                errors.Add(new(row.RowNumber, row.Id.Trim(), "El ID está repetido en el archivo."));
            if (row.Observation.Length > MaximumTextLength) errors.Add(new(row.RowNumber, row.Id, $"La observación no puede superar {MaximumTextLength} caracteres."));
        }
        var validIds = rows.Where(row => !string.IsNullOrWhiteSpace(row.Id) && row.Id.Trim().Length <= 250)
            .Select(row => row.Id.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var existing = validIds.Length == 0 ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : await repository.FindExistingEntryIdsAsync(validIds, cancellationToken);
        var existingEntries = validIds.Length == 0 ? [] : await repository.FindEntriesAsync(validIds, cancellationToken);
        var entriesById = existingEntries.ToDictionary(entry => entry.Id, StringComparer.OrdinalIgnoreCase);
        var scope = await GetScopeAsync(actor, cancellationToken);
        foreach (var row in rows.Where(row => !string.IsNullOrWhiteSpace(row.Id) && existing.Contains(row.Id.Trim())))
        {
            var id = row.Id.Trim();
            if (entriesById.TryGetValue(id, out var entry) && !CanSee(entry, actor, scope))
                errors.Add(new(row.RowNumber, id, "No tienes permiso para registrar observaciones en este ID."));
            if (string.IsNullOrWhiteSpace(row.Observation))
                errors.Add(new(row.RowNumber, id, "Agrega una observacion para un ID existente."));
        }

        var badRows = errors.Select(error => error.RowNumber).ToHashSet();
        var accepted = rows.Where(row => !badRows.Contains(row.RowNumber)).ToArray();
        var rejectedCount = badRows.Count;
        if (accepted.Length > 0)
        {
            var now = clock.GetUtcNow();
            var batch = new ProductionImport
            {
                Kind = "Observations", FileName = SafeFileName(fileName), ImportedAt = now,
                ImportedByUserId = actor.UserId, AcceptedRows = accepted.Length, RejectedRows = rejectedCount
            };
            var notes = accepted.Select(row => new ProductionNote
            {
                ReferenceId = row.Id.Trim(), Kind = existing.Contains(row.Id.Trim()) ? "Observation" : "Missing",
                Text = row.Observation.Trim(), CreatedByUserId = actor.UserId, CreatedAt = now
            }).ToArray();
            await repository.SaveNotesImportAsync(batch, notes, cancellationToken);
        }
        return new(errors.Count == 0, "Observaciones", rows.Count, accepted.Length, rejectedCount, errors,
            accepted.Select(row => row.Id.Trim()).Where(id => !existing.Contains(id)).ToArray());
    }

    public async Task<ServiceResult<RecordLookup>> FindByIdAsync(string id, Actor actor, CancellationToken cancellationToken,
        bool includeAudit = true)
    {
        id = id.Trim();
        var record = await repository.FindEntryAsync(id, cancellationToken, includeEvidence: includeAudit);
        var scope = await GetScopeAsync(actor, cancellationToken);
        if (record is not null && !CanSee(record, actor, scope)) return ServiceResult<RecordLookup>.Fail("No tienes acceso a este registro.", 403);
        var notes = await repository.GetNotesAsync(id, scope, actor.IsAdministrator, cancellationToken);
        if (record is null && notes.Count == 0 && !actor.IsAdministrator)
            return ServiceResult<RecordLookup>.Ok(new(false, null, []));
        var audit = includeAudit && record is not null ? await GetInventoryFileDetailAsync(record, cancellationToken) : null;
        return ServiceResult<RecordLookup>.Ok(new(record is not null, record, notes, audit));
    }

    public async Task<ServiceResult<IReadOnlyList<ProductionEntry>>> SearchAsync(ProductionSearch search, Actor actor, CancellationToken cancellationToken)
    {
        var scope = await GetScopeAsync(actor, cancellationToken);
        if (search.UserId is not null && !actor.IsAdministrator && !scope.Contains(search.UserId.Value))
            return ServiceResult<IReadOnlyList<ProductionEntry>>.Fail("No tienes permiso para consultar esa persona.", 403);
        if (search.From is not null && search.To is not null && search.From > search.To)
            return ServiceResult<IReadOnlyList<ProductionEntry>>.Fail("La fecha inicial debe ser anterior a la fecha final.", 400);
        var (fromUtc, toUtc) = DateRange(search.From, search.To);
        var rows = await repository.SearchEntriesAsync(search.Query?.Trim(), search.UserId, scope, actor.IsAdministrator,
            actor.IsAdministrator, fromUtc, toUtc, Math.Clamp(search.Take, 1, 500), cancellationToken);
        return ServiceResult<IReadOnlyList<ProductionEntry>>.Ok(rows);
    }

    public async Task<ServiceResult<ProductionInventoryBoxPage>> GetInventoryBoxesAsync(
        ProductionSearch search, int page, int pageSize, Actor actor, CancellationToken cancellationToken)
    {
        var scope = await GetScopeAsync(actor, cancellationToken);
        if (search.UserId is not null && !actor.IsAdministrator && !scope.Contains(search.UserId.Value))
            return ServiceResult<ProductionInventoryBoxPage>.Fail("No tienes permiso para consultar esa persona.", 403);
        if (search.From is not null && search.To is not null && search.From > search.To)
            return ServiceResult<ProductionInventoryBoxPage>.Fail("La fecha inicial debe ser anterior a la final.", 400);
        var (fromUtc, toUtc) = DateRange(search.From, search.To);
        pageSize = Math.Clamp(pageSize, 1, 50);
        page = Math.Max(1, page);
        var (items, total) = await repository.GetInventoryBoxesAsync(search.Query?.Trim(), search.UserId, scope,
            actor.IsAdministrator, actor.IsAdministrator, fromUtc, toUtc, page, pageSize, cancellationToken);
        return ServiceResult<ProductionInventoryBoxPage>.Ok(new(items, page, pageSize, total));
    }

    public async Task<ProductionInventoryRecordPage> GetInventoryRecordsAsync(ProductionInventoryFilters filters, int page, Actor actor,
        CancellationToken cancellationToken)
    {
        const int pageSize = 10;
        page = Math.Clamp(page, 1, int.MaxValue / pageSize);
        var scope = await GetScopeAsync(actor, cancellationToken);
        var (items, total) = await repository.GetInventoryRecordsAsync(filters, scope, actor.IsAdministrator, page, pageSize,
            cancellationToken);
        return new(items, page, pageSize, total);
    }

    public async Task<ServiceResult<IReadOnlyList<ProductionInventoryFile>>> GetInventoryStatusesAsync(
        IReadOnlyCollection<string> ids, Actor actor, CancellationToken cancellationToken)
    {
        if (ids.Count is 0 or > 25 || ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Trim().Length > 250))
            return ServiceResult<IReadOnlyList<ProductionInventoryFile>>.Fail("Indica entre 1 y 25 IDs válidos.", 400);
        var scope = await GetScopeAsync(actor, cancellationToken);
        var entries = await repository.FindEntriesAsync(ids.Select(id => id.Trim()), cancellationToken, includeEvidence: true);
        var visible = entries.Where(entry => CanSee(entry, actor, scope)).ToArray();
        var files = await GetInventoryFileSummariesAsync(visible, cancellationToken);
        return ServiceResult<IReadOnlyList<ProductionInventoryFile>>.Ok(files);
    }

    public async Task<ServiceResult<ProductionInventoryFilePage>> GetInventoryFilesAsync(
        string processingBox, ProductionSearch search, int page, int pageSize, Actor actor, CancellationToken cancellationToken,
        string? focusId = null)
    {
        if (processingBox.Length > MaximumTextLength)
            return ServiceResult<ProductionInventoryFilePage>.Fail("La caja no puede superar 4000 caracteres.", 400);
        if (focusId?.Length > 250)
            return ServiceResult<ProductionInventoryFilePage>.Fail("El ID no puede superar 250 caracteres.", 400);
        var scope = await GetScopeAsync(actor, cancellationToken);
        if (search.UserId is not null && !actor.IsAdministrator && !scope.Contains(search.UserId.Value))
            return ServiceResult<ProductionInventoryFilePage>.Fail("No tienes permiso para consultar esa persona.", 403);
        if (search.From is not null && search.To is not null && search.From > search.To)
            return ServiceResult<ProductionInventoryFilePage>.Fail("La fecha inicial debe ser anterior a la final.", 400);
        var (fromUtc, toUtc) = DateRange(search.From, search.To);
        pageSize = Math.Clamp(pageSize, 1, 100);
        page = Math.Max(1, page);
        var (rows, total) = await repository.GetInventoryEntriesForBoxAsync(processingBox, search.Query?.Trim(),
            search.UserId, scope, actor.IsAdministrator, actor.IsAdministrator, fromUtc, toUtc, page, pageSize,
            cancellationToken);
        var files = await GetInventoryFileSummariesAsync(rows, cancellationToken, focusId);
        return ServiceResult<ProductionInventoryFilePage>.Ok(new(files, page, pageSize, total));
    }

    private async Task<ProductionInventoryFile[]> GetInventoryFileSummariesAsync(IReadOnlyCollection<ProductionEntry> rows,
        CancellationToken cancellationToken, string? focusId = null)
    {
        var auditFiles = await GetMatchedAuditFilesAsync(rows, cancellationToken);
        return rows.Select(entry =>
        {
            var auditFile = auditFiles.GetValueOrDefault(entry.Id);
            return new ProductionInventoryFile(entry.Id, auditFile?.FileName, auditFile?.Pages, auditFile?.Status,
                entry.AssignedUserId, entry.Status, entry.Id == focusId ? entry.Evidence : null);
        }).ToArray();
    }

    public async Task<ServiceResult<ProductionInventoryFileDetail>> GetInventoryFilePagesAsync(
        string id, Actor actor, CancellationToken cancellationToken)
    {
        var record = await repository.FindEntryAsync(id, cancellationToken);
        if (record is null) return ServiceResult<ProductionInventoryFileDetail>.Fail("El archivo no existe en el inventario.", 404);
        var scope = await GetScopeAsync(actor, cancellationToken);
        if (!CanSee(record, actor, scope)) return ServiceResult<ProductionInventoryFileDetail>.Fail("No tienes acceso a este archivo.", 403);
        return ServiceResult<ProductionInventoryFileDetail>.Ok(await GetInventoryFileDetailAsync(record, cancellationToken));
    }

    private async Task<ProductionInventoryFileDetail> GetInventoryFileDetailAsync(ProductionEntry record, CancellationToken cancellationToken)
    {
        var auditFiles = await GetMatchedAuditFilesAsync([record], cancellationToken);
        var auditFile = auditFiles.GetValueOrDefault(record.Id);
        if (auditFile is null)
            return new(record.Id, null, null, null, []);
        var pages = await repository.GetInventoryPageStatusesAsync(auditFile.ResultId, auditFile.FileId,
            auditFile.Pages, cancellationToken);
        return new(record.Id, auditFile.FileName, auditFile.Pages, auditFile.Status, pages);
    }

    private async Task<Dictionary<string, ProductionInventoryAuditFile>> GetMatchedAuditFilesAsync(
        IReadOnlyCollection<ProductionEntry> entries, CancellationToken cancellationToken)
    {
        var resultIds = entries.Where(entry => entry.Evidence is not null).Select(entry => entry.Evidence!.ResultId).Distinct().ToArray();
        var auditFiles = await repository.GetInventoryAuditFilesAsync(resultIds, cancellationToken);
        var byResult = auditFiles.GroupBy(file => file.ResultId).ToDictionary(group => group.Key, group => group.ToArray());
        var matches = new Dictionary<string, ProductionInventoryAuditFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry.Evidence is null || !byResult.TryGetValue(entry.Evidence.ResultId, out var candidates)) continue;
            var match = candidates.Where(file => AuditFileKey(file.FileName).Equals(entry.Id, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(file => file.FileId).FirstOrDefault();
            if (match is not null) matches[entry.Id] = match;
        }
        return matches;
    }


    private static string AuditFileKey(string fileName)
    {
        var name = fileName.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        var extension = Path.GetExtension(name);
        if (extension.Length > 0) name = name[..^extension.Length];
        return Regex.Replace(name, "_[0-9]{8}_[0-9]{6}.*$", "", RegexOptions.CultureInvariant).Trim();
    }

    public async Task<ServiceResult<ProductionNote>> AddNoteAsync(
        string id, string kind, string text, Actor actor, CancellationToken cancellationToken)
    {
        id = id.Trim(); text = text.Trim();
        if (id.Length == 0 || id.Length > 250) return ServiceResult<ProductionNote>.Fail("El ID es obligatorio y debe tener máximo 250 caracteres.", 400);
        if (!kind.Equals("Missing", StringComparison.OrdinalIgnoreCase) && !kind.Equals("Observation", StringComparison.OrdinalIgnoreCase))
            return ServiceResult<ProductionNote>.Fail("El tipo debe ser Missing u Observation.", 400);
        if (text.Length > MaximumTextLength) return ServiceResult<ProductionNote>.Fail("La observación supera el máximo permitido.", 400);
        var record = await repository.FindEntryAsync(id, cancellationToken);
        var scope = await GetScopeAsync(actor, cancellationToken);
        if (record is not null && !CanSee(record, actor, scope)) return ServiceResult<ProductionNote>.Fail("No tienes acceso a este registro.", 403);
        if (kind.Equals("Missing", StringComparison.OrdinalIgnoreCase) && record is not null)
            return ServiceResult<ProductionNote>.Fail("El ID ya está en el inventario; registra una observación.", 409);
        if (text.Length == 0 && !kind.Equals("Missing", StringComparison.OrdinalIgnoreCase))
            return ServiceResult<ProductionNote>.Fail("La observación no puede estar vacía.", 400);
        var note = new ProductionNote
        {
            ReferenceId = id, Kind = kind.Equals("Missing", StringComparison.OrdinalIgnoreCase) ? "Missing" : "Observation",
            Text = text, CreatedByUserId = actor.UserId, CreatedAt = clock.GetUtcNow()
        };
        await repository.SaveNoteAsync(note, cancellationToken);
        return ServiceResult<ProductionNote>.Ok(note);
    }

    public async Task<ServiceResult<DashboardMetrics>> GetDashboardAsync(
        int? userId, DateOnly? from, DateOnly? to, Actor actor, CancellationToken cancellationToken,
        string? status = null, int page = 1)
    {
        if (status is not (null or "all" or "completed" or "in-progress" or "pending" or "loads") || page < 1)
            return ServiceResult<DashboardMetrics>.Fail("El filtro de estado o la página no es válido.", 400);

        var scope = await GetScopeAsync(actor, cancellationToken);
        if (userId is not null && !actor.IsAdministrator && !scope.Contains(userId.Value))
            return ServiceResult<DashboardMetrics>.Fail("No tienes permiso para consultar las métricas de esa persona.", 403);
        if (from is not null && to is not null && from > to)
            return ServiceResult<DashboardMetrics>.Fail("La fecha inicial debe ser anterior a la fecha final.", 400);
        var (fromUtc, toUtc) = DateRange(from, to);
        var records = await repository.GetDashboardEntriesAsync(scope, actor.IsAdministrator, userId, fromUtc, toUtc, cancellationToken);
        var users = await repository.GetUsersAsync(cancellationToken);
        var userNames = users.ToDictionary(user => user.Id, user => user.Username);
        bool Visible(int? id) => (userId is null || id == userId)
            && (actor.IsAdministrator || id is int person && scope.Contains(person));
        var assigned = records.Where(record => Visible(record.AssignedUserId)).ToArray();
        var loadedRecords = records.Where(record => record.Evidence is { Status: "COMPLETED" } evidence && Visible(evidence.UserId))
            .DistinctBy(record => (record.EmpresaId, record.Evidence!.MatchType,
                Reference: record.Evidence.MatchType == "Caja PROC" ? record.ProcessingBox.Trim() : record.Id))
            .ToArray();
        var loads = loadedRecords.Select(record => record.Evidence!).ToArray();
        var bogota = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "SA Pacific Standard Time" : "America/Bogota");
        var timeline = loads.GroupBy(load => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(load.RecordedAt, bogota).DateTime))
            .OrderBy(group => group.Key).Select(group => new DailyProduction(group.Key, group.Count())).ToArray();
        var tasksByOwner = assigned.ToLookup(record => record.AssignedUserId);
        var loadsByAuthor = loads.ToLookup(load => (int?)load.UserId);
        var people = tasksByOwner.Select(group => group.Key).Union(loadsByAuthor.Select(group => group.Key))
            .Select(id =>
            {
                var tasks = tasksByOwner[id];
                var name = id.HasValue ? userNames.GetValueOrDefault(id.Value)
                    ?? loadsByAuthor[id].FirstOrDefault()?.Username ?? $"Cuenta {id}" : "Sin asignar";
                return new PersonProduction(id, name, tasks.Count(), tasks.Count(record => record.Evidence?.Status == "COMPLETED"),
                    tasks.Count(record => record.Evidence is { Status: "COMPLETED" } load && load.UserId == id
                        && load.RecordedAt >= record.AssignedAt), loadsByAuthor[id].Count());
            }).OrderByDescending(person => person.Loads).ThenBy(person => person.Person).ToArray();
        var completed = assigned.Where(record => record.Evidence?.Status == "COMPLETED").ToArray();
        var pending = assigned.Where(record => record.Evidence?.Status != "COMPLETED").ToArray();
        var inProgress = pending.Where(record => record.Status == "Carga en curso").ToArray();

        var details = status switch
        {
            "all" => assigned,
            "completed" => completed,
            "pending" => pending,
            "in-progress" => inProgress,
            "loads" => loadedRecords,
            _ => null
        };

        DashboardRecordPage? resultPage = null;
        if (details is not null)
        {
            const int pageSize = 25;
            page = Math.Min(page, Math.Max(1, (details.Length - 1) / pageSize + 1));
            var pageRecords = details.OrderBy(record => record.Id, StringComparer.Ordinal)
                .Skip((page - 1) * pageSize).Take(pageSize).ToArray();
            var resultIds = pageRecords.Where(record => record.Evidence is not null)
                .Select(record => record.Evidence!.ResultId).Distinct().ToArray();
            var progress = (await repository.GetDashboardLoadProgressAsync(resultIds, cancellationToken))
                .ToDictionary(item => item.ResultId);
            var rows = pageRecords.Select(record =>
                {
                    var evidence = record.Evidence;
                    var reference = status == "loads" && evidence?.MatchType == "Caja PROC"
                        ? record.ProcessingBox.Trim() : record.Id;
                    var owner = status != "loads" && record.AssignedUserId is int id
                        ? userNames.GetValueOrDefault(id, $"Cuenta {id}") : null;
                    return new DashboardRecord(reference, record.ProcessingBox, owner,
                        status == "loads" ? "Cargada" : record.Status,
                        evidence is null ? null : evidence.Username ?? $"Cuenta {evidence.UserId}", evidence?.RecordedAt, evidence is null ? null : progress.GetValueOrDefault(evidence.ResultId));
                }).ToArray();
            resultPage = new(rows, page, pageSize, details.Length);
        }

        return ServiceResult<DashboardMetrics>.Ok(new(assigned.Length, pending.Length, inProgress.Length, completed.Length,
            assigned.Count(record => record.ReceptionDate is null), loads.Length, timeline, people, resultPage));
    }

    public async Task<ServiceResult<IReadOnlyList<AppUser>>> GetVisiblePeopleAsync(Actor actor, CancellationToken cancellationToken,
        bool includeInactive = false)
    {
        var users = await repository.GetUsersAsync(cancellationToken);
        var eligible = includeInactive ? users : users.Where(user => user.IsActive).ToArray();
        if (actor.IsAdministrator) return ServiceResult<IReadOnlyList<AppUser>>.Ok(eligible);
        var scope = await GetScopeAsync(actor, cancellationToken);
        return ServiceResult<IReadOnlyList<AppUser>>.Ok(eligible.Where(user => scope.Contains(user.Id)).ToArray());
    }

    public async Task<ServiceResult<IReadOnlyList<LeaderUserMapping>>> GetLeaderMappingsAsync(Actor actor, CancellationToken cancellationToken) =>
        actor.IsAdministrator
            ? ServiceResult<IReadOnlyList<LeaderUserMapping>>.Ok(await repository.GetLeaderMappingsAsync(cancellationToken))
            : ServiceResult<IReadOnlyList<LeaderUserMapping>>.Fail("Solo un administrador puede gestionar los líderes.", 403);

    public async Task<ServiceResult<LeaderUserMapping>> SaveLeaderMappingAsync(
        string leader, int userId, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsAdministrator) return ServiceResult<LeaderUserMapping>.Fail("Solo un administrador puede asignar líderes.", 403);
        var users = await repository.GetUsersAsync(cancellationToken);
        if (!users.Any(user => user.Id == userId && user.IsActive)) return ServiceResult<LeaderUserMapping>.Fail("La cuenta seleccionada no existe o está inactiva.", 404);
        var key = NormalizeLeader(leader);
        if (key.Length == 0) return ServiceResult<LeaderUserMapping>.Fail("El nombre del líder es obligatorio.", 400);
        if (key.Length > 250) return ServiceResult<LeaderUserMapping>.Fail("El nombre del líder supera 250 caracteres.", 400);
        var mapping = new LeaderUserMapping { LeaderKey = key, LeaderName = leader.Trim(), UserId = userId };
        await repository.SaveLeaderMappingAsync(mapping, cancellationToken);
        return ServiceResult<LeaderUserMapping>.Ok(mapping);
    }

    public async Task<ServiceResult<LeaderMappingImpact>> PreviewLeaderMappingAsync(
        string leader, int userId, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsAdministrator) return ServiceResult<LeaderMappingImpact>.Fail("Solo un administrador puede previsualizar mapeos.", 403);
        if (!(await repository.GetUsersAsync(cancellationToken)).Any(user => user.Id == userId && user.IsActive))
            return ServiceResult<LeaderMappingImpact>.Fail("La cuenta seleccionada no existe o está inactiva.", 404);
        var key = NormalizeLeader(leader);
        if (key.Length == 0 || key.Length > 250)
            return ServiceResult<LeaderMappingImpact>.Fail("El nombre del líder debe tener entre 1 y 250 caracteres.", 400);
        return ServiceResult<LeaderMappingImpact>.Ok(await repository.PreviewLeaderMappingAsync(key, cancellationToken));
    }

    public async Task<ServiceResult<ProductionAssignmentPage>> GetAssignmentsAsync(
        string? query, string assignmentState, int? assignedUserId, int page, int pageSize, Actor actor,
        CancellationToken cancellationToken, long? idFrom = null, long? idTo = null, int? eligibleFor = null)
    {
        if (!actor.IsAdministrator) return ServiceResult<ProductionAssignmentPage>.Fail("Solo un administrador puede gestionar asignaciones.", 403);
        assignmentState = assignmentState.Trim().ToLowerInvariant();
        if (assignmentState is not ("all" or "assigned" or "unassigned"))
            return ServiceResult<ProductionAssignmentPage>.Fail("El filtro de asignación no es válido.", 400);
        if (page < 1 || pageSize < 1 || pageSize > 100 || (query?.Length ?? 0) > 250)
            return ServiceResult<ProductionAssignmentPage>.Fail("Los parámetros de consulta no son válidos.", 400);
        if (idFrom.HasValue != idTo.HasValue || idFrom < 0 || idFrom > idTo)
            return ServiceResult<ProductionAssignmentPage>.Fail("Indica un rango de IDs válido, de menor a mayor.", 400);
        if (assignedUserId is int id && !(await repository.GetUsersAsync(cancellationToken)).Any(user => user.Id == id && user.IsActive))
            return ServiceResult<ProductionAssignmentPage>.Fail("El responsable no está disponible en esta empresa.", 400);
        return ServiceResult<ProductionAssignmentPage>.Ok(await repository.GetAssignmentsAsync(
            new ProductionAssignmentQuery(query?.Trim(), assignmentState, assignedUserId, page, pageSize,
                idFrom, idTo, eligibleFor), cancellationToken));
    }

    public async Task<ServiceResult<AssignmentBatchResult>> AssignEntriesAsync(
        IReadOnlyList<string> ids, int userId, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsAdministrator) return ServiceResult<AssignmentBatchResult>.Fail("Solo un administrador puede reasignar producción.", 403);
        if (ids.Count is < 1 or > 100 || ids.Any(string.IsNullOrWhiteSpace))
            return ServiceResult<AssignmentBatchResult>.Fail("Selecciona entre 1 y 100 IDs válidos.", 400);
        var normalized = ids.Select(id => id.Trim()).ToArray();
        if (normalized.Any(id => id.Length > 250) || normalized.Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Length)
            return ServiceResult<AssignmentBatchResult>.Fail("Los IDs no deben repetirse y no pueden superar 250 caracteres.", 400);
        if (!(await repository.GetUsersAsync(cancellationToken)).Any(user => user.Id == userId && user.IsActive))
            return ServiceResult<AssignmentBatchResult>.Fail("La cuenta seleccionada no existe o está inactiva.", 404);
        return ServiceResult<AssignmentBatchResult>.Ok(await repository.AssignEntriesAsync(normalized, userId, cancellationToken));
    }

    public async Task<ServiceResult<bool>> AssignEntryAsync(string id, int userId, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsAdministrator) return ServiceResult<bool>.Fail("Solo un administrador puede reasignar Produccion.", 403);
        var users = await repository.GetUsersAsync(cancellationToken);
        if (!users.Any(user => user.Id == userId && user.IsActive))
            return ServiceResult<bool>.Fail("La cuenta seleccionada no existe o está inactiva.", 404);
        return await repository.AssignEntryAsync(id, userId, cancellationToken)
            ? ServiceResult<bool>.Ok(true) : ServiceResult<bool>.Fail("No se encontró el registro.", 404);
    }

    public async Task<ServiceResult<IReadOnlySet<int>>> GetManagerUsersAsync(int managerId, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsAdministrator) return ServiceResult<IReadOnlySet<int>>.Fail("Solo un administrador puede consultar las asignaciones de equipo.", 403);
        return ServiceResult<IReadOnlySet<int>>.Ok(await repository.GetManagedUserIdsAsync(managerId, cancellationToken));
    }

    public async Task<ServiceResult<bool>> ManageManagerUserAsync(int managerId, int userId, bool add, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsAdministrator) return ServiceResult<bool>.Fail("Solo un administrador puede modificar las asignaciones de equipo.", 403);
        if (managerId == userId) return ServiceResult<bool>.Fail("Una persona no puede supervisarse a sí misma.", 400);
        var tenantUsers = await repository.GetUsersAsync(cancellationToken);
        var manager = tenantUsers.SingleOrDefault(user => user.Id == managerId);
        var user = tenantUsers.SingleOrDefault(user => user.Id == userId);
        if (manager is not { IsActive: true } || !manager.HasAdministratorAccess)
            return ServiceResult<bool>.Fail("La cuenta indicada como coordinador no existe o no está activa.", 404);
        if (user is not { IsActive: true } || user.HasAdministratorAccess)
            return ServiceResult<bool>.Fail("La persona asignada no existe, está inactiva o tiene rol administrador.", 404);
        await repository.SaveManagerUserLinkAsync(managerId, userId, add, cancellationToken);
        return ServiceResult<bool>.Ok(true);
    }

    private async Task<IReadOnlySet<int>> GetScopeAsync(Actor actor, CancellationToken cancellationToken)
    {
        if (actor.IsAdministrator) return new HashSet<int>();
        return new HashSet<int> { actor.UserId };
    }

    private static bool CanSee(ProductionEntry record, Actor actor, IReadOnlySet<int> scope) =>
        actor.IsAdministrator || record.AssignedUserId is int userId && scope.Contains(userId);

    private static ImportSummary FailedImport(string kind, int total, IReadOnlyList<ImportRowError> errors) =>
        new(false, kind, total, 0, Math.Max(total, errors.Count), errors);

    private static IEnumerable<string> Fields(ProductionSpreadsheetRow row) =>
        [row.ReceptionDate, row.PysBox, row.ProcessingBox, row.SeriesOrSubseries, row.StorageUnit, row.Type,
         row.Number, row.Observations, row.Additional, row.Leader];

    private static string SafeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        return name.Length <= 260 ? name : name[..260];
    }

    public static string NormalizeLeader(string leader) =>
        leader.Trim().ToUpperInvariant();

    private static DateOnly? ParseFullDate(string value)
    {
        var formats = new[] { "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "dd-MM-yyyy", "d-M-yyyy", "dd-MMM-yyyy", "d-MMM-yyyy" };
        return DateOnly.TryParseExact(value.Trim(), formats, CultureInfo.GetCultureInfo("es-CO"), DateTimeStyles.AllowWhiteSpaces, out var parsed)
            ? parsed
            : DateOnly.TryParseExact(value.Trim(), formats, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.AllowWhiteSpaces, out parsed) ? parsed : null;
    }

    private static (DateTimeOffset? FromUtc, DateTimeOffset? ToUtc) DateRange(DateOnly? from, DateOnly? to)
    {
        var zoneId = OperatingSystem.IsWindows() ? "SA Pacific Standard Time" : "America/Bogota";
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        DateTimeOffset? fromUtc = from is null ? null : new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(from.Value.ToDateTime(TimeOnly.MinValue), zone), TimeSpan.Zero);
        DateTimeOffset? toUtc = to is null ? null : new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), zone), TimeSpan.Zero);
        return (fromUtc, toUtc);
    }
}
