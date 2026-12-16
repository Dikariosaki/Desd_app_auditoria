namespace SeguimientoProduccion.Domain;

public sealed class LoadEvidence
{
    public int EmpresaId { get; set; }
    /// <summary>Expediente (<c>production_record.id</c>): la identidad es (caja, ID), no el ID solo.</summary>
    public long RecordId { get; set; }
    public int ResultId { get; set; }
    public string MatchType { get; set; } = "";
    public int UserId { get; set; }
    public string? Username { get; set; }
    public string Status { get; set; } = "";
    public DateTimeOffset RecordedAt { get; set; }
}
