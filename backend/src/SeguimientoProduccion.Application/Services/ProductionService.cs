using System.Globalization;
using System.Text;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Application.Services;

public sealed class ProductionService(IUserRepository userRepository, IEmpresaRepository empresaRepository, IEntryRepository entryRepository, IQualityRepository qualityRepository, ICoordinatorRepository coordinatorRepository, IInventoryRepository inventoryRepository, IImportRepository importRepository, IAssignmentRepository assignmentRepository, TimeProvider clock)
{
    private const int MaximumImportRows = 10_000;
    private const int MaximumTextLength = 4_000;

    public async Task<ImportSummary> ImportInventoryAsync(
        string fileName, IReadOnlyList<ProductionSpreadsheetRow> rows, Actor actor, CancellationToken cancellationToken)
    {
        var errors = new List<ImportRowError>();
        if (rows.Count > MaximumImportRows)
            return FailedImport("Inventario", rows.Count, [new ImportRowError(0, null, $"El archivo supera el límite de {MaximumImportRows} filas.")]);

        // Carga parcial: cada fila se valida por separado; las válidas se cargan y las demás se reportan con su motivo.
        // El expediente es (CAJA PROC, ID): el mismo ID puede estar en otra caja.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rejected = new Dictionary<int, string>();
        foreach (var row in rows)
        {
            var id = row.Id.Trim();
            if (id.Length == 0) rejected[row.RowNumber] = "El campo ID es obligatorio.";
            else if (id.Length > 250) rejected[row.RowNumber] = "El campo ID no puede superar 250 caracteres.";
            else if (Fields(row).Any(value => value.Length > MaximumTextLength))
                rejected[row.RowNumber] = $"Ningún campo puede superar {MaximumTextLength} caracteres.";
            else if (!seen.Add(RecordKey(row.ProcessingBox, id)))
                rejected[row.RowNumber] = "El ID está repetido en la misma caja del archivo (se cargó solo su primera aparición).";
        }
        var existing = new Dictionary<string, ProductionEntry>(StringComparer.OrdinalIgnoreCase);
        if (seen.Count > 0)
        {
            var ids = rows.Where(row => !rejected.ContainsKey(row.RowNumber)).Select(row => row.Id.Trim());
            foreach (var entry in await entryRepository.FindEntriesAsync(ids, cancellationToken))
                existing.TryAdd(RecordKey(entry.ProcessingBox, entry.Id), entry);
        }

        var now = clock.GetUtcNow();
        ProductionEntry ToEntry(ProductionSpreadsheetRow row) => new()
        {
            Id = row.Id.Trim(), ReceptionDate = ParseFullDate(row.ReceptionDate),
            // La base solo guarda el texto cuando la fecha no se pudo interpretar.
            ReceptionDateRaw = ParseFullDate(row.ReceptionDate) is null && !string.IsNullOrWhiteSpace(row.ReceptionDate)
                ? row.ReceptionDate.Trim() : null,
            PysBox = row.PysBox, ProcessingBox = row.ProcessingBox, SeriesOrSubseries = row.SeriesOrSubseries,
            StorageUnit = row.StorageUnit, Type = row.Type, Number = row.Number, Observations = row.Observations,
            Additional = row.Additional, LeaderName = row.Leader,
            ImportedAt = now, ImportedByUserId = actor.UserId
        };

        // El expediente que ya está en la caja (llegó por sus PDF) se completa en lo que tenga vacío.
        var entries = new List<ProductionEntry>();
        var completions = new List<ProductionEntry>();
        var completed = new Dictionary<int, string>();
        foreach (var row in rows.Where(row => !rejected.ContainsKey(row.RowNumber)))
        {
            var entry = ToEntry(row);
            if (!existing.TryGetValue(RecordKey(row.ProcessingBox, row.Id), out var current))
            {
                entries.Add(entry);
                continue;
            }
            var otherLeader = !string.IsNullOrWhiteSpace(current.LeaderName) && !string.IsNullOrWhiteSpace(entry.LeaderName)
                && !current.LeaderName.Trim().Equals(entry.LeaderName.Trim(), StringComparison.OrdinalIgnoreCase);
            entry.RecordId = current.RecordId;
            if (!InventoryFill.Apply(current, entry))
            {
                rejected[row.RowNumber] = "Ya existe en esa caja del inventario.";
                continue;
            }
            completions.Add(entry);
            completed[row.RowNumber] = otherLeader
                ? "Ya existía: se completaron sus campos vacíos y se conservó el líder que tenía."
                : "Ya existía: se completaron sus campos vacíos.";
        }

        var results = rows.Select(row => rejected.TryGetValue(row.RowNumber, out var reason)
            ? new ImportRowResult(row.RowNumber, row.Id.Trim(), "Rechazado", reason, row.ProcessingBox.Trim())
            : completed.TryGetValue(row.RowNumber, out var note)
                ? new ImportRowResult(row.RowNumber, row.Id.Trim(), "Completado", note, row.ProcessingBox.Trim())
                : new ImportRowResult(row.RowNumber, row.Id.Trim(), "Cargado", "", row.ProcessingBox.Trim())).ToArray();
        var rowErrors = results.Where(item => item.Status == "Rechazado")
            .Select(item => new ImportRowError(item.RowNumber, item.Id, item.Reason)).ToArray();
        var accepted = entries.Count + completions.Count;
        if (accepted == 0)
            return new(false, "Inventario", rows.Count, 0, rows.Count, rowErrors, null, results);

        var batch = new ProductionImport
        {
            Kind = "Inventory", FileName = SafeFileName(fileName), ImportedAt = now,
            ImportedByUserId = actor.UserId, AcceptedRows = accepted
        };
        await importRepository.SaveInventoryImportAsync(batch, entries, completions, cancellationToken);
        return new(true, "Inventario", rows.Count, accepted, rowErrors.Length, rowErrors, null, results);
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
            else if (!string.IsNullOrWhiteSpace(row.Id) && !seenIds.Add(RecordKey(row.Box, row.Id)))
                errors.Add(new(row.RowNumber, row.Id.Trim(), "El ID está repetido en el archivo."));
            if (row.Observation.Length > MaximumTextLength) errors.Add(new(row.RowNumber, row.Id, $"La observación no puede superar {MaximumTextLength} caracteres."));
        }
        var validIds = rows.Where(row => !string.IsNullOrWhiteSpace(row.Id) && row.Id.Trim().Length <= 250)
            .Select(row => row.Id.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var entriesById = (validIds.Length == 0 ? [] : await entryRepository.FindEntriesAsync(validIds, cancellationToken))
            .ToLookup(entry => entry.Id, StringComparer.OrdinalIgnoreCase);
        var scope = await GetScopeAsync(actor, cancellationToken);
        // Expediente de cada fila: el ID en la CAJA PROC indicada o, sin caja, el único expediente con ese ID.
        var targets = new Dictionary<int, ProductionEntry>();
        foreach (var row in rows.Where(row => !string.IsNullOrWhiteSpace(row.Id) && entriesById.Contains(row.Id.Trim())))
        {
            var id = row.Id.Trim();
            var box = row.Box.Trim();
            var candidates = entriesById[id].Where(entry => box.Length == 0
                || entry.ProcessingBox.Trim().Equals(box, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (candidates.Length == 0)
                errors.Add(new(row.RowNumber, id, $"El ID no está en la CAJA PROC {box}."));
            else if (candidates.Length > 1)
                errors.Add(new(row.RowNumber, id, "El ID está en varias cajas; indica la CAJA PROC."));
            else if (!CanSee(candidates[0], actor, scope))
                errors.Add(new(row.RowNumber, id, "No tienes permiso para registrar observaciones en este ID."));
            else targets[row.RowNumber] = candidates[0];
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
                ReferenceId = row.Id.Trim(), RecordKey = targets.GetValueOrDefault(row.RowNumber)?.RecordId,
                Kind = targets.ContainsKey(row.RowNumber) ? "Observation" : "Missing",
                Text = row.Observation.Trim(), CreatedByUserId = actor.UserId, CreatedAt = now
            }).ToArray();
            await importRepository.SaveNotesImportAsync(batch, notes, cancellationToken);
        }
        var rowResults = rows.Select(row => badRows.Contains(row.RowNumber)
            ? new ImportRowResult(row.RowNumber, row.Id.Trim(), "Rechazado",
                string.Join(" ", errors.Where(error => error.RowNumber == row.RowNumber).Select(error => error.Message)),
                BoxOf(row))
            : new ImportRowResult(row.RowNumber, row.Id.Trim(), "Cargado",
                targets.ContainsKey(row.RowNumber) ? "Observación registrada." : "El ID no está en el inventario; se registró como faltante.",
                BoxOf(row))).ToArray();
        string? BoxOf(ObservationSpreadsheetRow row) => targets.TryGetValue(row.RowNumber, out var found)
            ? found.ProcessingBox.Trim() : row.Box.Trim() is { Length: > 0 } box ? box : null;
        return new(errors.Count == 0, "Observaciones", rows.Count, accepted.Length, rejectedCount, errors,
            accepted.Where(row => !targets.ContainsKey(row.RowNumber)).Select(row => row.Id.Trim()).ToArray(), rowResults);
    }

