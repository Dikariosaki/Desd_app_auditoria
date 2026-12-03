using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IProductionRepository
{
    Task<AppUser?> FindUserByUsernameAsync(string username, CancellationToken cancellationToken);
    Task<AppUser?> FindUserByIdAsync(int id, CancellationToken cancellationToken);
    Task<IReadOnlyList<AppUser>> GetUsersAsync(CancellationToken cancellationToken);
    Task<IReadOnlySet<int>> GetManagedUserIdsAsync(int managerId, CancellationToken cancellationToken);
    Task SaveManagerUserLinkAsync(int managerId, int userId, bool add, CancellationToken cancellationToken);
    Task SaveUserAsync(AppUser user, CancellationToken cancellationToken);
    Task<IReadOnlySet<string>> FindExistingEntryIdsAsync(IEnumerable<string> ids, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionEntry>> FindEntriesAsync(IEnumerable<string> ids, CancellationToken cancellationToken);
    Task<ProductionEntry?> FindEntryAsync(string id, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionEntry>> SearchEntriesAsync(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, int take,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionNote>> GetNotesAsync(
        string id, IReadOnlyCollection<int> visibleUserIds, bool allCreators, CancellationToken cancellationToken);
    Task SaveInventoryImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionEntry> entries, CancellationToken cancellationToken);
    Task SaveNotesImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionNote> notes, CancellationToken cancellationToken);
    Task SaveNoteAsync(ProductionNote note, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionNote>> GetNotesForImportAsync(int importId, CancellationToken cancellationToken);
    Task<IReadOnlyList<LeaderUserMapping>> GetLeaderMappingsAsync(CancellationToken cancellationToken);
    Task SaveLeaderMappingAsync(LeaderUserMapping mapping, CancellationToken cancellationToken);
    Task<bool> AssignEntryAsync(string id, int? userId, CancellationToken cancellationToken);
    Task<bool> StartWorkAsync(string id, int userId, DateTimeOffset startedAt, bool canOverrideAssignment, CancellationToken cancellationToken);
    Task<bool> CompleteWorkAsync(string id, int userId, DateTimeOffset completedAt, bool canOverrideAssignment, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionEntry>> GetDashboardEntriesAsync(
        IReadOnlyCollection<int> visibleUserIds, bool allUsers, int? selectedUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken);
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string passwordHash);
}
