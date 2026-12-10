using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IAssignmentRepository
{
    Task<IReadOnlyList<LeaderUserMapping>> GetLeaderMappingsAsync(CancellationToken cancellationToken);
    Task SaveLeaderMappingAsync(LeaderUserMapping mapping, CancellationToken cancellationToken);
    Task<ProductionAssignmentPage> GetAssignmentsAsync(ProductionAssignmentQuery query, CancellationToken cancellationToken);
    Task<AssignmentBatchResult> AssignEntriesAsync(IReadOnlyList<string> ids, int userId, int changedByUserId,
        DateTimeOffset now, CancellationToken cancellationToken);
    Task<AssignmentImportSummary> ImportAssignmentsAsync(string fileName, IReadOnlyList<AssignmentSpreadsheetRow> rows,
        int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken);
}
