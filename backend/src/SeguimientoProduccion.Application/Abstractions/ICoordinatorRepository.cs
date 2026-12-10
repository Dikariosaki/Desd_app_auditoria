using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface ICoordinatorRepository
{
    Task<CoordinatorDashboardMetrics> GetCoordinatorDashboardAsync(int? leaderUserId, int? assignedUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken);
    Task<IReadOnlyList<CoordinatorAnalystLoad>> GetCoordinatorAnalystsAsync(int? leaderUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken);
    Task<IReadOnlyList<CoordinatorBoxSummary>> GetCoordinatorBoxesAsync(IReadOnlyCollection<string>? leaderKeys,
        int? assignedUserId, string assignmentState, string? query, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        CancellationToken cancellationToken, bool pendingOnly = false);
}
