namespace SeguimientoProduccion.Domain;

public sealed class ProductionImport
{
    public int EmpresaId { get; set; }
    public int Id { get; set; }
    public string Kind { get; set; } = "Inventory";
    public string FileName { get; set; } = "";
    public DateTimeOffset ImportedAt { get; set; }
    public int ImportedByUserId { get; set; }
    public int AcceptedRows { get; set; }
    public int RejectedRows { get; set; }
}
