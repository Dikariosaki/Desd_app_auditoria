using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Api.Contracts;
using SeguimientoProduccion.Application.Services;

namespace SeguimientoProduccion.Api.Controllers;

/// <summary>Settings of the active company that its administrator (coordinator) may change.</summary>
[Route("api/admin/company/settings")]
[Authorize]
public sealed class CompanySettingsController(EmpresaService empresas) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetSettings(CancellationToken cancellationToken) =>
        FromResult(await empresas.GetSettingsAsync(CurrentActor, cancellationToken));

    [HttpPut]
    public async Task<IActionResult> UpdateSettings(CompanySettingsRequest request, CancellationToken cancellationToken) =>
        FromResult(await empresas.UpdateSettingsAsync(request.MinDpi, CurrentActor, cancellationToken));
}
