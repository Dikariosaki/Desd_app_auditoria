namespace SeguimientoProduccion.Domain;

public sealed class ProductionEntry
{
    public int EmpresaId { get; set; }
    public string Id { get; set; } = "";
    public string ReceptionDateRaw { get; set; } = "";
    public DateOnly? ReceptionDate { get; set; }
    public string PysBox { get; set; } = "";
    public string ProcessingBox { get; set; } = "";
    public string SeriesOrSubseries { get; set; } = "";
    public string StorageUnit { get; set; } = "";
    public string Type { get; set; } = "";
    public string Number { get; set; } = "";
    public string Observations { get; set; } = "";
    public string Additional { get; set; } = "";
    public string LeaderName { get; set; } = "";
    public int? AssignedUserId { get; set; }
    public DateTimeOffset ImportedAt { get; set; }
    public int ImportedByUserId { get; set; }
    public int ImportBatchId { get; set; }
    public DateTimeOffset? WorkStartedAt { get; set; }
    public DateTimeOffset? WorkCompletedAt { get; set; }
    public int? WorkCompletedByUserId { get; set; }
    public byte[] ConcurrencyToken { get; set; } = [];

    public string Status => WorkCompletedAt is not null ? "Completado" : WorkStartedAt is not null ? "En proceso" : "Pendiente";
    public TimeSpan? ProcessingDuration => WorkStartedAt is not null && WorkCompletedAt is not null
        ? WorkCompletedAt - WorkStartedAt
        : null;
}
