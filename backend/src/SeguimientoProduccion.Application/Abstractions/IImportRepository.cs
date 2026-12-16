using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IImportRepository
{
    /// <param name="completions">Expedientes que ya existen (por <c>RecordId</c>): solo se rellenan sus campos vacíos.</param>
    Task SaveInventoryImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionEntry> entries,
        IReadOnlyCollection<ProductionEntry> completions, CancellationToken cancellationToken);
    Task SaveNotesImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionNote> notes, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProductionNote>> GetNotesForImportAsync(int importId, CancellationToken cancellationToken);
}