    /// <summary>Consulta por ID: devuelve el expediente de cada caja que tiene ese ID (los que la persona puede ver).</summary>
    public async Task<ServiceResult<RecordLookup>> FindByIdAsync(string id, Actor actor, CancellationToken cancellationToken)
    {
        id = id.Trim();
        if (id.Length is 0 or > 250) return ServiceResult<RecordLookup>.Fail("El ID es obligatorio y debe tener máximo 250 caracteres.", 400);
        var records = await entryRepository.FindEntriesAsync([id], cancellationToken);
        var scope = await GetScopeAsync(actor, cancellationToken);
        var visible = records.Where(record => CanSee(record, actor, scope))
            .OrderBy(record => record.ProcessingBox, StringComparer.OrdinalIgnoreCase).ThenBy(record => record.RecordId).ToArray();
        if (records.Count > 0 && visible.Length == 0) return ServiceResult<RecordLookup>.Fail("No tienes acceso a este registro.", 403);
        var notes = await entryRepository.GetNotesAsync(id, visible.Select(record => record.RecordId).ToArray(), scope,
            actor.HasCompanyWideAccess, cancellationToken);
        if (visible.Length == 0 && notes.Count == 0 && !actor.HasCompanyWideAccess)
            return ServiceResult<RecordLookup>.Ok(new(false, [], []));
        return ServiceResult<RecordLookup>.Ok(new(visible.Length > 0, visible, notes));
    }

    /// <summary>Un expediente por su llave (caja + ID = <c>production_record.id</c>).</summary>
    public async Task<ServiceResult<ProductionEntry>> FindByKeyAsync(long key, Actor actor, CancellationToken cancellationToken)
    {
        var record = await entryRepository.FindEntryAsync(key, cancellationToken);
        if (record is null) return ServiceResult<ProductionEntry>.Fail("El expediente no existe en el inventario.", 404);
        return CanSee(record, actor, await GetScopeAsync(actor, cancellationToken))
            ? ServiceResult<ProductionEntry>.Ok(record)
            : ServiceResult<ProductionEntry>.Fail("No tienes acceso a este registro.", 403);
    }

    public async Task<ServiceResult<IReadOnlyList<ProductionEntry>>> SearchAsync(ProductionSearch search, Actor actor, CancellationToken cancellationToken)
    {
        var scope = await GetScopeAsync(actor, cancellationToken);
        if (search.UserId is not null && !actor.HasCompanyWideAccess && !scope.Contains(search.UserId.Value))
            return ServiceResult<IReadOnlyList<ProductionEntry>>.Fail("No tienes permiso para consultar esa persona.", 403);
        if (search.From > search.To || search.To == DateOnly.MaxValue)
            return ServiceResult<IReadOnlyList<ProductionEntry>>.Fail("La fecha inicial debe ser anterior a la fecha final.", 400);
        var (fromUtc, toUtc) = DateRange(search.From, search.To);
        var rows = await entryRepository.SearchEntriesAsync(search.Query?.Trim(), search.UserId, scope, actor.HasCompanyWideAccess,
            actor.HasCompanyWideAccess, fromUtc, toUtc, Math.Clamp(search.Take, 1, 500), cancellationToken);
        return ServiceResult<IReadOnlyList<ProductionEntry>>.Ok(rows);
    }

    public async Task<ServiceResult<ProductionDashboardOverview>> GetProductionOverviewAsync(
        ProductionDashboardQuery query, int peoplePage, int activityPage, Actor actor, CancellationToken cancellationToken)
    {
        if (query.From > query.To || query.To == DateOnly.MaxValue || peoplePage is < 1 or > 1000000
            || activityPage is < 1 or > 1000000 || query.Query?.Length > MaximumTextLength
            || query.ProcessingBox?.Length > MaximumTextLength || query.CollectionId?.Length > 250
            || query.AssignmentState is not ("all" or "assigned" or "unassigned")
            || query.ReviewState is not ("all" or "pending" or "reviewed")
            || query.BoxState is not (null or "completed" or "pending")
            || query.ActivityStatus is not (null or "" or "all" or "COMPLETED" or "IN_PROGRESS" or "FAILED"))
            return ServiceResult<ProductionDashboardOverview>.Fail("Los filtros de producción no son válidos.", 400);
        var scope = await GetScopeAsync(actor, cancellationToken);
        if (query.UserId is int userId && !actor.HasCompanyWideAccess && !scope.Contains(userId))
            return ServiceResult<ProductionDashboardOverview>.Fail("No tienes permiso para consultar esa persona.", 403);
        return ServiceResult<ProductionDashboardOverview>.Ok(await inventoryRepository.GetProductionOverviewAsync(
            query, scope, actor.HasCompanyWideAccess, peoplePage, activityPage, cancellationToken,
            actor.IsQualityCoordinator ? actor.UserId : null));
    }

    public async Task<ServiceResult<ProductionInventoryBoxPage>> GetInventoryBoxesAsync(
        ProductionSearch search, int page, int pageSize, Actor actor, CancellationToken cancellationToken,
        string assignmentState = "all", string reviewState = "all", string? processingBox = null, string? collectionId = null, string? loadStatus = null, string? boxState = null)
    {
        assignmentState = assignmentState.Trim().ToLowerInvariant();
        reviewState = reviewState.Trim().ToLowerInvariant();
        if (assignmentState is not ("all" or "assigned" or "unassigned") || reviewState is not ("all" or "pending" or "reviewed")
            || boxState is not (null or "completed" or "pending" or "empty"))
            return ServiceResult<ProductionInventoryBoxPage>.Fail("El filtro de inventario no es válido.", 400);
        var scope = await GetScopeAsync(actor, cancellationToken);
        if (search.UserId is not null && !actor.HasCompanyWideAccess && !scope.Contains(search.UserId.Value))
            return ServiceResult<ProductionInventoryBoxPage>.Fail("No tienes permiso para consultar esa persona.", 403);
        if (search.From > search.To || search.To == DateOnly.MaxValue)
            return ServiceResult<ProductionInventoryBoxPage>.Fail("La fecha inicial debe ser anterior a la final.", 400);
        var (fromUtc, toUtc) = DateRange(search.From, search.To);
        pageSize = Math.Clamp(pageSize, 1, 50);
        page = Math.Max(1, page);
        var (items, total) = await inventoryRepository.GetInventoryBoxesAsync(search.Query?.Trim(), search.UserId, scope,
            actor.HasCompanyWideAccess, actor.HasCompanyWideAccess, fromUtc, toUtc, assignmentState, reviewState,
            processingBox, collectionId, loadStatus, page, pageSize, cancellationToken, boxState,
            actor.IsQualityCoordinator ? actor.UserId : null);
        var summary = items.FirstOrDefault();
        return ServiceResult<ProductionInventoryBoxPage>.Ok(new(items.Select(box => new ProductionInventoryBox(
            box.ProcessingBox, box.FileCount, box.UnassignedFiles, box.PendingFiles, box.PendingPages,
            box.UnknownPageFiles, box.Completed, box.PysBox, box.LeaderName, box.CoordinatorName, box.AssignedUsername))
            .ToArray(), page, pageSize, total, summary?.TotalFiles ?? 0,
            summary?.TotalUnassignedFiles ?? 0, summary?.TotalPendingFiles ?? 0, summary?.TotalPendingPages ?? 0,
            summary?.TotalUnknownPageFiles ?? 0, summary?.ProcessedFiles ?? 0, summary?.CompletedBoxes ?? 0,
            summary?.TotalPages ?? 0, summary?.ProcessedPages ?? 0));
    }

