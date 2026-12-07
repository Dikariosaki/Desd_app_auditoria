namespace SeguimientoProduccion.Domain;

public sealed class ProductionNote
{
    public int EmpresaId { get; set; }
    public long Id { get; set; }
    public string ReferenceId { get; set; } = "";
    public string Kind { get; set; } = "Observation";
    public string Text { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public int CreatedByUserId { get; set; }
    public int? ImportBatchId { get; set; }
}
