using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class UserRepository(ProductionDbContext db) : IUserRepository
{
    public Task<AppUser?> FindUserByUsernameAsync(string username, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(user => user.Username == username, cancellationToken);

    public Task<AppUser?> FindUserByIdAsync(int id, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(user => user.Id == id, cancellationToken);

    public Task<AppUser?> FindGlobalUserByIdAsync(int id, CancellationToken cancellationToken) =>
        db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(user => user.Id == id, cancellationToken);

    public Task<bool> HasAnyUsersAsync(CancellationToken cancellationToken) =>
        db.Users.IgnoreQueryFilters().AnyAsync(cancellationToken);

    public async Task<IReadOnlyList<AppUser>> GetUsersAsync(CancellationToken cancellationToken)
    {
        var users = await (from membership in db.EmpresaUsuarios.AsNoTracking()
                           join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
                           where membership.EmpresaId == db.CurrentEmpresaId
                           orderby user.Username
                           select new { User = user, membership.Role, membership.IsActive }).ToListAsync(cancellationToken);
        return users.Select(item =>
        {
            var copy = new AppUser { Id = item.User.Id, Username = item.User.Username, PasswordHash = item.User.PasswordHash,
                Role = RoleNames.Normalize(item.Role), IsAdmin = RoleNames.IsAdministrator(item.Role), IsActive = item.User.IsActive && item.IsActive,
                IsSuperAdmin = item.User.IsSuperAdmin, CreatedAt = item.User.CreatedAt, UpdatedAt = item.User.UpdatedAt,
                FirstName = item.User.FirstName, LastName = item.User.LastName };
            return copy;
        }).ToArray();
    }

    public async Task<IReadOnlyList<AppUser>> GetUsersForEmpresaAsync(int empresaId, CancellationToken cancellationToken)
    {
        var users = await (from membership in db.EmpresaUsuarios.IgnoreQueryFilters().AsNoTracking()
                           join user in db.Users.IgnoreQueryFilters().AsNoTracking() on membership.UserId equals user.Id
                           where membership.EmpresaId == empresaId
                           orderby user.Username
                           select new { User = user, membership.Role, membership.IsActive }).ToListAsync(cancellationToken);
        return users.Select(item => new AppUser
        {
            Id = item.User.Id,
            Username = item.User.Username,
            PasswordHash = item.User.PasswordHash,
            Role = RoleNames.Normalize(item.Role),
            IsAdmin = RoleNames.IsAdministrator(item.Role),
            IsActive = item.User.IsActive && item.IsActive,
            IsSuperAdmin = item.User.IsSuperAdmin,
            CreatedAt = item.User.CreatedAt,
            UpdatedAt = item.User.UpdatedAt,
            FirstName = item.User.FirstName,
            LastName = item.User.LastName
        }).ToArray();
    }

    public async Task<IReadOnlyList<ProjectUserRow>> GetProjectUsersAsync(CancellationToken cancellationToken)
    {
        // The legacy user and project membership role columns can have different SQL collations.
        var rows = await (from user in db.Users.IgnoreQueryFilters().AsNoTracking()
                          join membership in db.EmpresaUsuarios.IgnoreQueryFilters().AsNoTracking()
                              on user.Id equals membership.UserId into memberships
                          from membership in memberships.DefaultIfEmpty()
                          orderby user.Username, membership.EmpresaId
                          select new
                          {
                              user.Id, user.Username, user.Role, user.IsActive, user.IsSuperAdmin, user.FirstName, user.LastName,
                              EmpresaId = (int?)membership.EmpresaId,
                              MembershipRole = (string?)membership.Role,
                              MembershipActive = (bool?)membership.IsActive
                          }).ToListAsync(cancellationToken);
        return rows.Select(row =>
        {
            var role = row.MembershipRole ?? row.Role;
            var normalizedRole = RoleNames.Normalize(role);
            return new ProjectUserRow(row.Id, row.Username, normalizedRole, RoleNames.IsAdministrator(role) || row.IsSuperAdmin,
                row.IsActive && (row.MembershipActive ?? true), row.IsSuperAdmin, row.EmpresaId, row.FirstName, row.LastName);
        }).ToArray();
    }

    public async Task<IReadOnlySet<int>> GetManagedUserIdsAsync(int managerId, CancellationToken cancellationToken) =>
        (await db.ManagerUsers.AsNoTracking().Where(link => link.ManagerId == managerId)
            .Select(link => link.UserId).ToListAsync(cancellationToken)).ToHashSet();

    public async Task SaveManagerUserLinkAsync(int managerId, int userId, bool add, CancellationToken cancellationToken)
    {
        var link = await db.ManagerUsers.SingleOrDefaultAsync(item => item.ManagerId == managerId && item.UserId == userId, cancellationToken);
        if (add && link is null) db.ManagerUsers.Add(new ManagerUser { ManagerId = managerId, UserId = userId });
        else if (!add && link is not null) db.ManagerUsers.Remove(link);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveUserAsync(AppUser user, CancellationToken cancellationToken)
    {
        var empresaId = db.CurrentEmpresaId;
        if (empresaId <= 0) throw new InvalidOperationException("Se requiere una empresa activa para administrar usuarios.");
        if (user.Id == 0)
        {
            user.IsActive = true;
            user.CreatedAt = DateTime.UtcNow;
            user.UpdatedAt = user.CreatedAt;
            await AddUserWithMembershipAsync(user, empresaId, cancellationToken);
            return;
        }
        var membership = await db.EmpresaUsuarios.SingleOrDefaultAsync(item => item.EmpresaId == empresaId && item.UserId == user.Id, cancellationToken)
            ?? throw new InvalidOperationException("El usuario no pertenece a la empresa activa.");
        var existing = await db.Users.SingleOrDefaultAsync(item => item.Id == user.Id, cancellationToken)
            ?? throw new InvalidOperationException("La cuenta no existe.");
        existing.Username = user.Username;
        existing.PasswordHash = user.PasswordHash;
        existing.FirstName = UserNames.Clean(user.FirstName);
        existing.LastName = UserNames.Clean(user.LastName);
        ApplyStoredRole(existing, membership, user.Role);
        membership.IsActive = user.IsActive;
        user.UpdatedAt = existing.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Crea la cuenta y su membresía guardando el rol que entiende la API Go (coordinador = "encargado").
    /// Al terminar, el objeto vuelve a tener el rol de auditoría para la respuesta.
    /// </summary>
    private async Task AddUserWithMembershipAsync(AppUser user, int empresaId, CancellationToken cancellationToken)
    {
        var auditRole = user.Role;
        var storedRole = RoleNames.ToStorage(auditRole);
        user.Role = storedRole;
        user.IsAdmin = false;
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);
        db.EmpresaUsuarios.Add(new EmpresaUsuario { EmpresaId = empresaId, UserId = user.Id, Role = storedRole, IsActive = user.IsActive });
        await db.SaveChangesAsync(cancellationToken);
        db.Entry(user).State = EntityState.Detached;
        user.Role = RoleNames.Normalize(auditRole);
        user.IsAdmin = RoleNames.IsAdministrator(auditRole);
    }

    /// <summary>Guarda el mismo rol en dbo.user (lo que lee la API Go) y en la membresía.</summary>
    private static void ApplyStoredRole(AppUser existing, EmpresaUsuario membership, string auditRole)
    {
        var storedRole = RoleNames.ToStorage(auditRole, existing.Role);
        existing.Role = storedRole;
        existing.IsAdmin = storedRole == "admin";
        membership.Role = storedRole;
    }

    public async Task SaveUserForEmpresaAsync(AppUser user, int empresaId, CancellationToken cancellationToken)
    {
        var companyIsActive = await db.Empresas.IgnoreQueryFilters()
            .Where(company => company.Id == empresaId)
            .Select(company => (bool?)company.IsActive)
            .SingleOrDefaultAsync(cancellationToken);
        if (companyIsActive is null || user.Id == 0 && !companyIsActive.Value)
            throw new InvalidOperationException("La empresa no existe o está inactiva.");

        var membership = await db.EmpresaUsuarios.IgnoreQueryFilters()
            .SingleOrDefaultAsync(item => item.EmpresaId == empresaId && item.UserId == user.Id, cancellationToken);
        if (user.Id == 0)
        {
            user.IsActive = true;
            user.IsSuperAdmin = false;
            user.CreatedAt = DateTime.UtcNow;
            user.UpdatedAt = user.CreatedAt;
            await AddUserWithMembershipAsync(user, empresaId, cancellationToken);
            return;
        }
        var existing = await db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(item => item.Id == user.Id, cancellationToken)
            ?? throw new InvalidOperationException("La cuenta no existe.");
        if (existing.IsSuperAdmin) throw new InvalidOperationException("No se puede administrar al administrador global como usuario de un tenant.");
        if (membership is null) throw new InvalidOperationException("El usuario no pertenece a la empresa seleccionada.");
        existing.Username = user.Username;
        existing.PasswordHash = user.PasswordHash;
        existing.FirstName = UserNames.Clean(user.FirstName);
        existing.LastName = UserNames.Clean(user.LastName);
        existing.UpdatedAt = DateTime.UtcNow;
        ApplyStoredRole(existing, membership, user.Role);
        membership.IsActive = user.IsActive;
        user.UpdatedAt = existing.UpdatedAt;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveUserNamesAsync(int userId, string? firstName, string? lastName, CancellationToken cancellationToken)
    {
        var existing = await db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(item => item.Id == userId, cancellationToken)
            ?? throw new InvalidOperationException("La cuenta no existe.");
        existing.FirstName = firstName;
        existing.LastName = lastName;
        existing.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveBootstrapAdminAsync(AppUser user, CancellationToken cancellationToken)
    {
        var existing = await db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(item => item.Username == user.Username, cancellationToken);
        if (existing is not null)
        {
            existing.PasswordHash = user.PasswordHash;
            existing.Role = "admin";
            existing.IsAdmin = false;
            existing.IsSuperAdmin = true;
            existing.IsActive = true;
            existing.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        user.IsAdmin = false;
        user.IsSuperAdmin = true;
        user.CreatedAt = DateTime.UtcNow;
        user.UpdatedAt = user.CreatedAt;
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);
    }
}
