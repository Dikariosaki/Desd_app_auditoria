using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Services;

public sealed class AuditResultsService(IUserRepository userRepository, IEntryRepository entryRepository, IInventoryRepository inventoryRepository, IAuditRepository auditRepository)
{
    public async Task<ServiceResult<bool>> ApproveDpiOverrideAsync(int fileId, string? recordId, string? reason,
        Actor actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!actor.IsQualityCoordinator && !actor.IsSuperAdmin)
            return ServiceResult<bool>.Fail("Solo un líder operativo puede aprobar excepciones de DPI.", 403);
        recordId = recordId?.Trim();
        reason = reason?.Trim();
        if (fileId <= 0 || string.IsNullOrWhiteSpace(recordId) || recordId.Length > 250
            || string.IsNullOrWhiteSpace(reason) || reason.Length is < 5 or > 500)
            return ServiceResult<bool>.Fail("Indica un expediente, un archivo y un motivo de entre 5 y 500 caracteres.", 400);
        return await auditRepository.ApproveDpiOverrideAsync(fileId, recordId, actor.UserId, reason, now, cancellationToken)
            ? ServiceResult<bool>.Ok(true)
            : ServiceResult<bool>.Fail("El archivo no está vinculado a este expediente dentro de la empresa activa.", 404);
    }

    public async Task<ServiceResult<bool>> RevokeDpiOverrideAsync(int fileId, string? recordId, Actor actor,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!actor.IsQualityCoordinator && !actor.IsSuperAdmin)
            return ServiceResult<bool>.Fail("Solo un líder operativo puede revocar excepciones de DPI.", 403);
        recordId = recordId?.Trim();
        if (fileId <= 0 || string.IsNullOrWhiteSpace(recordId) || recordId.Length > 250)
            return ServiceResult<bool>.Fail("Indica un expediente y un archivo válidos.", 400);
        return await auditRepository.RevokeDpiOverrideAsync(fileId, recordId, actor.UserId, now, cancellationToken)
            ? ServiceResult<bool>.Ok(true)
            : ServiceResult<bool>.Fail("No existe una excepción aprobada para el archivo y expediente indicados.", 404);
    }

    public async Task<ServiceResult<bool>> LinkFileAsync(int fileId, string? recordId, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!actor.IsAdministrator)
            return ServiceResult<bool>.Fail("Solo el líder operativo puede vincular archivos a Producción.", 403);
        recordId = recordId?.Trim();
        if (string.IsNullOrEmpty(recordId) || recordId.Length > 250)
            return ServiceResult<bool>.Fail("Escribe un ID de producción válido.", 400);

        var record = await entryRepository.FindEntryAsync(recordId, cancellationToken);
        if (record is null)
            return ServiceResult<bool>.Fail("El ID no existe en el inventario de esta empresa.", 404);
        if (record.Evidence is { } evidence &&
            await inventoryRepository.GetProductionFileMetadataAsync(record.Id, evidence.ResultId, cancellationToken) is not null)
            return ServiceResult<bool>.Fail("El ID ya tiene un archivo asociado.", 409);
        return await auditRepository.LinkAuditFileAsync(fileId, record.Id, actor.UserId, cancellationToken)
            ? ServiceResult<bool>.Ok(true)
            : ServiceResult<bool>.Fail("El archivo ya está vinculado o no está disponible en esta empresa.", 409);
    }

    public async Task<ServiceResult<UnlinkedAuditFilePage>> GetUnlinkedFilesAsync(string? query, int page,
        Actor actor, CancellationToken cancellationToken)
    {
        if (query?.Length > 250 || page is < 1 or > 1_000_000)
            return ServiceResult<UnlinkedAuditFilePage>.Fail("La búsqueda o la página no es válida.", 400);

        return ServiceResult<UnlinkedAuditFilePage>.Ok(await auditRepository.GetUnlinkedAuditFilesAsync(
            actor.IsAdministrator ? null : actor.UserId, query?.Trim(), page, cancellationToken));
    }

    public async Task<ServiceResult<AuditResultsDashboard>> GetDashboardAsync(
        int? selectedUserId, DateOnly? from, DateOnly? to, string? collectionId,
        Actor actor, CancellationToken cancellationToken)
    {
        if (from is not null && to is not null && from > to)
            return ServiceResult<AuditResultsDashboard>.Fail("La fecha inicial debe ser anterior a la final.", 400);
        if (collectionId?.Length > 4000)
            return ServiceResult<AuditResultsDashboard>.Fail("El código de colección es demasiado largo.", 400);
        var tenantUsers = await userRepository.GetUsersAsync(cancellationToken);
        HashSet<int> visibleUserIds;
        if (actor.IsAdministrator)
            visibleUserIds = tenantUsers.Select(user => user.Id).ToHashSet();
        else
            visibleUserIds = new HashSet<int> { actor.UserId };

        if (selectedUserId is int userId && !visibleUserIds.Contains(userId))
            return ServiceResult<AuditResultsDashboard>.Fail("No tienes permiso para consultar los resultados de esa persona.", 403);

        return ServiceResult<AuditResultsDashboard>.Ok(
            await auditRepository.GetAuditResultsDashboardAsync(visibleUserIds, selectedUserId, from, to,
                collectionId?.Trim(), cancellationToken));
    }

    public async Task<ServiceResult<IReadOnlyList<AuditResultFileRow>>> GetFilesAsync(
        int resultId, Actor actor, CancellationToken cancellationToken)
    {
        var visibleUserIds = await GetVisibleUserIdsAsync(actor, cancellationToken);
        var files = await auditRepository.GetAuditResultFilesAsync(resultId, visibleUserIds, cancellationToken);
        return files is null
            ? ServiceResult<IReadOnlyList<AuditResultFileRow>>.Fail("La colección no está disponible.", 404)
            : ServiceResult<IReadOnlyList<AuditResultFileRow>>.Ok(files);
    }

    public async Task<ServiceResult<IReadOnlyList<AuditResultPageRow>>> GetPagesAsync(
        int resultId, int fileId, Actor actor, CancellationToken cancellationToken)
    {
        var visibleUserIds = await GetVisibleUserIdsAsync(actor, cancellationToken);
        var pages = await auditRepository.GetAuditResultPagesAsync(resultId, fileId, visibleUserIds, cancellationToken);
        return pages is null
            ? ServiceResult<IReadOnlyList<AuditResultPageRow>>.Fail("El archivo no está disponible.", 404)
            : ServiceResult<IReadOnlyList<AuditResultPageRow>>.Ok(pages);
    }

    private async Task<HashSet<int>> GetVisibleUserIdsAsync(Actor actor, CancellationToken cancellationToken)
    {
        var tenantUsers = await userRepository.GetUsersAsync(cancellationToken);
        if (actor.IsAdministrator) return tenantUsers.Select(user => user.Id).ToHashSet();
        return [actor.UserId];
    }
}
