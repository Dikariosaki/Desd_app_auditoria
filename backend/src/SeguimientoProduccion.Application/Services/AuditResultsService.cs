using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Services;

public sealed class AuditResultsService(IProductionRepository repository)
{
    public async Task<ServiceResult<AuditResultsDashboard>> GetDashboardAsync(
        int? selectedUserId, Actor actor, CancellationToken cancellationToken)
    {
        var tenantUsers = await repository.GetUsersAsync(cancellationToken);
        HashSet<int> visibleUserIds;
        if (actor.IsAdministrator)
            visibleUserIds = tenantUsers.Select(user => user.Id).ToHashSet();
        else if (actor.Role.Equals("encargado", StringComparison.OrdinalIgnoreCase)
                 || actor.Role.Equals("manager", StringComparison.OrdinalIgnoreCase))
            visibleUserIds = new HashSet<int>(await repository.GetManagedUserIdsAsync(actor.UserId, cancellationToken)) { actor.UserId };
        else
            visibleUserIds = new HashSet<int> { actor.UserId };

        if (selectedUserId is int userId && !visibleUserIds.Contains(userId))
            return ServiceResult<AuditResultsDashboard>.Fail("No tienes permiso para consultar los resultados de esa persona.", 403);

        return ServiceResult<AuditResultsDashboard>.Ok(
            await repository.GetAuditResultsDashboardAsync(visibleUserIds, selectedUserId, cancellationToken));
    }
}
