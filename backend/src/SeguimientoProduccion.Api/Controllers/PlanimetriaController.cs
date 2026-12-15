using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;

namespace SeguimientoProduccion.Api.Controllers;

/// <summary>Planimetría (PYS ↔ ARCHIVO CENTRAL) y asociación de las cajas cargadas que no están en el inventario. Solo administrador.</summary>
[Route("api/planimetria")]
[Authorize(Policy = CompaniesController.Policy)]
public sealed class PlanimetriaController(PlanimetriaService planimetria, ProductionSpreadsheetReader reader) : ApiControllerBase
{
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? query, [FromQuery] int page = 1, CancellationToken cancellationToken = default) =>
        FromResult(await planimetria.ListAsync(query, page, CurrentActor, cancellationToken));

    [HttpGet("template")]
    public IActionResult Template() => !CurrentActor.CanImportInventory
        ? Forbid()
        : File(reader.CreatePlanimetriaTemplate(), Xlsx, "plantilla-planimetria.xlsx");

    /// <summary>Excel de la planimetría (view=planimetria, con la búsqueda aplicada) o de las cajas sin asociar (view=pending).</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] string view = "planimetria", [FromQuery] string? query = null,
        CancellationToken cancellationToken = default)
    {
        if (view.Equals("pending", StringComparison.OrdinalIgnoreCase))
            return FromResult(await planimetria.GetPendingBoxesAsync(CurrentActor, cancellationToken),
                boxes => File(reader.CreatePendingBoxesExport(boxes), Xlsx, "cajas-sin-asociar.xlsx"));
        if (view.Equals("completed", StringComparison.OrdinalIgnoreCase))
            return FromResult(await planimetria.GetCompletedBoxesAsync(CurrentActor, cancellationToken),
                boxes => File(BoxReportSpreadsheet.Create(boxes), Xlsx, "cajas-completadas.xlsx"));
        if (!view.Equals("planimetria", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "view debe ser planimetria, pending o completed." });
        return FromResult(await planimetria.ExportAsync(query, CurrentActor, cancellationToken),
            rows => File(reader.CreatePlanimetriaExport(rows), Xlsx, "planimetria.xlsx"));
    }

    [HttpPost("import")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024)]
    public async Task<IActionResult> Import(IFormFile? file, CancellationToken cancellationToken)
    {
        var actor = CurrentActor;
        if (!actor.CanImportInventory) return Forbid();
        var invalid = ValidateFile(file);
        if (invalid is not null) return invalid;
        try
        {
            await using var stream = file!.OpenReadStream();
            using var workbook = new ClosedXML.Excel.XLWorkbook(stream);
            var parsed = reader.ReadPlanimetria(workbook);
            if (parsed.Errors.Count > 0) return UnprocessableEntity(Failed("Planimetría", parsed.Errors));
            return FromResult(await planimetria.ImportAsync(parsed.Rows, actor, cancellationToken), summary => Ok(summary));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidDataException)
        {
            return BadRequest(new { error = "No se pudo leer el libro. Usa un archivo .xlsx válido." });
        }
    }

    [HttpGet("pending-boxes")]
    public async Task<IActionResult> PendingBoxes(CancellationToken cancellationToken) =>
        FromResult(await planimetria.GetPendingBoxesAsync(CurrentActor, cancellationToken));

    [HttpGet("completed-boxes")]
    public async Task<IActionResult> CompletedBoxes(CancellationToken cancellationToken) =>
        FromResult(await planimetria.GetCompletedBoxesAsync(CurrentActor, cancellationToken));

    /// <summary>Datos de una caja pendiente: su Caja PYS de planimetría y los ID de los archivos ya cargados.</summary>
    [HttpGet("pending-boxes/{code}")]
    public async Task<IActionResult> PendingBox(string code, CancellationToken cancellationToken) =>
        FromResult(await planimetria.GetBoxTemplateAsync(code, CurrentActor, cancellationToken));

    /// <summary>Asocia la caja con los expedientes escritos a mano (sin Excel).</summary>
    [HttpPost("pending-boxes/{code}/records")]
    public async Task<IActionResult> AssociateBoxManually(string code, [FromBody] AssociateBoxRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await planimetria.AssociateBoxManuallyAsync(code, request.Records ?? [], CurrentActor, cancellationToken),
            summary => summary.Succeeded ? Ok(summary) : UnprocessableEntity(summary));

    public sealed record AssociateBoxRequest(IReadOnlyList<BoxRecordInput>? Records);

    [HttpGet("pending-boxes/{code}/template")]
    public async Task<IActionResult> BoxTemplate(string code, CancellationToken cancellationToken) =>
        FromResult(await planimetria.GetBoxTemplateAsync(code, CurrentActor, cancellationToken),
            data => File(reader.CreateBoxTemplate(data.PysBox, data.Code, data.Ids), Xlsx, $"inventario-caja-{data.Code}.xlsx"));

    [HttpPost("pending-boxes/{code}/associate")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024)]
    public async Task<IActionResult> AssociateBox(string code, IFormFile? file, CancellationToken cancellationToken)
    {
        var actor = CurrentActor;
        if (!actor.CanImportInventory) return Forbid();
        var invalid = ValidateFile(file);
        if (invalid is not null) return invalid;
        try
        {
            await using var stream = file!.OpenReadStream();
            using var workbook = new ClosedXML.Excel.XLWorkbook(stream);
            var parsed = reader.ReadBoxInventory(workbook);
            if (parsed.Errors.Count > 0) return UnprocessableEntity(Failed("Asociación", parsed.Errors));
            var result = await planimetria.AssociateBoxAsync(code, file.FileName, parsed.Rows, actor, cancellationToken);
            return FromResult(result, summary => summary.Succeeded ? Ok(summary) : UnprocessableEntity(summary));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidDataException)
        {
            return BadRequest(new { error = "No se pudo leer el libro. Usa un archivo .xlsx válido." });
        }
    }

    private IActionResult? ValidateFile(IFormFile? file)
    {
        if (file is null || file.Length == 0) return BadRequest(new { error = "Selecciona un archivo .xlsx." });
        if (!Path.GetExtension(file.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Solo se admiten archivos .xlsx." });
        if (file.Length > ProductionSpreadsheetReader.MaximumFileBytes)
            return BadRequest(new { error = "El archivo supera el límite de 10 MB." });
        return null;
    }

    private static ImportSummary Failed(string kind, IReadOnlyList<ImportRowError> errors) => new(false, kind, 0, 0, errors.Count, errors);
}