    public async Task<ServiceResult<ProductionInventoryFilePage>> GetInventoryFilesAsync(
        string processingBox, ProductionSearch search, int page, int pageSize, Actor actor,
        CancellationToken cancellationToken, string assignmentState = "all", string reviewState = "all",
        string? collectionId = null, string? loadStatus = null, string? boxState = null, string? boxSearch = null)
    {
        if (processingBox.Length > MaximumTextLength)
            return ServiceResult<ProductionInventoryFilePage>.Fail("La caja no puede superar 4000 caracteres.", 400);
        assignmentState = assignmentState.Trim().ToLowerInvariant();
        reviewState = reviewState.Trim().ToLowerInvariant();
        if (assignmentState is not ("all" or "assigned" or "unassigned") || reviewState is not ("all" or "pending" or "reviewed")
            || boxState is not (null or "completed" or "pending"))
            return ServiceResult<ProductionInventoryFilePage>.Fail("El filtro de inventario no es válido.", 400);
        var scope = await GetScopeAsync(actor, cancellationToken);
        if (search.UserId is not null && !actor.HasCompanyWideAccess && !scope.Contains(search.UserId.Value))
            return ServiceResult<ProductionInventoryFilePage>.Fail("No tienes permiso para consultar esa persona.", 403);
        if (search.From > search.To || search.To == DateOnly.MaxValue)
            return ServiceResult<ProductionInventoryFilePage>.Fail("La fecha inicial debe ser anterior a la final.", 400);
        var (fromUtc, toUtc) = DateRange(search.From, search.To);
        pageSize = Math.Clamp(pageSize, 1, 100);
        page = Math.Max(1, page);
        var (rows, total) = await inventoryRepository.GetInventoryFilesForBoxAsync(processingBox, search.Query?.Trim(),
            search.UserId, scope, actor.HasCompanyWideAccess, actor.HasCompanyWideAccess, fromUtc, toUtc,
            assignmentState, reviewState, collectionId, loadStatus, page, pageSize, cancellationToken, boxState, boxSearch,
            actor.IsQualityCoordinator ? actor.UserId : null);
        var files = rows.Select(row => new ProductionInventoryFile(row.Key, row.Id, row.FileName, row.TotalPages,
            row.AuditStatus, row.AssignedUserId, row.Status, row.PendingPages, row.PendingReview, row.Processed)).ToArray();
        return ServiceResult<ProductionInventoryFilePage>.Ok(new(files, page, pageSize, total));
    }

    public async Task<IAsyncEnumerable<InventoryExportRow>> ReadInventoryExportAsync(Actor actor, CancellationToken cancellationToken) =>
        inventoryRepository.ReadInventoryExportAsync(await GetScopeAsync(actor, cancellationToken), actor.HasCompanyWideAccess);

    /// <summary>
    /// Cajas procesadas y faltantes (una fila por caja). El administrador ve todo el producto; el líder operativo,
    /// únicamente las cajas que tiene asignadas. Con <paramref name="includePlanimetria"/>, se agregan las cajas
    /// de la planimetría sin expedientes (al líder operativo, solo las suyas).
    /// </summary>
    public async Task<ServiceResult<IReadOnlyList<BoxReportRow>>> GetBoxReportAsync(string state, DateOnly? from, DateOnly? to,
        string? processingBox, Actor actor, CancellationToken cancellationToken, bool includePlanimetria = false,
        bool complete = false)
    {
        if (!actor.CanImportInventory && !actor.IsQualityCoordinator)
            return ServiceResult<IReadOnlyList<BoxReportRow>>.Fail("No tienes permiso para descargar el reporte de cajas.", 403);
        state = state.Trim().ToLowerInvariant();
        if (state is not ("todas" or "procesadas" or "faltantes"))
            return ServiceResult<IReadOnlyList<BoxReportRow>>.Fail("El estado debe ser todas, procesadas o faltantes.", 400);
        if (from > to)
            return ServiceResult<IReadOnlyList<BoxReportRow>>.Fail("La fecha inicial debe ser anterior a la final.", 400);
        if (processingBox is { Length: > 50 })
            return ServiceResult<IReadOnlyList<BoxReportRow>>.Fail("La caja no puede superar 50 caracteres.", 400);
        // Se pide todo y el estado se filtra aquí: una caja que está en el NAS cuenta como Procesada.
        var rows = await inventoryRepository.GetBoxReportAsync("todas", from, to, processingBox,
            actor.CanImportInventory || complete ? null : actor.UserId,
            includePlanimetria, cancellationToken);
        var nas = await inventoryRepository.GetNasBoxTotalsAsync(cancellationToken);
        var app = await inventoryRepository.GetAppBoxTotalsAsync(cancellationToken);
        var report = rows.Select(row =>
            nas.TryGetValue(row.ProcessingBox.Trim(), out var total)
                ? row with { Status = "Procesada", NasFiles = total.Files, NasPages = total.Pages, InNas = 1 }
                // Sin datos en el NAS (p. ej. caja ya procesada por el aplicativo): se muestran los del aplicativo y NAS = 0.
                // Procesada solo si está en el NAS; el resto es Faltante aunque el aplicativo ya la haya procesado.
                : app.TryGetValue(row.ProcessingBox.Trim(), out var fromApp)
                    ? row with { Status = "Faltante", NasFiles = fromApp.Files, NasPages = fromApp.Pages, InNas = 0 }
                    // Cant carpeta cuenta expedientes del inventario, no archivos: sin archivos en ningún lado, 0.
                    : row with { Status = "Faltante", NasFiles = 0, NasPages = row.TotalImages, InNas = 0 });
        if (state == "procesadas") report = report.Where(row => row.Status.StartsWith("Procesada", StringComparison.OrdinalIgnoreCase));
        else if (state == "faltantes") report = report.Where(row => !row.Status.StartsWith("Procesada", StringComparison.OrdinalIgnoreCase));
        return ServiceResult<IReadOnlyList<BoxReportRow>>.Ok(report.ToList());
    }

    public async Task<ServiceResult<IReadOnlyList<BoxPageRow>>> GetBoxPageReportAsync(string processingBox, Actor actor,
        CancellationToken cancellationToken)
    {
        processingBox = processingBox.Trim();
        if (processingBox.Length is 0 or > 50)
            return ServiceResult<IReadOnlyList<BoxPageRow>>.Fail("La caja no es válida.", 400);
        if (!actor.CanImportInventory && !actor.IsQualityCoordinator && !actor.IsQualityUser)
            return ServiceResult<IReadOnlyList<BoxPageRow>>.Fail("No tienes permiso para descargar este reporte.", 403);
        // El administrador ve todas las cajas; el líder las suyas; el digitalizador las que tiene asignadas.
        var rows = await inventoryRepository.GetBoxPageReportAsync(processingBox,
            actor.IsQualityCoordinator ? actor.UserId : null,
            actor.IsQualityUser ? actor.UserId : null, cancellationToken);
        if (rows is null)
            return ServiceResult<IReadOnlyList<BoxPageRow>>.Fail("La caja no está finalizada o no tienes acceso a ella.", 404);
        var nas = await inventoryRepository.GetNasBoxTotalsAsync(cancellationToken);
        return ServiceResult<IReadOnlyList<BoxPageRow>>.Ok(nas.TryGetValue(processingBox, out var total)
            ? rows.Select(row => row with { NasFiles = total.Files, NasPages = total.Pages }).ToList() : rows);
    }

    public async Task<ServiceResult<ProductionFileMetadata?>> GetProductionFileMetadataAsync(
        long key, Actor actor, CancellationToken cancellationToken)
    {
        var record = await entryRepository.FindEntryAsync(key, cancellationToken);
        if (record is null) return ServiceResult<ProductionFileMetadata?>.Fail("El expediente no existe en el inventario.", 404);
        if (!CanSee(record, actor, await GetScopeAsync(actor, cancellationToken)))
            return ServiceResult<ProductionFileMetadata?>.Fail("No tienes acceso a este archivo.", 403);
        return ServiceResult<ProductionFileMetadata?>.Ok(record.Evidence is { } evidence
            ? await inventoryRepository.GetProductionFileMetadataAsync(record.RecordId, record.Id, evidence.ResultId, cancellationToken) : null);
    }

