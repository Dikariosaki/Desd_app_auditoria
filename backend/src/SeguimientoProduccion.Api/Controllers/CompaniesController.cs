using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Api.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Api.Controllers;

[Route("api/admin/companies")]
[Route("api/empresas")]
[Authorize(Policy = CompaniesController.Policy)]
public sealed class CompaniesController(EmpresaService empresas) : ApiControllerBase
{
    public const string Policy = "ManageCompanies";

    [HttpGet]
    public async Task<IActionResult> GetCompanies(CancellationToken cancellationToken) =>
        Ok((await empresas.GetAllAsync(cancellationToken)).Select(ToResponse).ToArray());

    [HttpPost]
    public async Task<IActionResult> CreateCompany(EmpresaSaveRequest request, CancellationToken cancellationToken)
    {
        var company = await empresas.CreateAsync(ToEmpresa(request), cancellationToken);
        return Created("/api/admin/companies", ToResponse(company));
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> UpdateCompany(int id, EmpresaSaveRequest request, CancellationToken cancellationToken)
    {
        var company = await empresas.UpdateAsync(id, ToEmpresa(request), cancellationToken);
        return company is null ? NotFound() : Ok(ToResponse(company));
    }

    private static Empresa ToEmpresa(EmpresaSaveRequest request) => new()
    {
        Nombre = request.Nombre.Trim(),
        NombreProducto = string.IsNullOrWhiteSpace(request.NombreProducto) ? null : request.NombreProducto.Trim(),
        Descripcion = string.IsNullOrWhiteSpace(request.Descripcion) ? null : request.Descripcion.Trim(),
        NivelConfianza = request.NivelConfianza,
        MinDpi = request.MinDpi,
        ClienteUserId = request.ClienteUserId,
        IsActive = request.IsActive
    };

    private static EmpresaResponse ToResponse(Empresa company) =>
        new(company.Id, company.Codigo, company.Nombre, company.NombreProducto, company.Descripcion,
            company.NivelConfianza, company.IsActive, company.MinDpi, company.ClienteUserId);
}
