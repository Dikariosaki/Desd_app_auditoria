namespace SeguimientoProduccion.Domain;

public sealed class ProductionNote
{
    public int EmpresaId { get; set; }
    public long Id { get; set; }
    public string ReferenceId { get; set; } = "";
    /// <summary>Expediente (<c>production_record.id</c>) de la nota; NULL si el ID no está en el inventario (faltante).</summary>
    public long? RecordKey { get; set; }
    public string Kind { get; set; } = "Observation";
    public string Text { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public int CreatedByUserId { get; set; }
    public int? ImportBatchId { get; set; }
}
