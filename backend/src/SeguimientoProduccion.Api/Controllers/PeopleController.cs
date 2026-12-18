using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Api.Contracts;
using SeguimientoProduccion.Application.Services;

namespace SeguimientoProduccion.Api.Controllers;

[Route("api/people")]
[Authorize]
public sealed class PeopleController(ProductionService production) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var result = await production.GetVisiblePeopleAsync(CurrentActor, cancellationToken);
        return FromResult(result, users => Ok(users.Select(user => new PersonResponse(user.Id, user.Username,
            user.HasAdministratorAccess ? "admin" : user.Role, user.DisplayName)).ToArray()));
    }
}
