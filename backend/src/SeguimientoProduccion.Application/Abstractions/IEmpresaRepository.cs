using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IEmpresaRepository
{
    Task<IReadOnlyList<EmpresaAccess>> GetEmpresasForUserAsync(int userId, bool isSuperAdmin, CancellationToken cancellationToken);
    Task<EmpresaAccess?> GetEmpresaAccessAsync(int userId, int empresaId, bool isSuperAdmin, CancellationToken cancellationToken);
    Task<IReadOnlyList<Empresa>> GetEmpresasAsync(CancellationToken cancellationToken);
    Task<Empresa> CreateEmpresaAsync(Empresa empresa, CancellationToken cancellationToken);
    Task SaveEmpresaAsync(Empresa empresa, CancellationToken cancellationToken);
    Task<Empresa?> UpdateEmpresaAsync(int id, Empresa empresa, CancellationToken cancellationToken);
    Task<Empresa?> FindEmpresaAsync(int id, CancellationToken cancellationToken);
    Task<Empresa?> UpdateEmpresaMinDpiAsync(int id, int? minDpi, CancellationToken cancellationToken);
}
