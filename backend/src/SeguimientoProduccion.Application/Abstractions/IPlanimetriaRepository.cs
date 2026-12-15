using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Abstractions;

public interface IPlanimetriaRepository
{
    Task<PlanimetriaPage> ListAsync(string? query, int page, int pageSize, CancellationToken cancellationToken);
    Task<IReadOnlyList<PlanimetriaPair>> GetPairsAsync(CancellationToken cancellationToken);
    Task<PlanimetriaPair?> FindByCentralAsync(string centralArchive, CancellationToken cancellationToken);
    Task AddAsync(IReadOnlyList<PlanimetriaPair> pairs, int userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<PendingBox>> GetPendingBoxesAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetBoxFileNamesAsync(string code, CancellationToken cancellationToken);
    Task<bool> BoxExistsAsync(string code, CancellationToken cancellationToken);
}
