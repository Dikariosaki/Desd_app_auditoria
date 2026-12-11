namespace SeguimientoProduccion.Domain;

/// <summary>
/// Evento de un expediente: una asignación (<see cref="TargetUserId"/> lleno) o una nota (observación/faltante).
/// Si el expediente no existe en el inventario, <see cref="RecordId"/> es nulo y <see cref="Code"/> guarda el ID.
/// </summary>
public sealed class ProductionEvent
{
    public long Id { get; set; }
    public int EmpresaId { get; set; }
    public long? RecordId { get; set; }
    public string? Code { get; set; }
    public DateTimeOffset At { get; set; }
    public int UserId { get; set; }
    public int? TargetUserId { get; set; }
    public string? Text { get; set; }
    public bool IsMissing { get; set; }
}
