using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IInventoryRepository
{
    Task<ProductionDashboardOverview> GetProductionOverviewAsync(ProductionDashboardQuery query, IReadOnlySet<int> scope,
        bool allUsers, int peoplePage, int activityPage, CancellationToken cancellationToken, int? coordinatorUserId = null);
    Task<(IReadOnlyList<ProductionInventoryBoxAggregate> Items, int Total)> GetInventoryBoxesAsync(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, string assignmentState,
        string reviewState, string? processingBox, string? collectionId, string? loadStatus, int page, int pageSize,
        CancellationToken cancellationToken, string? boxState = null, int? coordinatorUserId = null);
    Task<(IReadOnlyList<ProductionInventoryFileQueryRow> Items, int Total)> GetInventoryFilesForBoxAsync(
        string processingBox, string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds,
        bool allUsers, bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        string assignmentState, string reviewState, string? collectionId, string? loadStatus,
        int page, int pageSize, CancellationToken cancellationToken, string? boxState = null, string? boxSearch = null,
        int? coordinatorUserId = null);
    IAsyncEnumerable<InventoryExportRow> ReadInventoryExportAsync(IReadOnlySet<int> scope, bool allUsers);
    Task<IReadOnlyList<BoxReportRow>> GetBoxReportAsync(string state, DateOnly? from, DateOnly? to, string? processingBox,
        int? coordinatorUserId, bool includePlanimetria, CancellationToken cancellationToken);
    /// <summary>Páginas de una caja cuya confianza supera el nivel de la empresa. null si la caja no existe,
    /// no es del líder o digitalizador indicado, o no está finalizada.</summary>
    Task<IReadOnlyList<BoxPageRow>?> GetBoxPageReportAsync(string processingBox, int? coordinatorUserId, int? assignedUserId,
        CancellationToken cancellationToken);
    /// <summary>Archivo de la carga <paramref name="resultId"/> del expediente <paramref name="recordKey"/> (o, sin vínculo, cuyo nombre es su ID).</summary>
    Task<ProductionFileMetadata?> GetProductionFileMetadataAsync(long recordKey, string recordId, int resultId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionInventoryAuditFile>> GetInventoryAuditFilesAsync(int[] resultIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionInventoryPageStatus>> GetInventoryPageStatusesAsync(
        int resultId, int fileId, int pageCount, bool pendingOnly, CancellationToken cancellationToken, int? page = null, int pageSize = 50);
    Task<IReadOnlyList<DashboardLoadProgress>> GetDashboardLoadProgressAsync(
        int[] resultIds, CancellationToken cancellationToken);
}
