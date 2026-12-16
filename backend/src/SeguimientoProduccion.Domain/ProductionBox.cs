namespace SeguimientoProduccion.Domain;

/// <summary>Caja de procesamiento (CAJA PROC). Una caja = un único PYS_BOX por empresa.</summary>
public sealed class ProductionBox
{
    public int Id { get; set; }
    public int EmpresaId { get; set; }
    public string Code { get; set; } = "";
    public string PysBox { get; set; } = "";

    // Lo que se asigna a la caja aunque no tenga expedientes; los que lleguen lo heredan (20_cajas_con_lider.sql).
    public string LeaderName { get; set; } = "";
    public int? CoordinatorUserId { get; set; }
    public DateTimeOffset? CoordinatorAssignedAt { get; set; }
    public int? AssignedUserId { get; set; }
    public DateTimeOffset? AssignedAt { get; set; }
}
