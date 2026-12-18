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
    /// <summary>Cajas, archivos y páginas del NAS (una copia por caja: la de más páginas).</summary>
    Task<NasTotals> GetNasTotalsAsync(CancellationToken cancellationToken);
    /// <summary>Archivos y páginas del NAS por caja, indexado por código de caja sin distinguir mayúsculas.</summary>
    Task<IReadOnlyDictionary<string, NasBoxTotal>> GetNasBoxTotalsAsync(CancellationToken cancellationToken);
    /// <summary>Totales del NAS por líder operativo (cajas de la planimetría asignadas a su cuenta), por id de usuario.</summary>
    Task<IReadOnlyDictionary<int, NasLeaderTotal>> GetNasLeaderTotalsAsync(CancellationToken cancellationToken);
    /// <summary>Archivos y páginas por caja según el aplicativo (result_file vigente, por carpeta), para cajas sin datos en el NAS.</summary>
    Task<IReadOnlyDictionary<string, NasBoxTotal>> GetAppBoxTotalsAsync(CancellationToken cancellationToken);
    /// <summary>Inventario a nivel de archivo del NAS, cada archivo con su caja.</summary>
    Task<IReadOnlyList<NasFileRow>> GetNasFilesAsync(CancellationToken cancellationToken);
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
