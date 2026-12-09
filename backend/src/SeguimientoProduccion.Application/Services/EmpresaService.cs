using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Application.Services;

public sealed class EmpresaService(IProductionRepository repository)
{
    public Task<IReadOnlyList<Empresa>> GetAllAsync(CancellationToken cancellationToken) =>
        repository.GetEmpresasAsync(cancellationToken);

    public async Task<ServiceResult<Empresa>> CreateAsync(string name, CancellationToken cancellationToken)
    {
        name = name.Trim();
        if (name.Length is 0 or > 250)
            return ServiceResult<Empresa>.Fail("El nombre debe tener entre 1 y 250 caracteres.", 400);
        return ServiceResult<Empresa>.Ok(await repository.CreateEmpresaAsync(new Empresa
        {
            Codigo = $"PENDIENTE-{Guid.NewGuid():N}",
            Nombre = name,
            IsActive = true
        }, cancellationToken));
    }

    public async Task<ServiceResult<Empresa>> UpdateAsync(int id, string name, bool isActive, CancellationToken cancellationToken)
    {
        name = name.Trim();
        if (name.Length is 0 or > 250)
            return ServiceResult<Empresa>.Fail("El nombre debe tener entre 1 y 250 caracteres.", 400);
        var company = (await repository.GetEmpresasAsync(cancellationToken)).SingleOrDefault(item => item.Id == id);
        if (company is null) return ServiceResult<Empresa>.Fail("La empresa no existe.", 404);
        company.Nombre = name;
        company.IsActive = isActive;
        await repository.SaveEmpresaAsync(company, cancellationToken);
        return ServiceResult<Empresa>.Ok(company);
    }
}