    public async Task<ServiceResult<ProductionInventoryFileDetail>> GetInventoryFilePagesAsync(
        long key, Actor actor, CancellationToken cancellationToken, bool pendingOnly = false, int? page = null)
    {
        if (page is < 1 or > 1000000)
            return ServiceResult<ProductionInventoryFileDetail>.Fail("La página solicitada no es válida.", 400);
        var record = await entryRepository.FindEntryAsync(key, cancellationToken);
        if (record is null) return ServiceResult<ProductionInventoryFileDetail>.Fail("El archivo no existe en el inventario.", 404);
        var scope = await GetScopeAsync(actor, cancellationToken);
        if (!CanSee(record, actor, scope)) return ServiceResult<ProductionInventoryFileDetail>.Fail("No tienes acceso a este archivo.", 403);
        var metadata = record.Evidence is { } evidence
            ? await inventoryRepository.GetProductionFileMetadataAsync(record.RecordId, record.Id, evidence.ResultId, cancellationToken)
            : null;
        if (metadata?.Pages is not int totalPages)
            return ServiceResult<ProductionInventoryFileDetail>.Ok(new(record.RecordId, record.Id, metadata?.FileName, null, record.Evidence?.Status, []));
        var pages = await inventoryRepository.GetInventoryPageStatusesAsync(metadata.ResultId, metadata.Id,
            totalPages, pendingOnly, cancellationToken, page);
        return ServiceResult<ProductionInventoryFileDetail>.Ok(new(record.RecordId, record.Id, metadata.FileName, totalPages,
            record.Evidence?.Status, pages, page, page.HasValue ? 50 : null));
    }

    /// <summary>
    /// Observación de un expediente (<paramref name="key"/>) o, sin expediente, faltante u observación de un ID que no
    /// está en el inventario.
    /// </summary>
    public async Task<ServiceResult<ProductionNote>> AddNoteAsync(
        long? key, string id, string kind, string text, Actor actor, CancellationToken cancellationToken)
    {
        id = id.Trim(); text = text.Trim();
        if (!kind.Equals("Missing", StringComparison.OrdinalIgnoreCase) && !kind.Equals("Observation", StringComparison.OrdinalIgnoreCase))
            return ServiceResult<ProductionNote>.Fail("El tipo debe ser Missing u Observation.", 400);
        var missing = kind.Equals("Missing", StringComparison.OrdinalIgnoreCase);
        if (text.Length > MaximumTextLength) return ServiceResult<ProductionNote>.Fail("La observación supera el máximo permitido.", 400);
        ProductionEntry? record = null;
        if (key is long recordKey)
        {
            record = await entryRepository.FindEntryAsync(recordKey, cancellationToken);
            if (record is null) return ServiceResult<ProductionNote>.Fail("El expediente no existe en el inventario.", 404);
            if (!CanSee(record, actor, await GetScopeAsync(actor, cancellationToken)))
                return ServiceResult<ProductionNote>.Fail("No tienes acceso a este registro.", 403);
            if (missing) return ServiceResult<ProductionNote>.Fail("El ID ya está en el inventario; registra una observación.", 409);
            id = record.Id;
        }
        else
        {
            if (id.Length == 0 || id.Length > 250) return ServiceResult<ProductionNote>.Fail("El ID es obligatorio y debe tener máximo 250 caracteres.", 400);
            if ((await entryRepository.FindEntriesAsync([id], cancellationToken)).Count > 0)
                return ServiceResult<ProductionNote>.Fail("El ID ya está en el inventario; registra la observación en el expediente de su caja.", 409);
        }
        if (text.Length == 0 && !missing)
            return ServiceResult<ProductionNote>.Fail("La observación no puede estar vacía.", 400);
        var note = new ProductionNote
        {
            ReferenceId = id, RecordKey = record?.RecordId, Kind = missing ? "Missing" : "Observation",
            Text = text, CreatedByUserId = actor.UserId, CreatedAt = clock.GetUtcNow()
        };
        await entryRepository.SaveNoteAsync(note, cancellationToken);
        return ServiceResult<ProductionNote>.Ok(note);
    }

    public async Task<ServiceResult<DashboardMetrics>> GetDashboardAsync(
        int? userId, DateOnly? from, DateOnly? to, Actor actor, CancellationToken cancellationToken,
        string? status = null, int page = 1)
    {
        if (status is not (null or "all" or "completed" or "in-progress" or "pending" or "loads") || page < 1)
            return ServiceResult<DashboardMetrics>.Fail("El filtro de estado o la página no es válido.", 400);

        var scope = await GetScopeAsync(actor, cancellationToken);
        if (userId is not null && !actor.HasCompanyWideAccess && !scope.Contains(userId.Value))
            return ServiceResult<DashboardMetrics>.Fail("No tienes permiso para consultar las métricas de esa persona.", 403);
        if (from is not null && to is not null && from > to)
            return ServiceResult<DashboardMetrics>.Fail("La fecha inicial debe ser anterior a la fecha final.", 400);
        var (fromUtc, toUtc) = DateRange(from, to);
        var records = await entryRepository.GetDashboardEntriesAsync(scope, actor.HasCompanyWideAccess, userId, fromUtc, toUtc, cancellationToken);
        var users = await userRepository.GetUsersAsync(cancellationToken);
        var userNames = users.ToDictionary(user => user.Id, user => user.Username);
        bool Visible(int? id) => (userId is null || id == userId)
            && (actor.HasCompanyWideAccess || id is int person && scope.Contains(person));
        var assigned = records.Where(record => Visible(record.AssignedUserId)).ToArray();
        var loadedRecords = records.Where(record => record.Evidence is { Status: "COMPLETED" } evidence && Visible(evidence.UserId))
            .DistinctBy(record => (record.EmpresaId, record.Evidence!.MatchType,
                Reference: record.Evidence.MatchType == "Caja PROC" ? record.BoxId : record.RecordId))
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
            var pageRecords = details.OrderBy(record => record.Id, StringComparer.Ordinal).ThenBy(record => record.RecordId)
                .Skip((page - 1) * pageSize).Take(pageSize).ToArray();
            var resultIds = pageRecords.Where(record => record.Evidence is not null)
                .Select(record => record.Evidence!.ResultId).Distinct().ToArray();
            var progress = (await inventoryRepository.GetDashboardLoadProgressAsync(resultIds, cancellationToken))
                .ToDictionary(item => item.ResultId);
            var rows = pageRecords.Select(record =>
                {
                    var evidence = record.Evidence;
                    var reference = status == "loads" && evidence?.MatchType == "Caja PROC"
                        ? record.ProcessingBox.Trim() : record.Id;
                    var owner = status != "loads" && record.AssignedUserId is int id
                        ? userNames.GetValueOrDefault(id, $"Cuenta {id}") : null;
                    return new DashboardRecord(record.RecordId, reference, record.ProcessingBox, owner,
                        status == "loads" ? "Cargada" : record.Status,
                        evidence is null ? null : evidence.Username ?? $"Cuenta {evidence.UserId}", evidence?.RecordedAt, evidence is null ? null : progress.GetValueOrDefault(evidence.ResultId));
                }).ToArray();
            resultPage = new(rows, page, pageSize, details.Length);
        }

