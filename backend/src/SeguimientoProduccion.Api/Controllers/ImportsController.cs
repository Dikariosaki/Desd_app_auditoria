using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;

namespace SeguimientoProduccion.Api.Controllers;

[Route("api/imports")]
[Authorize(Roles = "admin,encargado,manager")]
public sealed class ImportsController(ProductionSpreadsheetReader reader, ProductionService production) : ApiControllerBase
{
    [HttpGet("template")]
    public IActionResult Template([FromQuery] string kind = "inventory")
    {
        var observations = kind.Equals("observations", StringComparison.OrdinalIgnoreCase);
        if (!observations && !kind.Equals("inventory", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "kind debe ser inventory u observations." });
        var bytes = reader.CreateTemplate(observations);
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"plantilla-{kind}.xlsx");
    }

    [HttpPost("inventory")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024)]
    public async Task<IActionResult> ImportInventory(IFormFile? file, CancellationToken cancellationToken)
    {
        var invalid = ValidateFile(file);
        if (invalid is not null) return invalid;
        try
        {
            await using var stream = file!.OpenReadStream();
            var parsed = reader.ReadInventory(stream);
            if (parsed.Errors.Count > 0) return UnprocessableEntity(FailedSummary("Inventario", parsed.Errors));
            if (parsed.Rows.Count == 0)
                return UnprocessableEntity(FailedSummary("Inventario", [new ImportRowError(0, null, "El archivo no contiene filas de datos.")]));
            var result = await production.ImportInventoryAsync(file.FileName, parsed.Rows, CurrentActor, cancellationToken);
            return result.Succeeded ? Ok(result) : UnprocessableEntity(result);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or ArgumentException)
        {
            return UnprocessableEntity(FailedSummary("Inventario", [new ImportRowError(0, null, "No se pudo leer el archivo Excel. Usa un libro .xlsx válido.")]));
        }
    }

    [HttpPost("observations")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024)]
    public async Task<IActionResult> ImportObservations(IFormFile? file, CancellationToken cancellationToken)
    {
        var invalid = ValidateFile(file);
        if (invalid is not null) return invalid;
        try
        {
            await using var stream = file!.OpenReadStream();
            var parsed = reader.ReadObservations(stream);
            if (parsed.Errors.Count > 0) return UnprocessableEntity(FailedSummary("Observaciones", parsed.Errors));
            if (parsed.Rows.Count == 0)
                return UnprocessableEntity(FailedSummary("Observaciones", [new ImportRowError(0, null, "El archivo no contiene filas de datos.")]));
            var result = await production.ImportObservationsAsync(file.FileName, parsed.Rows, CurrentActor, cancellationToken);
            return result.Succeeded ? Ok(result) : StatusCode(207, result);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or ArgumentException)
        {
            return UnprocessableEntity(FailedSummary("Observaciones", [new ImportRowError(0, null, "No se pudo leer el archivo Excel. Usa un libro .xlsx válido.")]));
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

    private static ImportSummary FailedSummary(string kind, IReadOnlyList<ImportRowError> errors) =>
        new(false, kind, 0, 0, errors.Count, errors);
}
