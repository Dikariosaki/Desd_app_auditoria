using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Api.Controllers;

[ApiController]
public abstract class ApiControllerBase : ControllerBase
{
    protected Actor CurrentActor
    {
        get
        {
            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
                throw new InvalidOperationException("La solicitud autenticada no contiene un ID de usuario válido.");
            var role = User.FindFirstValue(ClaimTypes.Role) ?? "user";
            var isAdmin = bool.TryParse(User.FindFirstValue("is_admin"), out var value) && value;
            return new Actor(id, role, isAdmin);
        }
    }

    protected IActionResult FromResult<T>(ServiceResult<T> result, Func<T, IActionResult>? success = null)
    {
        if (!result.IsSuccess) return StatusCode(result.StatusCode, new { error = result.Error });
        return success is null ? Ok(result.Value) : success(result.Value!);
    }
}
