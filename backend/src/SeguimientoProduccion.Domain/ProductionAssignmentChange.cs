namespace SeguimientoProduccion.Domain;

public sealed class ProductionAssignmentChange
{
    public long Id { get; set; }
    public int EmpresaId { get; set; }
    public string ProductionRecordId { get; set; } = "";
    public int ChangedByUserId { get; set; }
    public int? PreviousAssignedUserId { get; set; }
    public DateTimeOffset? PreviousAssignedAt { get; set; }
    public int NewAssignedUserId { get; set; }
    public DateTimeOffset ChangedAtUtc { get; set; }
    public string? Observation { get; set; }
}
