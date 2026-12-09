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
        [FromQuery] int pageSize = 25, [FromQuery] string assignmentState = "all",
        [FromQuery] string reviewState = "all", CancellationToken cancellationToken = default)
    {
        var result = await production.GetInventoryBoxesAsync(new ProductionSearch(query, userId, from, to, 500),
            page, pageSize, CurrentActor, cancellationToken, assignmentState, reviewState);
        return FromResult(result, value => Ok(value));
    }

    [HttpGet("inventory/boxes/files")]
    public async Task<IActionResult> InventoryFiles([FromQuery] string box, [FromQuery] string? query,
        [FromQuery] int? userId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50,
        [FromQuery] string assignmentState = "all", [FromQuery] string reviewState = "all",
        CancellationToken cancellationToken = default)
    {
        var result = await production.GetInventoryFilesAsync(box, new ProductionSearch(query, userId, from, to, 500),
            page, pageSize, CurrentActor, cancellationToken, assignmentState, reviewState);
        return FromResult(result, value => Ok(value));
    }

    [HttpGet("inventory/files/{id}/pages")]
    public async Task<IActionResult> InventoryFilePages(string id, [FromQuery] bool pendingOnly,
        CancellationToken cancellationToken)
    {
        var result = await production.GetInventoryFilePagesAsync(id, CurrentActor, cancellationToken, pendingOnly);
        return FromResult(result, value => Ok(value));
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(string id, CancellationToken cancellationToken)
    {
        var result = await production.FindByIdAsync(id, CurrentActor, cancellationToken);
        return FromResult(result, lookup => Ok(new RecordLookupResponse(lookup.Exists,
            lookup.Record is null ? null : ProductionRecordResponse.From(lookup.Record), lookup.Notes.Select(NoteResponse.From).ToArray())));
    }

    [HttpPost("{id}/notes")]
    public async Task<IActionResult> AddNote(string id, AddNoteRequest request, CancellationToken cancellationToken)
    {
        var result = await production.AddNoteAsync(id, request.Kind, request.Text ?? "", CurrentActor, cancellationToken);
        return FromResult(result, note => CreatedAtAction(nameof(GetById), new { id }, NoteResponse.From(note)));
    }
}
