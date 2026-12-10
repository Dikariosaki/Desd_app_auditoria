using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;

namespace SeguimientoProduccion.Api.Controllers;

[Route("api/imports")]
[Authorize(Policy = CompaniesController.Policy)]
public sealed class ImportsController(ProductionSpreadsheetReader reader, ProductionService production) : ApiControllerBase
{
    [HttpGet("template")]
    public IActionResult Template([FromQuery] string kind = "inventory")
    {
        if (!CurrentActor.CanImportInventory) return Forbid();
        var observations = kind.Equals("observations", StringComparison.OrdinalIgnoreCase);
        if (!observations && !kind.Equals("inventory", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "kind debe ser inventory u observations." });
        var bytes = reader.CreateTemplate(observations);
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"plantilla-{kind}.xlsx");
    }

    [HttpPost("{kind:regex(^(auto|inventory|observations)$)}")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024)]
    public async Task<IActionResult> Import(string kind, IFormFile? file, CancellationToken cancellationToken)
    {
        kind = kind.ToLowerInvariant();
        var actor = CurrentActor;
        if (!actor.CanImportInventory) return Forbid();
        var invalid = ValidateFile(file);
        if (invalid is not null) return invalid;
        try
        {
            await using var stream = file!.OpenReadStream();
            using var workbook = new ClosedXML.Excel.XLWorkbook(stream);
            if (kind == "auto")
            {
                try { kind = ProductionSpreadsheetReader.DetectFormat(workbook); }
                catch (InvalidDataException ex) { return BadRequest(new { error = ex.Message }); }
            }
            if (kind == "inventory")
            {
                var parsed = reader.ReadInventory(workbook);
                if (parsed.Errors.Count > 0) return UnprocessableEntity(FailedSummary("Inventario", parsed.Errors));
                if (parsed.Rows.Count == 0) return BadRequest(new { error = "La hoja no contiene filas de datos." });
                var result = await production.ImportInventoryAsync(file.FileName, parsed.Rows, actor, cancellationToken);
                return result.Succeeded ? Ok(result) : UnprocessableEntity(result);
            }
            var notes = reader.ReadObservations(workbook);
            if (notes.Errors.Count > 0) return UnprocessableEntity(FailedSummary("Observaciones", notes.Errors));
            if (notes.Rows.Count == 0) return BadRequest(new { error = "La hoja no contiene filas de datos." });
            var summary = await production.ImportObservationsAsync(file.FileName, notes.Rows, actor, cancellationToken);
            return summary.Succeeded ? Ok(summary) : StatusCode(207, summary);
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
            return BadRequest(new { error = "El archivo supera el lÃ­mite de 10 MB." });
        return null;
    }

    private static ImportSummary FailedSummary(string kind, IReadOnlyList<ImportRowError> errors) =>
        new(false, kind, 0, 0, errors.Count, errors);
}
