using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Application.Services;

public sealed class EmpresaService(IProductionRepository repository)
{
    public Task<IReadOnlyList<Empresa>> GetAllAsync(CancellationToken cancellationToken) =>
        repository.GetEmpresasAsync(cancellationToken);

    public Task<Empresa> CreateAsync(Empresa empresa, CancellationToken cancellationToken) =>
        repository.CreateEmpresaAsync(empresa, cancellationToken);

    public Task<Empresa?> UpdateAsync(int id, Empresa empresa, CancellationToken cancellationToken) =>
        repository.UpdateEmpresaAsync(id, empresa, cancellationToken);
}
