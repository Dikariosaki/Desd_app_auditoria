using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IAssignmentRepository
{
    Task<IReadOnlyList<LeaderUserMapping>> GetLeaderMappingsAsync(CancellationToken cancellationToken);
    Task SaveLeaderMappingAsync(LeaderUserMapping mapping, CancellationToken cancellationToken);
    Task<ProductionAssignmentPage> GetAssignmentsAsync(ProductionAssignmentQuery query, CancellationToken cancellationToken);
    Task<AssignmentBatchResult> AssignEntriesAsync(IReadOnlyList<string> ids, int userId, int changedByUserId,
        DateTimeOffset now, CancellationToken cancellationToken, int? coordinatorScope = null);
    Task<BoxQualityBatchResult> AssignBoxesToQualityAsync(IReadOnlyList<string> boxCodes, int userId, int changedByUserId,
        DateTimeOffset now, CancellationToken cancellationToken, int? coordinatorScope = null);
    Task<AssignmentImportSummary> ImportAssignmentsAsync(string fileName, IReadOnlyList<AssignmentSpreadsheetRow> rows,
        int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken, int? coordinatorScope = null);
    Task<IReadOnlyList<CoordinatorBoxAssignment>> GetCoordinatorBoxAssignmentsAsync(
        CoordinatorBoxAssignmentQuery query, CancellationToken cancellationToken);
    Task<IReadOnlyList<CoordinatorOption>> GetCoordinatorOptionsAsync(CancellationToken cancellationToken);
    Task<BoxAssignmentBatchResult> AssignBoxesToCoordinatorAsync(IReadOnlyList<string> boxCodes, int? coordinatorUserId,
        int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken, bool removeQualityAssignments = false);
    Task<AssignmentImportSummary> ImportCoordinatorAssignmentsAsync(string fileName,
        IReadOnlyList<AssignmentSpreadsheetRow> rows, int changedByUserId, DateTimeOffset now,
        CancellationToken cancellationToken);
}
