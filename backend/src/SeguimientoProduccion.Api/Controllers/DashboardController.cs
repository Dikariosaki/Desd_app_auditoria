using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Application.Services;

namespace SeguimientoProduccion.Api.Controllers;

[Route("api/dashboard")]
[Authorize]
public sealed class DashboardController(ProductionService production, AuditResultsService auditResults) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] int? userId, [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to, CancellationToken cancellationToken, [FromQuery] string? status = null, [FromQuery] int page = 1) =>
        FromResult(await production.GetDashboardAsync(userId, from, to, CurrentActor, cancellationToken, status, page));

    [HttpGet("results")]
    public async Task<IActionResult> GetResults([FromQuery] int? userId, CancellationToken cancellationToken) =>
        FromResult(await auditResults.GetDashboardAsync(userId, CurrentActor, cancellationToken));

    [HttpGet("results/{resultId:int}/files")]
    public async Task<IActionResult> GetResultFiles(int resultId, CancellationToken cancellationToken) =>
        FromResult(await auditResults.GetFilesAsync(resultId, CurrentActor, cancellationToken));

    [HttpGet("results/{resultId:int}/files/{fileId:int}/pages")]
    public async Task<IActionResult> GetResultPages(int resultId, int fileId, CancellationToken cancellationToken) =>
        FromResult(await auditResults.GetPagesAsync(resultId, fileId, CurrentActor, cancellationToken));
}
