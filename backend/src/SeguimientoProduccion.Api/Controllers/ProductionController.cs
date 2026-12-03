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

    [HttpPost("{id}/start")]
    public async Task<IActionResult> StartWork(string id, CancellationToken cancellationToken) =>
        FromResult(await production.StartWorkAsync(id, CurrentActor, cancellationToken), _ => NoContent());

    [HttpPost("{id}/complete")]
    public async Task<IActionResult> CompleteWork(string id, CancellationToken cancellationToken) =>
        FromResult(await production.CompleteWorkAsync(id, CurrentActor, cancellationToken), _ => NoContent());
}
