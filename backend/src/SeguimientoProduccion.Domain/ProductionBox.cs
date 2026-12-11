namespace SeguimientoProduccion.Domain;

/// <summary>Caja de procesamiento (CAJA PROC). Una caja = un único PYS_BOX por empresa.</summary>
public sealed class ProductionBox
{
    public int Id { get; set; }
    public int EmpresaId { get; set; }
    public string Code { get; set; } = "";
    public string PysBox { get; set; } = "";
}
