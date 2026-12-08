namespace SeguimientoProduccion.Domain;

public sealed class LoadEvidence
{
    public int EmpresaId { get; set; }
    public string RecordId { get; set; } = "";
    public int ResultId { get; set; }
    public string MatchType { get; set; } = "";
    public int UserId { get; set; }
    public string? Username { get; set; }
    public string Status { get; set; } = "";
    public DateTimeOffset RecordedAt { get; set; }
}
