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

    public async Task<ServiceResult<IReadOnlyList<AuditResultFileRow>>> GetFilesAsync(
        int resultId, Actor actor, CancellationToken cancellationToken)
    {
        var visibleUserIds = await GetVisibleUserIdsAsync(actor, cancellationToken);
        var files = await repository.GetAuditResultFilesAsync(resultId, visibleUserIds, cancellationToken);
        return files is null
            ? ServiceResult<IReadOnlyList<AuditResultFileRow>>.Fail("La colección no está disponible.", 404)
            : ServiceResult<IReadOnlyList<AuditResultFileRow>>.Ok(files);
    }

    public async Task<ServiceResult<IReadOnlyList<AuditResultPageRow>>> GetPagesAsync(
        int resultId, int fileId, Actor actor, CancellationToken cancellationToken)
    {
        var visibleUserIds = await GetVisibleUserIdsAsync(actor, cancellationToken);
        var pages = await repository.GetAuditResultPagesAsync(resultId, fileId, visibleUserIds, cancellationToken);
        return pages is null
            ? ServiceResult<IReadOnlyList<AuditResultPageRow>>.Fail("El archivo no está disponible.", 404)
            : ServiceResult<IReadOnlyList<AuditResultPageRow>>.Ok(pages);
    }

    private async Task<HashSet<int>> GetVisibleUserIdsAsync(Actor actor, CancellationToken cancellationToken)
    {
        var tenantUsers = await repository.GetUsersAsync(cancellationToken);
        if (actor.IsAdministrator) return tenantUsers.Select(user => user.Id).ToHashSet();
        if (actor.Role.Equals("encargado", StringComparison.OrdinalIgnoreCase) || actor.Role.Equals("manager", StringComparison.OrdinalIgnoreCase))
            return new HashSet<int>(await repository.GetManagedUserIdsAsync(actor.UserId, cancellationToken)) { actor.UserId };
        return [actor.UserId];
    }
}
