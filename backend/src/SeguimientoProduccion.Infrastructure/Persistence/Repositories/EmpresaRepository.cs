using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class EmpresaRepository(ProductionDbContext db) : IEmpresaRepository
{
    public async Task<IReadOnlyList<EmpresaAccess>> GetEmpresasForUserAsync(int userId, bool isSuperAdmin, CancellationToken cancellationToken)
    {
        var companies = isSuperAdmin
            ? await db.Empresas.AsNoTracking().Where(company => company.IsActive).OrderBy(company => company.Nombre).ToListAsync(cancellationToken)
            : await (from membership in db.EmpresaUsuarios.AsNoTracking()
                     join company in db.Empresas.AsNoTracking() on membership.EmpresaId equals company.Id
                     where membership.UserId == userId && membership.IsActive && company.IsActive
                     orderby company.Nombre
                     select company).ToListAsync(cancellationToken);
        var roles = isSuperAdmin ? new Dictionary<int, string>() : await db.EmpresaUsuarios.AsNoTracking()
            .Where(membership => membership.UserId == userId && membership.IsActive)
            .ToDictionaryAsync(membership => membership.EmpresaId, membership => membership.Role, cancellationToken);
        return companies.Select(company => new EmpresaAccess(company, isSuperAdmin ? "admin" : RoleNames.Normalize(roles[company.Id]))).ToArray();
    }

    public async Task<EmpresaAccess?> GetEmpresaAccessAsync(int userId, int empresaId, bool isSuperAdmin, CancellationToken cancellationToken)
    {
        var company = await db.Empresas.AsNoTracking().SingleOrDefaultAsync(item => item.Id == empresaId && item.IsActive, cancellationToken);
        if (company is null) return null;
        if (isSuperAdmin) return new EmpresaAccess(company, "admin");
        var membership = await db.EmpresaUsuarios.AsNoTracking().SingleOrDefaultAsync(item =>
            item.EmpresaId == empresaId && item.UserId == userId && item.IsActive, cancellationToken);
        return membership is null ? null : new EmpresaAccess(company, RoleNames.Normalize(membership.Role));
    }

    public async Task<SessionAccess?> GetSessionAccessAsync(int userId, int? empresaId, CancellationToken cancellationToken)
    {
        var row = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(user => user.Id == userId)
            .Select(user => new
            {
                user.Username, user.IsActive, user.IsSuperAdmin,
                EmpresaActive = empresaId != null && db.Empresas.Any(company => company.Id == empresaId && company.IsActive),
                Role = db.EmpresaUsuarios.Where(membership => membership.EmpresaId == empresaId
                        && membership.UserId == userId && membership.IsActive)
                    .Select(membership => membership.Role).FirstOrDefault()
            }).SingleOrDefaultAsync(cancellationToken);
        if (row is null) return null;
        var role = !row.EmpresaActive ? null : row.IsSuperAdmin ? "admin" : row.Role is null ? null : RoleNames.Normalize(row.Role);
        return new SessionAccess(row.Username, row.IsActive, row.IsSuperAdmin, role);
    }

    public async Task<IReadOnlyList<Empresa>> GetEmpresasAsync(CancellationToken cancellationToken) =>
        await db.Empresas.AsNoTracking().OrderBy(company => company.Nombre).ToListAsync(cancellationToken);

    public async Task<Empresa> CreateEmpresaAsync(Empresa empresa, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        await EnsureClienteAsync(empresa.ClienteUserId, cancellationToken);
        empresa.Codigo = Guid.NewGuid().ToString();
        db.Empresas.Add(empresa);
        await db.SaveChangesAsync(cancellationToken);
        await AssignClienteAsync(empresa.Id, empresa.ClienteUserId, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return empresa;
    }

    public async Task SaveEmpresaAsync(Empresa empresa, CancellationToken cancellationToken)
    {
        var existing = await db.Empresas.SingleOrDefaultAsync(item => item.Id == empresa.Id, cancellationToken)
            ?? throw new InvalidOperationException("La empresa no existe.");
        existing.Nombre = empresa.Nombre;
        existing.NombreProducto = empresa.NombreProducto;
        existing.Descripcion = empresa.Descripcion;
        existing.NivelConfianza = empresa.NivelConfianza;
        existing.MinDpi = empresa.MinDpi;
        existing.ClienteUserId = empresa.ClienteUserId;
        existing.IsActive = empresa.IsActive;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<Empresa?> UpdateEmpresaAsync(int id, Empresa empresa, CancellationToken cancellationToken)
    {
        var company = await db.Empresas.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (company is null) return null;

        company.Nombre = empresa.Nombre;
        company.NombreProducto = empresa.NombreProducto;
        company.Descripcion = empresa.Descripcion;
        company.NivelConfianza = empresa.NivelConfianza;
        company.MinDpi = empresa.MinDpi;
        if (empresa.ClienteUserId != company.ClienteUserId) await EnsureClienteAsync(empresa.ClienteUserId, cancellationToken);
        company.ClienteUserId = empresa.ClienteUserId;
        company.IsActive = empresa.IsActive;
        await db.SaveChangesAsync(cancellationToken);
        await AssignClienteAsync(company.Id, company.ClienteUserId, cancellationToken);
        return company;
    }

    private async Task EnsureClienteAsync(int? userId, CancellationToken cancellationToken)
    {
        if (userId is null) return;
        var valid = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(user => user.Id == userId && user.IsActive && !user.IsSuperAdmin, cancellationToken);
        if (!valid) throw new ArgumentException("El cliente debe ser un usuario activo.");
    }

    /// <summary>El cliente asignado queda como miembro del producto (usuario de calidad) si todavía no lo era.</summary>
    private async Task AssignClienteAsync(int empresaId, int? userId, CancellationToken cancellationToken)
    {
        if (userId is null) return;
        var membership = await db.EmpresaUsuarios.SingleOrDefaultAsync(item => item.EmpresaId == empresaId && item.UserId == userId, cancellationToken);
        if (membership is null) db.EmpresaUsuarios.Add(new EmpresaUsuario { EmpresaId = empresaId, UserId = userId.Value, Role = "user", IsActive = true });
        else if (!membership.IsActive) membership.IsActive = true;
        else return;
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<Empresa?> FindEmpresaAsync(int id, CancellationToken cancellationToken) =>
        db.Empresas.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

    public async Task<Empresa?> UpdateEmpresaMinDpiAsync(int id, int? minDpi, CancellationToken cancellationToken)
    {
        var company = await db.Empresas.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (company is null) return null;
        company.MinDpi = minDpi;
        await db.SaveChangesAsync(cancellationToken);
        return company;
    }
}
