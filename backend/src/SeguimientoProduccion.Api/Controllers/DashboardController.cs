using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Application.Services;

namespace SeguimientoProduccion.Api.Controllers;

[Route("api/dashboard")]
[Authorize]
public sealed class DashboardController(ProductionService production) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] int? userId, [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to, CancellationToken cancellationToken) =>
        FromResult(await production.GetDashboardAsync(userId, from, to, CurrentActor, cancellationToken));
}
