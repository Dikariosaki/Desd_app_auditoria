using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IUserRepository
{
    Task<AppUser?> FindUserByUsernameAsync(string username, CancellationToken cancellationToken);
    Task<AppUser?> FindUserByIdAsync(int id, CancellationToken cancellationToken);
    Task<AppUser?> FindGlobalUserByIdAsync(int id, CancellationToken cancellationToken);
    Task<bool> HasAnyUsersAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<AppUser>> GetUsersAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<AppUser>> GetUsersForEmpresaAsync(int empresaId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProjectUserRow>> GetProjectUsersAsync(CancellationToken cancellationToken);
    Task<IReadOnlySet<int>> GetManagedUserIdsAsync(int managerId, CancellationToken cancellationToken);
    Task SaveManagerUserLinkAsync(int managerId, int userId, bool add, CancellationToken cancellationToken);
    Task SaveUserAsync(AppUser user, CancellationToken cancellationToken);
    Task SaveUserForEmpresaAsync(AppUser user, int empresaId, CancellationToken cancellationToken);
    /// <summary>Guarda solo nombres y apellidos de una cuenta (el llamador ya validó que pertenece a su empresa).</summary>
    Task SaveUserNamesAsync(int userId, string? firstName, string? lastName, CancellationToken cancellationToken);
    Task SaveBootstrapAdminAsync(AppUser user, CancellationToken cancellationToken);
}
