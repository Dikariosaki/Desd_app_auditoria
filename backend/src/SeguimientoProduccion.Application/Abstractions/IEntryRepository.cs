using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IEntryRepository
{
    /// <summary>Expedientes con alguno de esos IDs, en cualquier caja (el ID se repite entre cajas).</summary>
    Task<IReadOnlyList<ProductionEntry>> FindEntriesAsync(IEnumerable<string> ids, CancellationToken cancellationToken);
    /// <summary>Expediente por su llave (<c>production_record.id</c>).</summary>
    Task<ProductionEntry?> FindEntryAsync(long key, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionEntry>> SearchEntriesAsync(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, int take,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionEntry>> GetDashboardEntriesAsync(
        IReadOnlyCollection<int> visibleUserIds, bool allUsers, int? selectedUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken);
    Task<ProductionHistory?> GetProductionHistoryAsync(long key, CancellationToken cancellationToken);
    /// <summary>
    /// Notas de los expedientes <paramref name="recordKeys"/>; si no hay ninguno, las del ID <paramref name="id"/> que no
    /// está en el inventario (faltantes), y sin <paramref name="allCreators"/> solo las de <paramref name="visibleUserIds"/>.
    /// </summary>
    Task<IReadOnlyList<ProductionNote>> GetNotesAsync(string id, IReadOnlyCollection<long> recordKeys,
        IReadOnlyCollection<int> visibleUserIds, bool allCreators, CancellationToken cancellationToken);
    Task SaveNoteAsync(ProductionNote note, CancellationToken cancellationToken);
}
