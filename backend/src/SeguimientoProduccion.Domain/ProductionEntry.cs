namespace SeguimientoProduccion.Domain;

public sealed class ProductionEntry
{
    private string processingBox = "", pysBox = "";
    private DateTimeOffset importedAt;
    private int importedByUserId;

    public long RecordId { get; set; }
    public int EmpresaId { get; set; }
    /// <summary>ID de negocio del expediente (columna <c>codigo</c>).</summary>
    public string Id { get; set; } = "";
    public int BoxId { get; set; }
    public ProductionBox? Box { get; set; }
    public ProductionImport? Import { get; set; }
    /// <summary>Texto original de la fecha de recepción; solo se guarda cuando no se pudo interpretar (si no, NULL).</summary>
    public string? ReceptionDateRaw { get; set; }
    public DateOnly? ReceptionDate { get; set; }
    /// <summary>Caja PYS (vive en <see cref="ProductionBox"/>).</summary>
    public string PysBox { get => Box?.PysBox ?? pysBox; set { pysBox = value; (Box ??= new ProductionBox { Code = processingBox }).PysBox = value; } }
    /// <summary>Caja de procesamiento (vive en <see cref="ProductionBox"/>).</summary>
    public string ProcessingBox { get => Box?.Code ?? processingBox; set { processingBox = value; (Box ??= new ProductionBox { PysBox = pysBox }).Code = value; } }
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
    public DateTimeOffset ImportedAt { get => Import?.ImportedAt ?? importedAt; set => importedAt = value; }
    public int ImportedByUserId { get => Import?.ImportedByUserId ?? importedByUserId; set => importedByUserId = value; }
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
