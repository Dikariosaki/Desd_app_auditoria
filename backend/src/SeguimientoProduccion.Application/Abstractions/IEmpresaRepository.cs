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
    /// <summary>Usuario y su rol en la empresa en UNA consulta (validación de cada petición autenticada).</summary>
    Task<SessionAccess?> GetSessionAccessAsync(int userId, int? empresaId, CancellationToken cancellationToken);
}

/// <summary>Role: rol normalizado en la empresa (admin para super administradores); null si no tiene acceso a ella.</summary>
public sealed record SessionAccess(string Username, bool IsActive, bool IsSuperAdmin, string? Role);