        return ServiceResult<DashboardMetrics>.Ok(new(assigned.Length, pending.Length, inProgress.Length, completed.Length,
            assigned.Count(record => record.ReceptionDate is null), loads.Length, timeline, people, resultPage));
    }

    public async Task<ServiceResult<IReadOnlyList<AppUser>>> GetVisiblePeopleAsync(Actor actor, CancellationToken cancellationToken)
    {
        var users = await userRepository.GetUsersAsync(cancellationToken);
        if (actor.HasCompanyWideAccess) return ServiceResult<IReadOnlyList<AppUser>>.Ok(users.Where(user => user.IsActive).ToArray());
        var scope = await GetScopeAsync(actor, cancellationToken);
        return ServiceResult<IReadOnlyList<AppUser>>.Ok(users.Where(user => user.IsActive && scope.Contains(user.Id)).ToArray());
    }

    public async Task<ServiceResult<IReadOnlyList<LeaderUserMapping>>> GetLeaderMappingsAsync(Actor actor, CancellationToken cancellationToken) =>
        actor.HasCompanyWideAccess
            ? ServiceResult<IReadOnlyList<LeaderUserMapping>>.Ok(await assignmentRepository.GetLeaderMappingsAsync(cancellationToken))
            : ServiceResult<IReadOnlyList<LeaderUserMapping>>.Fail("Solo un administrador puede gestionar los líderes.", 403);

    public async Task<ServiceResult<LeaderUserMapping>> SaveLeaderMappingAsync(
        string leader, int userId, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.HasCompanyWideAccess) return ServiceResult<LeaderUserMapping>.Fail("Solo un administrador puede asignar líderes.", 403);
        var users = await userRepository.GetUsersAsync(cancellationToken);
        if (!users.Any(user => user.Id == userId && user.IsActive)) return ServiceResult<LeaderUserMapping>.Fail("La cuenta seleccionada no existe o está inactiva.", 404);
        var key = NormalizeLeader(leader);
        if (key.Length == 0) return ServiceResult<LeaderUserMapping>.Fail("El nombre del líder es obligatorio.", 400);
        if (key.Length > 250) return ServiceResult<LeaderUserMapping>.Fail("El nombre del líder supera 250 caracteres.", 400);
        var mapping = new LeaderUserMapping { LeaderKey = key, LeaderName = leader.Trim(), UserId = userId };
        await assignmentRepository.SaveLeaderMappingAsync(mapping, cancellationToken);
        return ServiceResult<LeaderUserMapping>.Ok(mapping);
    }

    public async Task<ServiceResult<bool>> DeleteLeaderMappingAsync(string leader, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.HasCompanyWideAccess) return ServiceResult<bool>.Fail("Solo un administrador puede quitar líderes.", 403);
        var key = NormalizeLeader(leader);
        if (key.Length == 0 || key.Length > 250) return ServiceResult<bool>.Fail("El nombre del líder no es válido.", 400);
        return await assignmentRepository.DeleteLeaderMappingAsync(key, cancellationToken)
            ? ServiceResult<bool>.Ok(true)
            : ServiceResult<bool>.Fail("Esa referencia de líder no existe.", 404);
    }

    public async Task<ServiceResult<LeaderMappingImpact>> PreviewLeaderMappingAsync(
        string leader, int userId, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.HasCompanyWideAccess) return ServiceResult<LeaderMappingImpact>.Fail("Solo un administrador puede previsualizar mapeos.", 403);
        if (!(await userRepository.GetUsersAsync(cancellationToken)).Any(user => user.Id == userId && user.IsActive))
            return ServiceResult<LeaderMappingImpact>.Fail("La cuenta seleccionada no existe o está inactiva.", 404);
        var key = NormalizeLeader(leader);
        if (key.Length == 0 || key.Length > 250)
            return ServiceResult<LeaderMappingImpact>.Fail("El nombre del líder debe tener entre 1 y 250 caracteres.", 400);
        return ServiceResult<LeaderMappingImpact>.Ok(new LeaderMappingImpact(0, 0));
    }

    public async Task<ServiceResult<ProductionAssignmentPage>> GetAssignmentsAsync(
        string? query, string assignmentState, int? assignedUserId, int page, int pageSize, Actor actor,
        CancellationToken cancellationToken, long? idFrom = null, long? idTo = null, int? eligibleFor = null)
    {
        if (!actor.IsQualityCoordinator) return ServiceResult<ProductionAssignmentPage>.Fail("Solo el líder operativo puede gestionar asignaciones.", 403);
        assignmentState = assignmentState.Trim().ToLowerInvariant();
        if (assignmentState is not ("all" or "assigned" or "unassigned"))
            return ServiceResult<ProductionAssignmentPage>.Fail("El filtro de asignación no es válido.", 400);
        if (page < 1 || pageSize < 1 || pageSize > 100 || (query?.Length ?? 0) > 250)
            return ServiceResult<ProductionAssignmentPage>.Fail("Los parámetros de consulta no son válidos.", 400);
        if (idFrom.HasValue != idTo.HasValue || idFrom < 0 || idFrom > idTo)
            return ServiceResult<ProductionAssignmentPage>.Fail("Indica un rango de IDs válido, de menor a mayor.", 400);
        if (assignedUserId is int id && !(await userRepository.GetUsersAsync(cancellationToken)).Any(user => user.Id == id && user.IsActive))
            return ServiceResult<ProductionAssignmentPage>.Fail("El responsable no está disponible en esta empresa.", 400);
        return ServiceResult<ProductionAssignmentPage>.Ok(await assignmentRepository.GetAssignmentsAsync(
            new ProductionAssignmentQuery(query?.Trim(), assignmentState, assignedUserId, page, pageSize,
                idFrom, idTo, eligibleFor, actor.UserId), cancellationToken));
    }

    public async Task<ServiceResult<AssignmentBatchResult>> AssignEntriesAsync(
        IReadOnlyList<long> recordKeys, int userId, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsQualityCoordinator)
            return ServiceResult<AssignmentBatchResult>.Fail("Solo el líder operativo puede gestionar asignaciones.", 403);
        if (recordKeys.Count is < 1 or > 100 || recordKeys.Any(key => key <= 0))
            return ServiceResult<AssignmentBatchResult>.Fail("Selecciona entre 1 y 100 expedientes válidos.", 400);
        if (recordKeys.Distinct().Count() != recordKeys.Count)
            return ServiceResult<AssignmentBatchResult>.Fail("Los expedientes no deben repetirse.", 400);
        var destination = await empresaRepository.GetEmpresaAccessAsync(userId, actor.EmpresaId, false, cancellationToken);
        var user = destination?.Role == "user" ? await userRepository.FindGlobalUserByIdAsync(userId, cancellationToken) : null;
        if (user is not { IsActive: true, IsSuperAdmin: false })
            return ServiceResult<AssignmentBatchResult>.Fail("Selecciona un digitalizador activo de este proyecto.", 404);
        return ServiceResult<AssignmentBatchResult>.Ok(await assignmentRepository.AssignEntriesAsync(
            recordKeys, userId, actor.UserId, clock.GetUtcNow(), cancellationToken, actor.UserId));
    }

    /// <summary>The coordinator assigns whole boxes (only those assigned to them) to a quality user.</summary>
    public async Task<ServiceResult<BoxQualityBatchResult>> AssignBoxesToQualityAsync(
        IReadOnlyList<string> boxCodes, int userId, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsQualityCoordinator)
            return ServiceResult<BoxQualityBatchResult>.Fail("Solo el líder operativo puede gestionar asignaciones.", 403);
        if (boxCodes.Count is < 1 or > 100 || boxCodes.Any(code => string.IsNullOrWhiteSpace(code) || code.Trim().Length > MaximumTextLength))
            return ServiceResult<BoxQualityBatchResult>.Fail("Selecciona entre 1 y 100 cajas válidas.", 400);
        var normalized = boxCodes.Select(code => code.Trim()).ToArray();
        if (normalized.Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Length)
            return ServiceResult<BoxQualityBatchResult>.Fail("Las cajas no deben repetirse.", 400);
        var destination = await empresaRepository.GetEmpresaAccessAsync(userId, actor.EmpresaId, false, cancellationToken);
        var user = destination?.Role == "user" ? await userRepository.FindGlobalUserByIdAsync(userId, cancellationToken) : null;
        if (user is not { IsActive: true, IsSuperAdmin: false })
            return ServiceResult<BoxQualityBatchResult>.Fail("Selecciona un digitalizador activo de este producto.", 404);
        return ServiceResult<BoxQualityBatchResult>.Ok(await assignmentRepository.AssignBoxesToQualityAsync(
            normalized, userId, actor.UserId, clock.GetUtcNow(), cancellationToken, actor.UserId));
    }

    public async Task<ServiceResult<IReadOnlyList<CoordinatorRecordRow>>> GetCoordinatorRecordsAsync(Actor actor,
        CancellationToken cancellationToken) => !actor.IsQualityCoordinator
        ? ServiceResult<IReadOnlyList<CoordinatorRecordRow>>.Fail("Solo el líder operativo puede descargar sus cajas.", 403)
        : ServiceResult<IReadOnlyList<CoordinatorRecordRow>>.Ok(
            await coordinatorRepository.GetCoordinatorRecordsAsync(actor.UserId, cancellationToken));

    public async Task<ServiceResult<AssignmentImportSummary>> ImportAssignmentsAsync(string fileName,
        IReadOnlyList<AssignmentSpreadsheetRow> rows, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsQualityCoordinator)
            return ServiceResult<AssignmentImportSummary>.Fail("Solo el líder operativo puede importar asignaciones.", 403);
        if (rows.Count is < 1 or > 10_000 || fileName.Length > 260)
            return ServiceResult<AssignmentImportSummary>.Fail("El archivo debe incluir entre 1 y 10 000 filas y un nombre válido.", 400);
        if (rows.Select(row => row.RowNumber).Distinct().Count() != rows.Count)
            return ServiceResult<AssignmentImportSummary>.Fail("El archivo contiene números de fila repetidos.", 400);
        var result = await assignmentRepository.ImportAssignmentsAsync(fileName, rows, actor.UserId,
            clock.GetUtcNow(), cancellationToken, actor.UserId);
        return ServiceResult<AssignmentImportSummary>.Ok(result);
    }

    public async Task<ServiceResult<bool>> AssignEntryAsync(long key, int userId, Actor actor, CancellationToken cancellationToken)
    {
        var result = await AssignEntriesAsync([key], userId, actor, cancellationToken);
        if (!result.IsSuccess) return ServiceResult<bool>.Fail(result.Error!, result.StatusCode);
        return result.Value!.Results.Single().Status switch
        {
            "assigned" or "unchanged" => ServiceResult<bool>.Ok(true),
            "unavailable" => ServiceResult<bool>.Fail("No se encontró el registro.", 404),
            "forbidden" => ServiceResult<bool>.Fail("La caja no está asignada a tu coordinación.", 403),
            "locked" => ServiceResult<bool>.Fail("El registro ya tiene una revisión iniciada.", 409),
            _ => ServiceResult<bool>.Fail("El registro cambió. Actualiza los datos e inténtalo de nuevo.", 409)
        };
    }

    public async Task<ServiceResult<ProductionHistory>> GetProductionHistoryAsync(long key, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!actor.CanImportInventory && !actor.IsQualityCoordinator)
            return ServiceResult<ProductionHistory>.Fail("El historial está disponible para el Administrador y el Líder operativo del proyecto.", 403);
        var history = await entryRepository.GetProductionHistoryAsync(key, cancellationToken);
        return history is null
            ? ServiceResult<ProductionHistory>.Fail("No se encontró el registro.", 404)
            : ServiceResult<ProductionHistory>.Ok(history);
    }

    public async Task<ServiceResult<QualityWorkPage>> GetQualityWorkAsync(QualityWorkQuery query, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!actor.IsQualityUser)
            return ServiceResult<QualityWorkPage>.Fail("La bandeja está disponible para el Digitalizador.", 403);
        if (query.From > query.To || query.To == DateOnly.MaxValue
            || query.State is not ("all" or "pending" or "in-progress" or "completed")
            || query.Page is < 1 or > 1000000 || query.PageSize is < 1 or > 50
            || query.Query?.Length > 250 || query.Collection?.Length > 250)
            return ServiceResult<QualityWorkPage>.Fail("Revisa las fechas y los filtros de la bandeja.", 400);
        return ServiceResult<QualityWorkPage>.Ok(await qualityRepository.GetQualityWorkAsync(query, actor.UserId, cancellationToken));
    }

    public async Task<ServiceResult<IReadOnlyList<QualityBoxSummary>>> GetQualityBoxesAsync(
        string? query, string state, DateOnly? from, DateOnly? to, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsQualityUser)
            return ServiceResult<IReadOnlyList<QualityBoxSummary>>.Fail("La bandeja está disponible para el Digitalizador.", 403);
        state = state.Trim().ToLowerInvariant();
        if (state is not ("all" or "pending" or "empty" or "open" or "in-progress" or "completed") || (query?.Length ?? 0) > 250
            || from > to || to == DateOnly.MaxValue)
            return ServiceResult<IReadOnlyList<QualityBoxSummary>>.Fail("Revisa los filtros de la bandeja.", 400);
        var (fromUtc, toUtc) = DateRange(from, to);
        return ServiceResult<IReadOnlyList<QualityBoxSummary>>.Ok(
            await qualityRepository.GetQualityBoxesAsync(actor.UserId, query?.Trim(), state, fromUtc, toUtc, cancellationToken));
    }

    public async Task<ServiceResult<QualityBoxSummary>> GetQualityBoxAsync(string boxCode, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!actor.IsQualityUser)
            return ServiceResult<QualityBoxSummary>.Fail("El detalle está disponible para el Digitalizador.", 403);
        boxCode = boxCode.Trim();
        if (boxCode.Length is 0 or > MaximumTextLength)
            return ServiceResult<QualityBoxSummary>.Fail("El código de caja no es válido.", 400);
        var boxes = await qualityRepository.GetQualityBoxesAsync(actor.UserId, boxCode, "all", null, null, cancellationToken);
        var box = boxes.FirstOrDefault(item => item.BoxCode.Equals(boxCode, StringComparison.OrdinalIgnoreCase));
        return box is null ? ServiceResult<QualityBoxSummary>.Fail("La caja no está asignada a tu cuenta.", 404)
            : ServiceResult<QualityBoxSummary>.Ok(box);
    }

    public async Task<ServiceResult<CoordinatorDashboardMetrics>> GetCoordinatorDashboardAsync(
        int? coordinatorUserId, int? assignedUserId, DateOnly? from, DateOnly? to, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!actor.CanViewCoordinatorDashboard)
            return ServiceResult<CoordinatorDashboardMetrics>.Fail("Solo un administrador con empresa activa o un líder operativo puede consultar estos indicadores.", 403);
        if (from > to || to == DateOnly.MaxValue)
            return ServiceResult<CoordinatorDashboardMetrics>.Fail("El rango de fechas no es válido.", 400);
        if (actor.IsQualityCoordinator) coordinatorUserId = actor.UserId;
        foreach (var userId in new[] { coordinatorUserId, assignedUserId }.Where(id => id.HasValue).Select(id => id!.Value))
        {
            var access = await empresaRepository.GetEmpresaAccessAsync(userId, actor.EmpresaId, false, cancellationToken);
            if (access is null) return ServiceResult<CoordinatorDashboardMetrics>.Fail("El usuario no pertenece a la empresa activa.", 400);
        }
        var (fromUtc, toUtc) = DateRange(from, to);
        var metrics = await coordinatorRepository.GetCoordinatorDashboardAsync(
            coordinatorUserId, assignedUserId, fromUtc, toUtc, cancellationToken);
        // Vista del administrador sin filtros: expedientes (archivos de las cajas) y páginas totales salen del NAS
        // (dbo.NAS_BOX). El total de cajas sigue siendo la planimetría.
        if (coordinatorUserId is int leaderId && assignedUserId is null && from is null && to is null)
        {
            // Panel del líder: lo mismo, pero solo con las cajas asignadas a su cuenta.
            var leaders = await inventoryRepository.GetNasLeaderTotalsAsync(cancellationToken);
            var mine = leaders.GetValueOrDefault(leaderId) ?? new NasLeaderTotal(leaderId, 0, 0, 0);
            metrics = metrics with
            {
                CompletedBoxes = mine.Boxes, PendingBoxes = Math.Max(0, metrics.TotalBoxes - mine.Boxes),
                TotalFiles = mine.Files, TotalPages = mine.Pages, TotalRecords = mine.Files,
                PendingRecords = Math.Max(0, mine.Files - metrics.ProcessedRecords)
            };
        }
        else if (coordinatorUserId is null && assignedUserId is null && from is null && to is null)
        {
            var nas = await inventoryRepository.GetNasTotalsAsync(cancellationToken);
            if (nas.Boxes > 0)
                metrics = metrics with
                {
                    // Cajas realizadas = cajas distintas del NAS (sin copias repetidas); pendientes = total − realizadas.
                    CompletedBoxes = nas.Boxes,
                    PendingBoxes = Math.Max(0, metrics.TotalBoxes - nas.Boxes),
                    TotalFiles = nas.Files, TotalPages = nas.Pages, TotalRecords = nas.Files,
                    PendingRecords = Math.Max(0, nas.Files - metrics.ProcessedRecords)
                };
        }
        return ServiceResult<CoordinatorDashboardMetrics>.Ok(metrics);
    }

    public async Task<ServiceResult<IReadOnlyList<NasFileRow>>> GetNasFileInventoryAsync(Actor actor, CancellationToken cancellationToken) =>
        !actor.CanImportInventory && !actor.IsQualityCoordinator
            ? ServiceResult<IReadOnlyList<NasFileRow>>.Fail("No tienes permiso para descargar este inventario.", 403)
            : ServiceResult<IReadOnlyList<NasFileRow>>.Ok(await inventoryRepository.GetNasFilesAsync(cancellationToken));

    public Task<IReadOnlyDictionary<string, NasBoxTotal>> GetNasBoxTotalsAsync(CancellationToken cancellationToken) =>
        inventoryRepository.GetNasBoxTotalsAsync(cancellationToken);

    public async Task<ServiceResult<IReadOnlyList<LeaderSummaryRow>>> GetLeaderSummaryAsync(
        DateOnly? from, DateOnly? to, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.CanImportInventory)
            return ServiceResult<IReadOnlyList<LeaderSummaryRow>>.Fail("Solo el administrador puede consultar el resumen de lÃ­deres operativos.", 403);
        if (from > to || to == DateOnly.MaxValue)
            return ServiceResult<IReadOnlyList<LeaderSummaryRow>>.Fail("El rango de fechas no es vÃ¡lido.", 400);
        var (fromUtc, toUtc) = DateRange(from, to);
        var rows = await coordinatorRepository.GetLeaderSummaryAsync(fromUtc, toUtc, cancellationToken);
        if (from is not null || to is not null) return ServiceResult<IReadOnlyList<LeaderSummaryRow>>.Ok(rows);
        // Cajas realizadas, expedientes e imágenes totales de cada líder salen del NAS (cajas de la planimetría).
        var nas = await inventoryRepository.GetNasLeaderTotalsAsync(cancellationToken);
        return ServiceResult<IReadOnlyList<LeaderSummaryRow>>.Ok(rows.Select(row =>
        {
            var mine = nas.GetValueOrDefault(row.UserId);
            return row with
            {
                CajasRealizadas = mine?.Boxes ?? 0, Expedientes = mine?.Files ?? 0, PaginasTotal = mine?.Pages ?? 0,
                ExpedientesProcesados = Math.Min(row.ExpedientesProcesados, mine?.Files ?? 0)
            };
        }).ToList());
    }

    public async Task<ServiceResult<IReadOnlyList<CoordinatorAnalystLoad>>> GetCoordinatorAnalystsAsync(
        int? coordinatorUserId, DateOnly? from, DateOnly? to, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsQualityCoordinator)
            return ServiceResult<IReadOnlyList<CoordinatorAnalystLoad>>.Fail("Solo el líder operativo puede consultar la carga por analista.", 403);
        if (from > to || to == DateOnly.MaxValue)
            return ServiceResult<IReadOnlyList<CoordinatorAnalystLoad>>.Fail("El rango de fechas no es válido.", 400);
        coordinatorUserId = actor.UserId;
        var (fromUtc, toUtc) = DateRange(from, to);
        return ServiceResult<IReadOnlyList<CoordinatorAnalystLoad>>.Ok(
            await coordinatorRepository.GetCoordinatorAnalystsAsync(coordinatorUserId, fromUtc, toUtc, cancellationToken));
    }

    public async Task<ServiceResult<IReadOnlyList<CoordinatorBoxSummary>>> GetCoordinatorBoxesAsync(
        string queue, int? assignedUserId, string assignmentState, string? query, DateOnly? from, DateOnly? to,
        Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsQualityCoordinator)
            return ServiceResult<IReadOnlyList<CoordinatorBoxSummary>>.Fail("Solo el líder operativo puede consultar las bandejas.", 403);
        queue = queue.Trim().ToLowerInvariant();
        assignmentState = assignmentState.Trim().ToLowerInvariant();
        if (queue is not ("assigned" or "leader" or "mine" or "by-user") || assignmentState is not ("all" or "assigned" or "unassigned")
            || from > to || to == DateOnly.MaxValue || (query?.Length ?? 0) > 250)
            return ServiceResult<IReadOnlyList<CoordinatorBoxSummary>>.Fail("Revisa los filtros de la bandeja.", 400);
        // "leader" es el nombre anterior de la cola "assigned" (cajas que el administrador asignó al líder operativo).
        if (queue == "leader") queue = "assigned";
        if (queue == "mine") { assignedUserId = actor.UserId; assignmentState = "assigned"; }
        if (queue == "assigned") assignedUserId = null;
        if (queue == "by-user" && assignedUserId is int selected
            && await empresaRepository.GetEmpresaAccessAsync(selected, actor.EmpresaId, false, cancellationToken) is null)
            return ServiceResult<IReadOnlyList<CoordinatorBoxSummary>>.Fail("El usuario no pertenece a la empresa activa.", 400);
        int? coordinatorUserId = queue == "mine" ? null : actor.UserId;
        var (fromUtc, toUtc) = DateRange(from, to);
        return ServiceResult<IReadOnlyList<CoordinatorBoxSummary>>.Ok(await coordinatorRepository.GetCoordinatorBoxesAsync(
            coordinatorUserId, assignedUserId, assignmentState, query?.Trim(), fromUtc, toUtc, cancellationToken, queue == "mine"));
    }

    public async Task<ServiceResult<QualityRecordValidation>> GetQualityValidationAsync(long key, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!actor.IsQualityUser && !actor.IsQualityCoordinator && !actor.IsSuperAdmin)
            return ServiceResult<QualityRecordValidation>.Fail("No tienes acceso a las validaciones de calidad.", 403);
        if (key <= 0)
            return ServiceResult<QualityRecordValidation>.Fail("El expediente no es válido.", 400);
        var validation = await qualityRepository.GetQualityValidationAsync(key,
            actor.IsQualityUser ? actor.UserId : null, cancellationToken);
        return validation is null
            ? ServiceResult<QualityRecordValidation>.Fail("El expediente no está disponible en la empresa activa.", 404)
            : ServiceResult<QualityRecordValidation>.Ok(validation);
    }

    public async Task<ServiceResult<bool>> RecordQualityOpenAsync(long key, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!actor.IsQualityUser)
            return ServiceResult<bool>.Fail("Solo el digitalizador asignado puede abrir el expediente.", 403);
        if (key <= 0)
            return ServiceResult<bool>.Fail("El expediente no es válido.", 400);
        return (await qualityRepository.RecordQualityOpenAsync(key, actor.UserId, clock.GetUtcNow(), cancellationToken)) switch
        {
            "opened" or "unchanged" => ServiceResult<bool>.Ok(true),
            "unavailable" => ServiceResult<bool>.Fail("No se encontró un expediente asignado a tu cuenta.", 404),
            _ => ServiceResult<bool>.Fail("El expediente cambió. Actualiza la bandeja e inténtalo de nuevo.", 409)
        };
    }

    public async Task<ServiceResult<bool>> SaveQualityBoxReviewAsync(string boxCode, bool complete, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!actor.IsQualityUser)
            return ServiceResult<bool>.Fail("Solo el digitalizador asignado puede operar la caja.", 403);
        boxCode = boxCode.Trim();
        if (boxCode.Length is 0 or > MaximumTextLength)
            return ServiceResult<bool>.Fail("El código de caja no es válido.", 400);
        return (await qualityRepository.SaveQualityBoxReviewAsync(boxCode, actor.UserId, complete, clock.GetUtcNow(), cancellationToken)) switch
        {
            "saved" or "unchanged" => ServiceResult<bool>.Ok(true),
            "unavailable" => ServiceResult<bool>.Fail("No se encontró una caja asignada a tu cuenta.", 404),
            "invalid-format" => ServiceResult<bool>.Fail("No se puede continuar ni cerrar la caja porque existe un archivo TIFF/no-PDF. Únicamente se admite PDF.", 422),
            "low-dpi" => ServiceResult<bool>.Fail("La caja tiene archivos por debajo del DPI mínimo sin una excepción aprobada.", 422),
            "not-started" => ServiceResult<bool>.Fail("Inicia todos los expedientes pendientes antes de cerrar la caja.", 409),
            _ => ServiceResult<bool>.Fail("La caja cambió mientras se guardaba. Actualiza e inténtalo de nuevo.", 409)
        };
    }

    public async Task<ServiceResult<bool>> RecordQualityBoxOpenAsync(string boxCode, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!actor.IsQualityUser)
            return ServiceResult<bool>.Fail("Solo el digitalizador asignado puede abrir la caja.", 403);
        boxCode = boxCode.Trim();
        if (boxCode.Length is 0 or > MaximumTextLength)
            return ServiceResult<bool>.Fail("El código de caja no es válido.", 400);
        return (await qualityRepository.RecordQualityBoxOpenAsync(boxCode, actor.UserId, clock.GetUtcNow(), cancellationToken)) switch
        {
            "opened" or "unchanged" => ServiceResult<bool>.Ok(true),
            "unavailable" => ServiceResult<bool>.Fail("No se encontró una caja asignada a tu cuenta.", 404),
            _ => ServiceResult<bool>.Fail("La caja cambió. Actualiza la bandeja e inténtalo de nuevo.", 409)
        };
    }

    public async Task<ServiceResult<bool>> SaveReviewAsync(long key, bool complete, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!actor.IsQualityUser)
            return ServiceResult<bool>.Fail("Solo el digitalizador asignado puede registrar la revisión.", 403);
        return (await qualityRepository.SaveReviewAsync(key, actor.UserId, complete, clock.GetUtcNow(), cancellationToken)) switch
        {
            "saved" or "unchanged" => ServiceResult<bool>.Ok(true),
            "unavailable" => ServiceResult<bool>.Fail("No se encontró un registro asignado a tu cuenta.", 404),
            "not-started" => ServiceResult<bool>.Fail("Inicia la revisión antes de completarla.", 409),
            "invalid-format" => ServiceResult<bool>.Fail("No se puede continuar con el proceso ni cerrar el archivo porque existe un archivo en formato TIFF/no-PDF. Únicamente se admite formato PDF.", 422),
            "low-dpi" => ServiceResult<bool>.Fail("Hay archivos por debajo del DPI mínimo de la empresa sin una excepción aprobada.", 422),
            _ => ServiceResult<bool>.Fail("El registro cambió. Actualiza los datos e inténtalo de nuevo.", 409)
        };
    }

    public async Task<ServiceResult<IReadOnlyList<CoordinatorOption>>> GetCoordinatorOptionsAsync(Actor actor,
        CancellationToken cancellationToken) =>
        actor.CanImportInventory
            ? ServiceResult<IReadOnlyList<CoordinatorOption>>.Ok(await assignmentRepository.GetCoordinatorOptionsAsync(cancellationToken))
            : ServiceResult<IReadOnlyList<CoordinatorOption>>.Fail("Solo el administrador puede asignar cajas a líderes operativos.", 403);

    public async Task<ServiceResult<IReadOnlyList<CoordinatorBoxAssignment>>> GetCoordinatorBoxAssignmentsAsync(
        string? query, string state, int? coordinatorUserId, string? leader, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.CanImportInventory)
            return ServiceResult<IReadOnlyList<CoordinatorBoxAssignment>>.Fail("Solo el administrador puede asignar cajas a líderes operativos.", 403);
        state = state.Trim().ToLowerInvariant();
        if (state is not ("all" or "assigned" or "unassigned") || (query?.Length ?? 0) > 250 || (leader?.Length ?? 0) > 250)
            return ServiceResult<IReadOnlyList<CoordinatorBoxAssignment>>.Fail("Revisa los filtros de la bandeja.", 400);
        return ServiceResult<IReadOnlyList<CoordinatorBoxAssignment>>.Ok(await assignmentRepository.GetCoordinatorBoxAssignmentsAsync(
            new CoordinatorBoxAssignmentQuery(query?.Trim(), state, coordinatorUserId, leader?.Trim()), cancellationToken));
    }

    public async Task<ServiceResult<BoxAssignmentBatchResult>> AssignBoxesToCoordinatorAsync(
        IReadOnlyList<string> boxCodes, int? coordinatorUserId, string? qualityMode, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.CanImportInventory)
            return ServiceResult<BoxAssignmentBatchResult>.Fail("Solo el administrador puede asignar cajas a líderes operativos.", 403);
        if (boxCodes.Count is < 1 or > 200 || boxCodes.Any(code => string.IsNullOrWhiteSpace(code) || code.Trim().Length > MaximumTextLength))
            return ServiceResult<BoxAssignmentBatchResult>.Fail("Selecciona entre 1 y 200 cajas válidas.", 400);
        if (coordinatorUserId is int id
            && !(await assignmentRepository.GetCoordinatorOptionsAsync(cancellationToken)).Any(option => option.UserId == id))
            return ServiceResult<BoxAssignmentBatchResult>.Fail("Selecciona un líder operativo activo de este proyecto.", 404);
        return ServiceResult<BoxAssignmentBatchResult>.Ok(await assignmentRepository.AssignBoxesToCoordinatorAsync(
            boxCodes, coordinatorUserId, actor.UserId, clock.GetUtcNow(), cancellationToken,
            removeQualityAssignments: coordinatorUserId is null && string.Equals(qualityMode, "remove", StringComparison.OrdinalIgnoreCase)));
    }

    public async Task<ServiceResult<AssignmentImportSummary>> ImportCoordinatorAssignmentsAsync(string fileName,
        IReadOnlyList<AssignmentSpreadsheetRow> rows, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.CanImportInventory)
            return ServiceResult<AssignmentImportSummary>.Fail("Solo el administrador puede asignar cajas a líderes operativos.", 403);
        if (rows.Count is < 1 or > 10_000 || fileName.Length > 260)
            return ServiceResult<AssignmentImportSummary>.Fail("El archivo debe incluir entre 1 y 10 000 filas y un nombre válido.", 400);
        if (rows.Select(row => row.RowNumber).Distinct().Count() != rows.Count)
            return ServiceResult<AssignmentImportSummary>.Fail("El archivo contiene números de fila repetidos.", 400);
        return ServiceResult<AssignmentImportSummary>.Ok(await assignmentRepository.ImportCoordinatorAssignmentsAsync(
            fileName, rows, actor.UserId, clock.GetUtcNow(), cancellationToken));
    }

    public async Task<ServiceResult<IReadOnlySet<int>>> GetManagerUsersAsync(int managerId, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.HasCompanyWideAccess) return ServiceResult<IReadOnlySet<int>>.Fail("Solo un administrador puede consultar las asignaciones de equipo.", 403);
        return ServiceResult<IReadOnlySet<int>>.Ok(await userRepository.GetManagedUserIdsAsync(managerId, cancellationToken));
    }

    public async Task<ServiceResult<bool>> ManageManagerUserAsync(int managerId, int userId, bool add, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.HasCompanyWideAccess) return ServiceResult<bool>.Fail("Solo un administrador puede modificar las asignaciones de equipo.", 403);
        if (managerId == userId) return ServiceResult<bool>.Fail("Una persona no puede supervisarse a sí misma.", 400);
        var tenantUsers = await userRepository.GetUsersAsync(cancellationToken);
        var manager = tenantUsers.SingleOrDefault(user => user.Id == managerId);
        var user = tenantUsers.SingleOrDefault(user => user.Id == userId);
        if (manager is not { IsActive: true } || !manager.HasAdministratorAccess)
            return ServiceResult<bool>.Fail("La cuenta indicada como líder operativo no existe o no está activa.", 404);
        if (user is not { IsActive: true } || user.HasAdministratorAccess)
            return ServiceResult<bool>.Fail("La persona asignada no existe, está inactiva o tiene rol administrador.", 404);
        await userRepository.SaveManagerUserLinkAsync(managerId, userId, add, cancellationToken);
        return ServiceResult<bool>.Ok(true);
    }

    private async Task<IReadOnlySet<int>> GetScopeAsync(Actor actor, CancellationToken cancellationToken)
    {
        if (actor.IsManager) return await userRepository.GetManagedUserIdsAsync(actor.UserId, cancellationToken);
        if (actor.HasCompanyWideAccess) return new HashSet<int>();
        return new HashSet<int> { actor.UserId };
    }

    private static bool CanSee(ProductionEntry record, Actor actor, IReadOnlySet<int> scope) =>
        actor.HasCompanyWideAccess || record.AssignedUserId is int userId && scope.Contains(userId);

    /// <summary>Llave de comparación de un expediente en una carga: (CAJA PROC, ID), sin espacios a los lados.</summary>
    private static string RecordKey(string box, string id) => $"{box.Trim()}\n{id.Trim()}";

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

    public static (DateTimeOffset? FromUtc, DateTimeOffset? ToUtc) DateRange(DateOnly? from, DateOnly? to)
    {
        var zoneId = OperatingSystem.IsWindows() ? "SA Pacific Standard Time" : "America/Bogota";
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        DateTimeOffset? fromUtc = from is null ? null : new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(from.Value.ToDateTime(TimeOnly.MinValue), zone), TimeSpan.Zero);
        DateTimeOffset? toUtc = to is null ? null : new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), zone), TimeSpan.Zero);
        return (fromUtc, toUtc);
    }
}
