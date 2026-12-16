using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IAssignmentRepository
{
    Task<IReadOnlyList<LeaderUserMapping>> GetLeaderMappingsAsync(CancellationToken cancellationToken);
    Task SaveLeaderMappingAsync(LeaderUserMapping mapping, CancellationToken cancellationToken);
    /// <summary>Quita la referencia de líder (deja sin líder a la cuenta que la tenía). False si no existía.</summary>
    Task<bool> DeleteLeaderMappingAsync(string leaderKey, CancellationToken cancellationToken);
    Task<ProductionAssignmentPage> GetAssignmentsAsync(ProductionAssignmentQuery query, CancellationToken cancellationToken);
    Task<AssignmentBatchResult> AssignEntriesAsync(IReadOnlyList<long> recordKeys, int userId, int changedByUserId,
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
    /// <summary>Usuarios (cédulas) de los digitalizadores activos de la empresa.</summary>
    Task<IReadOnlySet<string>> GetTypistUsernamesAsync(CancellationToken cancellationToken);
    /// <summary>Rellena líder, líder operativo y digitalizador de las cajas ya inventariadas; nunca sobrescribe lo asignado.</summary>
    Task<AssignmentImportSummary> ImportLoadedBoxesAsync(string fileName, IReadOnlyList<LoadedBoxRow> rows,
        int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken);
}
