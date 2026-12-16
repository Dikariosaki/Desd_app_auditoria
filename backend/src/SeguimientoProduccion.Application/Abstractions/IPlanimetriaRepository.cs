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
    /// <summary>La caja ya tiene expedientes en el inventario (una caja sin anexos no cuenta).</summary>
    Task<bool> BoxExistsAsync(string code, CancellationToken cancellationToken);
    /// <summary>Crea la caja sin expedientes si todavía no existe.</summary>
    Task CreateBoxAsync(PlanimetriaPair pair, CancellationToken cancellationToken);
    /// <summary>Crea las cajas que falten y rellena líder y líder operativo vacíos. Clave: ARCHIVO CENTRAL.</summary>
    Task<IReadOnlyDictionary<string, BoxLeaderOutcome>> AssignLeadersAsync(IReadOnlyList<BoxLeader> leaders, int userId,
        CancellationToken cancellationToken);
}
