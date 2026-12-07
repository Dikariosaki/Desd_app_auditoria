namespace SeguimientoProduccion.Domain;

public sealed class LeaderUserMapping
{
    public int EmpresaId { get; set; }
    public string LeaderKey { get; set; } = "";
    public string LeaderName { get; set; } = "";
    public int UserId { get; set; }
}
