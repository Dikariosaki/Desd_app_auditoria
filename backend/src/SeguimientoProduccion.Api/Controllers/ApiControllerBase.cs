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
            var isSuperAdmin = bool.TryParse(User.FindFirstValue("is_super_admin"), out var superAdmin) && superAdmin;
            var isGlobalAdmin = User.FindFirstValue("global_admin") == "true" && isSuperAdmin;
            if (!int.TryParse(User.FindFirstValue("empresa_id"), out var empresaId)) empresaId = 0;
            if (empresaId <= 0 && !isGlobalAdmin)
                throw new InvalidOperationException("La solicitud no tiene una empresa seleccionada.");
            return new Actor(id, role, isAdmin, empresaId, isSuperAdmin);
        }
    }

    protected IActionResult FromResult<T>(ServiceResult<T> result, Func<T, IActionResult>? success = null)
    {
        if (!result.IsSuccess) return StatusCode(result.StatusCode, new { error = result.Error });
        return success is null ? Ok(result.Value) : success(result.Value!);
    }
}
