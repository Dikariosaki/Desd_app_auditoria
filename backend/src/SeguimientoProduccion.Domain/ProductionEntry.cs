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
    public DateTimeOffset? AssignedAt { get; set; }
    public int? CoordinatorUserId { get; set; }
    public DateTimeOffset? CoordinatorAssignedAt { get; set; }
    public int? CoordinatorAssignedByUserId { get; set; }
    public LoadEvidence? Evidence { get; set; }
    public DateTimeOffset ImportedAt { get; set; }
    public int ImportedByUserId { get; set; }
    public int ImportBatchId { get; set; }
    public DateTimeOffset? WorkStartedAt { get; set; }
    public DateTimeOffset? WorkOpenedAt { get; set; }
    public int? WorkOpenedByUserId { get; set; }
    public DateTimeOffset? WorkCompletedAt { get; set; }
    public int? WorkCompletedByUserId { get; set; }
    public byte[] ConcurrencyToken { get; set; } = [];

    public string Status => Evidence?.Status switch
    {
        "COMPLETED" when AssignedUserId is not null && AssignedAt is null => "Cargada · antigüedad sin determinar",
        "COMPLETED" when Evidence.RecordedAt < AssignedAt => "Ya estaba cargada",
        "COMPLETED" => "Cargada",
        "FAILED" => "Intento fallido",
        "UPLOADING" or "PENDING" or "RUNNING" => "Carga en curso",
        null => "Pendiente",
        _ => "Intento sin estado confirmado"
    };
    public TimeSpan? ProcessingDuration => WorkStartedAt is not null && WorkCompletedAt is not null
        ? WorkCompletedAt - WorkStartedAt
        : null;
}
