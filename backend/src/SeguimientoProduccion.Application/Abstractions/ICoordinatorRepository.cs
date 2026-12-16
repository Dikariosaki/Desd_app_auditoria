using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface ICoordinatorRepository
{
    Task<CoordinatorDashboardMetrics> GetCoordinatorDashboardAsync(int? coordinatorUserId, int? assignedUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken);
    Task<IReadOnlyList<LeaderSummaryRow>> GetLeaderSummaryAsync(DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<CoordinatorAnalystLoad>> GetCoordinatorAnalystsAsync(int? coordinatorUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken);
    Task<IReadOnlyList<CoordinatorBoxSummary>> GetCoordinatorBoxesAsync(int? coordinatorUserId,
        int? assignedUserId, string assignmentState, string? query, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        CancellationToken cancellationToken, bool pendingOnly = false);
    Task<IReadOnlyList<CoordinatorRecordRow>> GetCoordinatorRecordsAsync(int coordinatorUserId, CancellationToken cancellationToken);
}
