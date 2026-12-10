using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IProductionRepository
{
    Task<AppUser?> FindUserByUsernameAsync(string username, CancellationToken cancellationToken);
    Task<AppUser?> FindUserByIdAsync(int id, CancellationToken cancellationToken);
    Task<AppUser?> FindGlobalUserByIdAsync(int id, CancellationToken cancellationToken);
    Task<bool> HasAnyUsersAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<EmpresaAccess>> GetEmpresasForUserAsync(int userId, bool isSuperAdmin, CancellationToken cancellationToken);
    Task<EmpresaAccess?> GetEmpresaAccessAsync(int userId, int empresaId, bool isSuperAdmin, CancellationToken cancellationToken);
    Task<IReadOnlyList<Empresa>> GetEmpresasAsync(CancellationToken cancellationToken);
    Task<Empresa> CreateEmpresaAsync(Empresa empresa, CancellationToken cancellationToken);
    Task SaveEmpresaAsync(Empresa empresa, CancellationToken cancellationToken);
    Task<Empresa?> UpdateEmpresaAsync(int id, Empresa empresa, CancellationToken cancellationToken);
    Task<Empresa?> FindEmpresaAsync(int id, CancellationToken cancellationToken);
    Task<Empresa?> UpdateEmpresaMinDpiAsync(int id, int? minDpi, CancellationToken cancellationToken);
    Task<IReadOnlyList<AppUser>> GetUsersAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<AppUser>> GetUsersForEmpresaAsync(int empresaId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProjectUserRow>> GetProjectUsersAsync(CancellationToken cancellationToken);
    Task<IReadOnlySet<int>> GetManagedUserIdsAsync(int managerId, CancellationToken cancellationToken);
    Task SaveManagerUserLinkAsync(int managerId, int userId, bool add, CancellationToken cancellationToken);
    Task SaveUserAsync(AppUser user, CancellationToken cancellationToken);
    Task SaveUserForEmpresaAsync(AppUser user, int empresaId, CancellationToken cancellationToken);
    Task SaveBootstrapAdminAsync(AppUser user, CancellationToken cancellationToken);
    Task<IReadOnlySet<string>> FindExistingEntryIdsAsync(IEnumerable<string> ids, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionEntry>> FindEntriesAsync(IEnumerable<string> ids, CancellationToken cancellationToken);
    Task<ProductionEntry?> FindEntryAsync(string id, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionEntry>> SearchEntriesAsync(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, int take,
        CancellationToken cancellationToken);
    Task<(IReadOnlyList<ProductionInventoryBoxAggregate> Items, int Total)> GetInventoryBoxesAsync(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, string assignmentState,
        string reviewState, string? processingBox, string? collectionId, string? loadStatus, int page, int pageSize,
        CancellationToken cancellationToken, string? boxState = null);
    Task<(IReadOnlyList<ProductionInventoryFileQueryRow> Items, int Total)> GetInventoryFilesForBoxAsync(
        string processingBox, string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds,
        bool allUsers, bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        string assignmentState, string reviewState, string? collectionId, string? loadStatus,
        int page, int pageSize, CancellationToken cancellationToken, string? boxState = null, string? boxSearch = null);
    Task<ProductionDashboardOverview> GetProductionOverviewAsync(ProductionDashboardQuery query, IReadOnlySet<int> scope,
        bool allUsers, int peoplePage, int activityPage, CancellationToken cancellationToken);
    IAsyncEnumerable<InventoryExportRow> ReadInventoryExportAsync(IReadOnlySet<int> scope, bool allUsers);
    Task<ProductionFileMetadata?> GetProductionFileMetadataAsync(string recordId, int resultId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionInventoryAuditFile>> GetInventoryAuditFilesAsync(int[] resultIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionInventoryPageStatus>> GetInventoryPageStatusesAsync(
        int resultId, int fileId, int pageCount, bool pendingOnly, CancellationToken cancellationToken, int? page = null, int pageSize = 50);
    Task<IReadOnlyList<ProductionNote>> GetNotesAsync(
        string id, IReadOnlyCollection<int> visibleUserIds, bool allCreators, CancellationToken cancellationToken);
    Task SaveInventoryImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionEntry> entries, CancellationToken cancellationToken);
    Task SaveNotesImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionNote> notes, CancellationToken cancellationToken);
    Task SaveNoteAsync(ProductionNote note, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionNote>> GetNotesForImportAsync(int importId, CancellationToken cancellationToken);
    Task<IReadOnlyList<LeaderUserMapping>> GetLeaderMappingsAsync(CancellationToken cancellationToken);
    Task<ProductionAssignmentPage> GetAssignmentsAsync(ProductionAssignmentQuery query, CancellationToken cancellationToken);
    Task<AssignmentBatchResult> AssignEntriesAsync(IReadOnlyList<string> ids, int userId, int changedByUserId,
        DateTimeOffset now, CancellationToken cancellationToken);
    Task<AssignmentImportSummary> ImportAssignmentsAsync(string fileName, IReadOnlyList<AssignmentSpreadsheetRow> rows,
        int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<ProductionHistory?> GetProductionHistoryAsync(string id, CancellationToken cancellationToken);
    Task<QualityWorkPage> GetQualityWorkAsync(QualityWorkQuery query, int userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<QualityBoxSummary>> GetQualityBoxesAsync(int userId, string? query, string state,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken);
    Task<CoordinatorDashboardMetrics> GetCoordinatorDashboardAsync(int? leaderUserId, int? assignedUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken);
    Task<IReadOnlyList<CoordinatorAnalystLoad>> GetCoordinatorAnalystsAsync(int? leaderUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken);
    Task<IReadOnlyList<CoordinatorBoxSummary>> GetCoordinatorBoxesAsync(IReadOnlyCollection<string>? leaderKeys,
        int? assignedUserId, string assignmentState, string? query, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        CancellationToken cancellationToken, bool pendingOnly = false);
    Task<QualityRecordValidation?> GetQualityValidationAsync(string recordId, int? assignedUserId, CancellationToken cancellationToken);
    Task<string> RecordQualityOpenAsync(string recordId, int userId, DateTimeOffset openedAt, CancellationToken cancellationToken);
    Task<string> RecordQualityBoxOpenAsync(string boxCode, int userId, DateTimeOffset openedAt, CancellationToken cancellationToken);
    Task<string> SaveQualityBoxReviewAsync(string boxCode, int userId, bool complete, DateTimeOffset now, CancellationToken cancellationToken);
    Task<string> SaveReviewAsync(string id, int userId, bool complete, DateTimeOffset now, CancellationToken cancellationToken);
    Task SaveLeaderMappingAsync(LeaderUserMapping mapping, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionEntry>> GetDashboardEntriesAsync(
        IReadOnlyCollection<int> visibleUserIds, bool allUsers, int? selectedUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken);
    Task<IReadOnlyList<DashboardLoadProgress>> GetDashboardLoadProgressAsync(
        int[] resultIds, CancellationToken cancellationToken);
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

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string passwordHash);
}
