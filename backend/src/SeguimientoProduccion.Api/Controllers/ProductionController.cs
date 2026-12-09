using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Api.Contracts;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;

namespace SeguimientoProduccion.Api.Controllers;

[Route("api/production")]
[Authorize]
public sealed class ProductionController(ProductionService production) : ApiControllerBase
{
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
        [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
    {
        var result = await production.GetInventoryBoxesAsync(new ProductionSearch(query, userId, from, to, 500),
            page, pageSize, CurrentActor, cancellationToken);
        return FromResult(result, value => Ok(value));
    }

    [HttpGet("inventory/boxes/files")]
    public async Task<IActionResult> InventoryFiles([FromQuery] string box, [FromQuery] string? query,
        [FromQuery] int? userId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, [FromQuery] string? focusId = null,
        CancellationToken cancellationToken = default)
    {
        var result = await production.GetInventoryFilesAsync(box, new ProductionSearch(query, userId, from, to, 500),
            page, pageSize, CurrentActor, cancellationToken, focusId);
        return FromResult(result, value => Ok(value));
    }

    [HttpGet("inventory/records")]
    public async Task<IActionResult> InventoryRecords([FromQuery, StringLength(250)] string? reception,
        [FromQuery, StringLength(250)] string? type, [FromQuery, StringLength(250)] string? leader,
        [FromQuery, Range(1, int.MaxValue)] int? responsibleId,
        [FromQuery] bool unassigned = false, [FromQuery] int page = 1, CancellationToken cancellationToken = default)
    {
        var filters = new ProductionInventoryFilters(reception, type, leader, responsibleId, unassigned);
        var result = await production.GetInventoryRecordsAsync(filters, page, CurrentActor, cancellationToken);
        return Ok(new { Items = result.Items.Select(ProductionRecordResponse.From), result.Page, result.PageSize, result.Total });
    }

    [HttpPost("inventory/records/statuses")]
    public async Task<IActionResult> InventoryStatuses(InventoryStatusesRequest request, CancellationToken cancellationToken) =>
        FromResult(await production.GetInventoryStatusesAsync(request.Ids, CurrentActor, cancellationToken));

    [HttpGet("inventory/records/by-id")]
    public Task<IActionResult> InventoryRecordById([FromQuery] string id, CancellationToken cancellationToken) =>
        GetById(id, includeAudit: false, cancellationToken);

    [HttpPost("inventory/records")]
    [Authorize(Roles = "admin,encargado,manager")]
    public async Task<IActionResult> CreateInventoryRecord(InventoryRecordCreateRequest request, CancellationToken cancellationToken)
    {
        var row = new ProductionSpreadsheetRow(1, request.ReceptionDate ?? "", request.PysBox?.Trim() ?? "",
            request.ProcessingBox?.Trim() ?? "", request.Id, request.SeriesOrSubseries?.Trim() ?? "",
            request.StorageUnit?.Trim() ?? "", request.Type?.Trim() ?? "", request.Number?.Trim() ?? "",
            request.Observations?.Trim() ?? "", request.Additional?.Trim() ?? "", request.Leader?.Trim() ?? "");
        return FromResult(await production.CreateInventoryRecordAsync(row, CurrentActor, cancellationToken),
            id => CreatedAtAction(nameof(GetById), new { id }, new { id }));
    }

    [HttpGet("inventory/files/{id}/pages")]
    public async Task<IActionResult> InventoryFilePages(string id, CancellationToken cancellationToken)
    {
        var result = await production.GetInventoryFilePagesAsync(id, CurrentActor, cancellationToken);
        return FromResult(result, value => Ok(value));
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(string id, [FromQuery] bool includeAudit = true, CancellationToken cancellationToken = default)
    {
        var result = await production.FindByIdAsync(id, CurrentActor, cancellationToken, includeAudit);
        return FromResult(result, lookup => Ok(new RecordLookupResponse(lookup.Exists,
            lookup.Record is null ? null : ProductionRecordResponse.From(lookup.Record),
            lookup.Notes.Select(NoteResponse.From).ToArray(), lookup.Audit)));
    }

    [HttpPost("{id}/notes")]
    public async Task<IActionResult> AddNote(string id, AddNoteRequest request, CancellationToken cancellationToken)
    {
        var result = await production.AddNoteAsync(id, request.Kind, request.Text ?? "", CurrentActor, cancellationToken);
        return FromResult(result, note => CreatedAtAction(nameof(GetById), new { id }, NoteResponse.From(note)));
    }
}
