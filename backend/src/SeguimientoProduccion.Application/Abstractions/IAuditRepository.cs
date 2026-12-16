using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IAuditRepository
{
    Task<bool> LinkAuditFileAsync(int fileId, long recordKey, int userId, CancellationToken cancellationToken);
    Task<bool> ApproveDpiOverrideAsync(int fileId, long recordKey, int userId, string reason,
        DateTimeOffset approvedAt, CancellationToken cancellationToken);
    Task<bool> RevokeDpiOverrideAsync(int fileId, long recordKey, int userId,
        DateTimeOffset revokedAt, CancellationToken cancellationToken);
    Task<UnlinkedAuditFilePage> GetUnlinkedAuditFilesAsync(int? owner, string? query, int page, CancellationToken cancellationToken);
    Task<AuditResultsDashboard> GetAuditResultsDashboardAsync(IReadOnlyCollection<int> visibleUserIds, int? selectedUserId,
        DateOnly? from, DateOnly? to, string? collectionId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AuditResultFileRow>?> GetAuditResultFilesAsync(int resultId, IReadOnlyCollection<int> visibleUserIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<AuditResultPageRow>?> GetAuditResultPagesAsync(int resultId, int fileId, IReadOnlyCollection<int> visibleUserIds, CancellationToken cancellationToken);
}
