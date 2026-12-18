using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Api.Contracts;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;

namespace SeguimientoProduccion.Api.Controllers;

[Route("api/production")]
[Authorize]
public sealed class ProductionController(ProductionService production) : ApiControllerBase
{
    [HttpPost("dpi-overrides")]
    public async Task<IActionResult> ApproveDpiOverride(DpiOverrideRequest request, AuditResultsService auditResults,
        CancellationToken cancellationToken) =>
        FromResult(await auditResults.ApproveDpiOverrideAsync(request.ResultFileId, request.ProductionRecordKey,
            request.Reason, CurrentActor, DateTimeOffset.UtcNow, cancellationToken), _ => NoContent());

    [HttpDelete("dpi-overrides")]
    public async Task<IActionResult> RevokeDpiOverride(DpiOverrideRevokeRequest request, AuditResultsService auditResults,
        CancellationToken cancellationToken) =>
        FromResult(await auditResults.RevokeDpiOverrideAsync(request.ResultFileId, request.ProductionRecordKey,
            CurrentActor, DateTimeOffset.UtcNow, cancellationToken), _ => NoContent());

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] string? query, [FromQuery] int? userId,
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] int take = 100, CancellationToken cancellationToken = default)
    {
        var result = await production.SearchAsync(new ProductionSearch(query, userId, from, to, take), CurrentActor, cancellationToken);
        return FromResult(result, rows => Ok(rows.Select(ProductionRecordResponse.From).ToArray()));
    }

    [HttpGet("inventory")]
    public async Task<IActionResult> Inventory([FromQuery] string? query, [FromQuery] int? userId,
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25, [FromQuery] string assignmentState = "all",
        [FromQuery] string reviewState = "all", [FromQuery] string? processingBox = null,
        [FromQuery] string? collectionId = null, [FromQuery] string? loadStatus = null, [FromQuery] string? boxState = null, CancellationToken cancellationToken = default)
    {
        var result = await production.GetInventoryBoxesAsync(new ProductionSearch(query, userId, from, to, 500),
            page, pageSize, CurrentActor, cancellationToken, assignmentState, reviewState, processingBox, collectionId, loadStatus, boxState);
        return FromResult(result, value => Ok(value));
    }

    [HttpGet("assignments/template")]
    public IActionResult AssignmentTemplate(AssignmentSpreadsheetReader reader) => !CurrentActor.IsQualityCoordinator
        ? Forbid()
        : File(reader.CreateAssignmentTemplate(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "plantilla-asignaciones.xlsx");

    [HttpGet("assignments/coordinator-records")]
    public async Task<IActionResult> CoordinatorRecordsTemplate(AssignmentSpreadsheetReader reader, CancellationToken cancellationToken) =>
        FromResult(await production.GetCoordinatorRecordsAsync(CurrentActor, cancellationToken),
            rows => File(reader.CreateCoordinatorRecordsTemplate(rows),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "cajas-asignadas.xlsx"));

    [HttpPost("assignments/import-excel")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024)]
    public async Task<IActionResult> ImportAssignments(IFormFile? file,
        AssignmentSpreadsheetReader reader, CancellationToken cancellationToken)
    {
        if (!CurrentActor.IsQualityCoordinator) return Forbid();
        if (file is null || file.Length == 0) return BadRequest(new { error = "Selecciona un archivo .xlsx." });
        if (!Path.GetExtension(file.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Solo se admiten archivos .xlsx." });
        if (file.Length > ProductionSpreadsheetReader.MaximumFileBytes)
            return BadRequest(new { error = "El archivo supera el límite de 10 MB." });
        try
        {
            await using var stream = file.OpenReadStream();
            using var workbook = new ClosedXML.Excel.XLWorkbook(stream);
            var parsed = reader.ReadAssignments(workbook);
            if (parsed.Errors.Count > 0)
                return UnprocessableEntity(new AssignmentImportSummary(0, parsed.Errors.Count, parsed.Errors));
            var result = await production.ImportAssignmentsAsync(file.FileName, parsed.Rows, CurrentActor, cancellationToken);
            return FromResult(result, value => Ok(value));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidDataException)
        {
            return BadRequest(new { error = "No se pudo leer el libro. Usa un archivo .xlsx válido." });
        }
    }

    [HttpPut("assignments/boxes")]
    public async Task<IActionResult> AssignBoxesToQuality(AssignBoxesToQualityRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await production.AssignBoxesToQualityAsync(request.BoxCodes, request.UserId, CurrentActor, cancellationToken));

    [HttpGet("coordinator-assignments/coordinators")]
    public async Task<IActionResult> CoordinatorOptions(CancellationToken cancellationToken) =>
        FromResult(await production.GetCoordinatorOptionsAsync(CurrentActor, cancellationToken));

    [HttpGet("coordinator-assignments/boxes")]
    public async Task<IActionResult> CoordinatorBoxAssignments([FromQuery] string? query = null,
        [FromQuery] string state = "all", [FromQuery] int? coordinatorUserId = null, [FromQuery] string? leader = null,
        CancellationToken cancellationToken = default) =>
        FromResult(await production.GetCoordinatorBoxAssignmentsAsync(query, state, coordinatorUserId, leader,
            CurrentActor, cancellationToken));

    [HttpPut("coordinator-assignments")]
    public async Task<IActionResult> AssignBoxesToCoordinator(AssignBoxesToCoordinatorRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await production.AssignBoxesToCoordinatorAsync(request.BoxCodes, request.CoordinatorUserId, request.QualityMode,
            CurrentActor, cancellationToken));

    [HttpGet("assignments/loaded-boxes/template")]
    public IActionResult LoadedBoxesTemplate(AssignmentSpreadsheetReader reader) => !CurrentActor.CanImportInventory
        ? Forbid()
        : File(reader.CreateLoadedBoxTemplate(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "plantilla-cajas-cargadas.xlsx");

    /// <summary>Asigna líder y digitalizador a cajas ya cargadas (Caja PROC, CAJA PYS, NOMBRE, DOCUMENTO, FECHA ENTREGA, LIDER).</summary>
    [HttpPost("assignments/loaded-boxes/import-excel")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024)]
    public async Task<IActionResult> ImportLoadedBoxes(IFormFile? file, AssignmentSpreadsheetReader reader,
        LoadedBoxAssignmentService loadedBoxes, CancellationToken cancellationToken)
    {
        if (!CurrentActor.CanImportInventory) return Forbid();
        if (file is null || file.Length == 0) return BadRequest(new { error = "Selecciona un archivo .xlsx." });
        if (!Path.GetExtension(file.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Solo se admiten archivos .xlsx." });
        if (file.Length > ProductionSpreadsheetReader.MaximumFileBytes)
            return BadRequest(new { error = "El archivo supera el límite de 10 MB." });
        try
        {
            await using var stream = file.OpenReadStream();
            using var workbook = new ClosedXML.Excel.XLWorkbook(stream);
            var parsed = reader.ReadLoadedBoxes(workbook);
            if (parsed.Errors.Count > 0)
                return UnprocessableEntity(new AssignmentImportSummary(0, parsed.Errors.Count, parsed.Errors));
            return FromResult(await loadedBoxes.ImportAsync(file.FileName, parsed.Rows, CurrentActor, cancellationToken), value => Ok(value));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidDataException)
        {
            return BadRequest(new { error = "No se pudo leer el libro. Usa un archivo .xlsx válido." });
        }
    }

    [HttpGet("coordinator-assignments/template")]
    public IActionResult CoordinatorAssignmentTemplate(AssignmentSpreadsheetReader reader) => !CurrentActor.CanImportInventory
        ? Forbid()
        : File(reader.CreateCoordinatorTemplate(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "plantilla-lideres-operativos.xlsx");

    [HttpPost("coordinator-assignments/import-excel")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024)]
    public async Task<IActionResult> ImportCoordinatorAssignments(IFormFile? file,
        AssignmentSpreadsheetReader reader, CancellationToken cancellationToken)
    {
        if (!CurrentActor.CanImportInventory) return Forbid();
        if (file is null || file.Length == 0) return BadRequest(new { error = "Selecciona un archivo .xlsx." });
        if (!Path.GetExtension(file.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Solo se admiten archivos .xlsx." });
        if (file.Length > ProductionSpreadsheetReader.MaximumFileBytes)
            return BadRequest(new { error = "El archivo supera el límite de 10 MB." });
        try
        {
            await using var stream = file.OpenReadStream();
            using var workbook = new ClosedXML.Excel.XLWorkbook(stream);
            var parsed = reader.ReadCoordinatorAssignments(workbook);
            if (parsed.Errors.Count > 0)
                return UnprocessableEntity(new AssignmentImportSummary(0, parsed.Errors.Count, parsed.Errors));
            var result = await production.ImportCoordinatorAssignmentsAsync(file.FileName, parsed.Rows, CurrentActor, cancellationToken);
            return FromResult(result, value => Ok(value));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidDataException)
        {
            return BadRequest(new { error = "No se pudo leer el libro. Usa un archivo .xlsx válido." });
        }
    }

    [HttpGet("quality-work")]
    public async Task<IActionResult> QualityWork([FromQuery] string? query, [FromQuery] string? collection,
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] string state = "all",
        [FromQuery] int page = 1, CancellationToken cancellationToken = default) =>
        FromResult(await production.GetQualityWorkAsync(new(query, collection, from, to, state, page),
            CurrentActor, cancellationToken));

    [HttpGet("quality/my-boxes")]
    public async Task<IActionResult> QualityBoxes([FromQuery] string? query, [FromQuery] string state = "all",
        [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null,
        CancellationToken cancellationToken = default) =>
        FromResult(await production.GetQualityBoxesAsync(query, state, from, to, CurrentActor, cancellationToken));

    [HttpGet("quality/boxes/{boxCode}")]
    public async Task<IActionResult> QualityBox(string boxCode, CancellationToken cancellationToken) =>
        FromResult(await production.GetQualityBoxAsync(boxCode, CurrentActor, cancellationToken));

    [HttpGet("coordinator/dashboard")]
    public async Task<IActionResult> CoordinatorDashboard([FromQuery] int? coordinatorUserId, [FromQuery] int? assignedUserId,
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken cancellationToken) =>
        FromResult(await production.GetCoordinatorDashboardAsync(coordinatorUserId, assignedUserId, from, to,
            CurrentActor, cancellationToken));

    [HttpGet("admin/leaders-summary")]
    public async Task<IActionResult> LeadersSummary([FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        CancellationToken cancellationToken) =>
        FromResult(await production.GetLeaderSummaryAsync(from, to, CurrentActor, cancellationToken));

    [HttpGet("coordinator/summary")]
    public Task<IActionResult> CoordinatorSummary([FromQuery] int? coordinatorUserId, [FromQuery] int? assignedUserId,
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken cancellationToken) =>
        CoordinatorDashboard(coordinatorUserId, assignedUserId, from, to, cancellationToken);

    [HttpGet("coordinator/analysts")]
    public async Task<IActionResult> CoordinatorAnalysts([FromQuery] int? coordinatorUserId, [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to, CancellationToken cancellationToken) =>
        FromResult(await production.GetCoordinatorAnalystsAsync(coordinatorUserId, from, to, CurrentActor, cancellationToken));

    [HttpGet("coordinator/boxes")]
    public async Task<IActionResult> CoordinatorBoxes([FromQuery] string queue = "by-user",
        [FromQuery] int? assignedUserId = null, [FromQuery] string assignmentState = "all",
        [FromQuery] string? query = null, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null,
        CancellationToken cancellationToken = default) =>
        FromResult(await production.GetCoordinatorBoxesAsync(queue, assignedUserId, assignmentState, query,
            from, to, CurrentActor, cancellationToken));

    [HttpPost("quality/boxes/{boxCode}/open")]
    public async Task<IActionResult> OpenQualityBox(string boxCode, CancellationToken cancellationToken) =>
        FromResult(await production.RecordQualityBoxOpenAsync(boxCode, CurrentActor, cancellationToken), _ => NoContent());

    [HttpGet("inventory/export")]
    public async Task<IActionResult> ExportInventory(CancellationToken cancellationToken)
    {
        var rows = await production.ReadInventoryExportAsync(CurrentActor, cancellationToken);
        return File(await InventorySpreadsheet.CreateAsync(rows, await production.GetNasBoxTotalsAsync(cancellationToken), cancellationToken),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "inventario-produccion.xlsx");
    }

    [HttpGet("inventory/nas-files/export")]
    public async Task<IActionResult> ExportNasFiles(CancellationToken cancellationToken)
    {
        var result = await production.GetNasFileInventoryAsync(CurrentActor, cancellationToken);
        return FromResult(result, rows => File(NasFilesSpreadsheet.Create(rows),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "cajas-con-archivos.xlsx"));
    }

    [HttpGet("boxes/report")]
    public async Task<IActionResult> BoxReport([FromQuery] string state = "todas", [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null, [FromQuery] string? box = null, [FromQuery] bool complete = false, CancellationToken cancellationToken = default)
    {
        var result = await production.GetBoxReportAsync(state, from, to, box, CurrentActor, cancellationToken,
            includePlanimetria: true, complete: complete);
        return FromResult(result, rows => File(BoxReportSpreadsheet.Create(rows),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "reporte-cajas.xlsx"));
    }

    [HttpGet("boxes/{boxCode}/page-report")]
    public async Task<IActionResult> BoxPageReport(string boxCode, CancellationToken cancellationToken)
    {
        var result = await production.GetBoxPageReportAsync(boxCode, CurrentActor, cancellationToken);
        return FromResult(result, rows => File(BoxPageSpreadsheet.Create(rows),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"reporte_{boxCode}.xlsx"));
    }

    [HttpGet("inventory/boxes/files")]
    public async Task<IActionResult> InventoryFiles([FromQuery] string box, [FromQuery] string? query,
        [FromQuery] int? userId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50,
        [FromQuery] string assignmentState = "all", [FromQuery] string reviewState = "all",
        [FromQuery] string? collectionId = null, [FromQuery] string? loadStatus = null, [FromQuery] string? boxState = null,
        [FromQuery] string? processingBox = null, CancellationToken cancellationToken = default)
    {
        var result = await production.GetInventoryFilesAsync(box, new ProductionSearch(query, userId, from, to, 500),
            page, pageSize, CurrentActor, cancellationToken, assignmentState, reviewState, collectionId, loadStatus, boxState, processingBox);
        return FromResult(result, value => Ok(value));
    }

    [HttpGet("inventory/records/{key:long}/metadata")]
    public async Task<IActionResult> InventoryFileMetadata(long key, CancellationToken cancellationToken) =>
        FromResult(await production.GetProductionFileMetadataAsync(key, CurrentActor, cancellationToken));

    [HttpGet("inventory/records/{key:long}/pages")]
    public async Task<IActionResult> InventoryFilePages(long key, [FromQuery] bool pendingOnly,
        CancellationToken cancellationToken, [FromQuery] int? page = null)
    {
        var result = await production.GetInventoryFilePagesAsync(key, CurrentActor, cancellationToken, pendingOnly, page);
        return FromResult(result, value => Ok(value));
    }

    /// <summary>Consulta por ID: el expediente de cada caja que tiene ese ID, con sus observaciones o faltantes.</summary>
    [HttpGet("lookup")]
    public async Task<IActionResult> Lookup([FromQuery] string id, CancellationToken cancellationToken)
    {
        var result = await production.FindByIdAsync(id ?? "", CurrentActor, cancellationToken);
        return FromResult(result, lookup => Ok(new RecordLookupResponse(lookup.Exists,
            lookup.Records.Select(ProductionRecordResponse.From).ToArray(), lookup.Notes.Select(NoteResponse.From).ToArray())));
    }

    [HttpGet("records/{key:long}")]
    public async Task<IActionResult> GetByKey(long key, CancellationToken cancellationToken) =>
        FromResult(await production.FindByKeyAsync(key, CurrentActor, cancellationToken), record => Ok(ProductionRecordResponse.From(record)));

    [HttpGet("records/{key:long}/quality-validation")]
    public async Task<IActionResult> QualityValidation(long key, CancellationToken cancellationToken) =>
        FromResult(await production.GetQualityValidationAsync(key, CurrentActor, cancellationToken));

    [HttpPost("records/{key:long}/open")]
    public async Task<IActionResult> OpenQualityRecord(long key, CancellationToken cancellationToken) =>
        FromResult(await production.RecordQualityOpenAsync(key, CurrentActor, cancellationToken), _ => NoContent());

    [HttpPost("records/{key:long}/notes")]
    public async Task<IActionResult> AddNote(long key, AddNoteRequest request, CancellationToken cancellationToken)
    {
        var result = await production.AddNoteAsync(key, "", request.Kind, request.Text ?? "", CurrentActor, cancellationToken);
        return FromResult(result, note => CreatedAtAction(nameof(GetByKey), new { key }, NoteResponse.From(note)));
    }

    /// <summary>Faltante u observación de un ID que no está en el inventario.</summary>
    [HttpPost("notes")]
    public async Task<IActionResult> AddMissingNote(AddMissingNoteRequest request, CancellationToken cancellationToken)
    {
        var result = await production.AddNoteAsync(null, request.Id, request.Kind, request.Text ?? "", CurrentActor, cancellationToken);
        return FromResult(result, note => CreatedAtAction(nameof(Lookup), new { id = note.ReferenceId }, NoteResponse.From(note)));
    }

    [HttpGet("records/{key:long}/history")]
    public async Task<IActionResult> History(long key, CancellationToken cancellationToken) =>
        FromResult(await production.GetProductionHistoryAsync(key, CurrentActor, cancellationToken));

}
