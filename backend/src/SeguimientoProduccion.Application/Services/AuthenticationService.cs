using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Application.Services;

public sealed class AuthenticationService(IProductionRepository repository, IPasswordHasher passwordHasher)
{
    public async Task<AppUser?> AuthenticateAsync(string username, string password, CancellationToken cancellationToken)
    {
        var user = await repository.FindUserByUsernameAsync(username.Trim(), cancellationToken);
        if (user is null || !user.IsActive || !passwordHasher.Verify(password, user.PasswordHash)) return null;
        return user;
    }

    public async Task<AppUser> CreateOrUpdateBootstrapAdminAsync(string username, string password, CancellationToken cancellationToken)
    {
        username = username.Trim();
        if (username.Length == 0 || username.Length > 250) throw new ArgumentException("El usuario inicial debe tener entre 1 y 250 caracteres.", nameof(username));
        if (password.Length < 12) throw new ArgumentException("La contraseña inicial debe tener al menos 12 caracteres.", nameof(password));
        var user = await repository.FindUserByUsernameAsync(username, cancellationToken) ?? new AppUser { Username = username };
        user.PasswordHash = passwordHasher.Hash(password);
        user.Role = "admin";
        user.IsAdmin = true;
        user.IsSuperAdmin = true;
        user.IsActive = true;
        await repository.SaveBootstrapAdminAsync(user, cancellationToken);
        return user;
    }

    public async Task<IReadOnlyList<AppUser>> GetUsersAsync(CancellationToken cancellationToken) =>
        await repository.GetUsersAsync(cancellationToken);

    public Task<IReadOnlyList<AppUser>> GetUsersForEmpresaAsync(int empresaId, CancellationToken cancellationToken) =>
        repository.GetUsersForEmpresaAsync(empresaId, cancellationToken);

    public Task<IReadOnlyList<ProjectUserRow>> GetProjectUsersAsync(CancellationToken cancellationToken) =>
        repository.GetProjectUsersAsync(cancellationToken);

    public Task<bool> HasAnyUsersAsync(CancellationToken cancellationToken) => repository.HasAnyUsersAsync(cancellationToken);

    public async Task<AppUser?> GetUserAsync(int id, CancellationToken cancellationToken) =>
        await repository.FindUserByIdAsync(id, cancellationToken);

    public async Task<AppUser?> FindUserByUsernameAsync(string username, CancellationToken cancellationToken) =>
        await repository.FindUserByUsernameAsync(username.Trim(), cancellationToken);

    public async Task<IReadOnlyList<EmpresaAccess>> GetEmpresasAsync(AppUser user, CancellationToken cancellationToken) =>
        await repository.GetEmpresasForUserAsync(user.Id, user.IsSuperAdmin, cancellationToken);

    public async Task<EmpresaAccess?> GetEmpresaAccessAsync(AppUser user, int empresaId, CancellationToken cancellationToken) =>
        await repository.GetEmpresaAccessAsync(user.Id, empresaId, user.IsSuperAdmin, cancellationToken);

    public async Task<AppUser> SaveUserAsync(AppUser user, string? password, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(password)) user.PasswordHash = passwordHasher.Hash(password);
        await repository.SaveUserAsync(user, cancellationToken);
        return user;
    }

    public async Task<AppUser> SaveUserForEmpresaAsync(AppUser user, int empresaId, string? password, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(password)) user.PasswordHash = passwordHasher.Hash(password);
        await repository.SaveUserForEmpresaAsync(user, empresaId, cancellationToken);
        return user;
    }
}
