using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IAuditRepository
{
    Task<bool> LinkAuditFileAsync(int fileId, string recordId, int userId, CancellationToken cancellationToken);
    Task<bool> ApproveDpiOverrideAsync(int fileId, string recordId, int userId, string reason,
        DateTimeOffset approvedAt, CancellationToken cancellationToken);
    Task<bool> RevokeDpiOverrideAsync(int fileId, string recordId, int userId,
        DateTimeOffset revokedAt, CancellationToken cancellationToken);
    Task<UnlinkedAuditFilePage> GetUnlinkedAuditFilesAsync(int? owner, string? query, int page, CancellationToken cancellationToken);
    Task<AuditResultsDashboard> GetAuditResultsDashboardAsync(IReadOnlyCollection<int> visibleUserIds, int? selectedUserId,
        DateOnly? from, DateOnly? to, string? collectionId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AuditResultFileRow>?> GetAuditResultFilesAsync(int resultId, IReadOnlyCollection<int> visibleUserIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<AuditResultPageRow>?> GetAuditResultPagesAsync(int resultId, int fileId, IReadOnlyCollection<int> visibleUserIds, CancellationToken cancellationToken);
}
