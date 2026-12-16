using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Api.Controllers;

[Route("api/dashboard")]
[Authorize]
public sealed class DashboardController(ProductionService production, AuditResultsService auditResults) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] int? userId, [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to, CancellationToken cancellationToken, [FromQuery] string? status = null, [FromQuery] int page = 1) =>
        FromResult(await production.GetDashboardAsync(userId, from, to, CurrentActor, cancellationToken, status, page));

    [HttpGet("production")]
    public async Task<IActionResult> GetProduction([FromQuery] ProductionDashboardQuery filters,
        CancellationToken cancellationToken, [FromQuery] int peoplePage = 1, [FromQuery] int activityPage = 1) =>
        FromResult(await production.GetProductionOverviewAsync(filters, peoplePage, activityPage, CurrentActor, cancellationToken));

    [HttpGet("results")]
    public async Task<IActionResult> GetResults([FromQuery] int? userId, [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to, [FromQuery] string? collectionId, CancellationToken cancellationToken) =>
        FromResult(await auditResults.GetDashboardAsync(userId, from, to, collectionId, CurrentActor, cancellationToken));

    [HttpGet("results/unlinked-files")]
    public async Task<IActionResult> GetUnlinkedFiles([FromQuery] string? query, CancellationToken cancellationToken,
        [FromQuery] int page = 1) =>
        FromResult(await auditResults.GetUnlinkedFilesAsync(query, page, CurrentActor, cancellationToken));

    [HttpPut("results/files/{fileId:int}/production-link")]
    public async Task<IActionResult> LinkFile(int fileId, [FromBody] LinkAuditFileRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await auditResults.LinkFileAsync(fileId, request.ProductionRecordKey, CurrentActor, cancellationToken));

    /// <param name="ProductionRecordKey">Expediente (caja + ID = production_record.id).</param>
    public sealed record LinkAuditFileRequest(long ProductionRecordKey);

    [HttpGet("results/{resultId:int}/files")]
    public async Task<IActionResult> GetResultFiles(int resultId, CancellationToken cancellationToken) =>
        FromResult(await auditResults.GetFilesAsync(resultId, CurrentActor, cancellationToken));

    [HttpGet("results/{resultId:int}/files/{fileId:int}/pages")]
    public async Task<IActionResult> GetResultPages(int resultId, int fileId, CancellationToken cancellationToken) =>
        FromResult(await auditResults.GetPagesAsync(resultId, fileId, CurrentActor, cancellationToken));
}
