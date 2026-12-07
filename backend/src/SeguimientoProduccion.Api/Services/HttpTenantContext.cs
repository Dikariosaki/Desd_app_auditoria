using System.Security.Claims;
using SeguimientoProduccion.Application.Abstractions;

namespace SeguimientoProduccion.Api.Services;

public sealed class HttpTenantContext(IHttpContextAccessor accessor) : ITenantContext
{
    public int EmpresaId => int.TryParse(accessor.HttpContext?.User.FindFirstValue("empresa_id"), out var id) ? id : 0;
}
