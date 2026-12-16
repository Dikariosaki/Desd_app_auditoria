namespace SeguimientoProduccion.Domain;

/// <summary>
/// Lo que pasa en monitoreo. Sin <see cref="Action"/> es una asignación (<see cref="TargetUserId"/> lleno) o una nota
/// (observación/faltante). Con <see cref="Action"/> es un evento de caja, líder operativo o DPI (ver <see cref="ProductionEventActions"/>).
/// Si el expediente no existe en el inventario, <see cref="RecordId"/> es nulo y <see cref="Code"/> guarda el ID.
/// </summary>
public sealed class ProductionEvent
{
    public long Id { get; set; }
    public int EmpresaId { get; set; }
    public long? RecordId { get; set; }
    public int? BoxId { get; set; }
    public int? ResultFileId { get; set; }
    public string? Code { get; set; }
    public string? Action { get; set; }
    public DateTimeOffset At { get; set; }
    public int UserId { get; set; }
    public int? TargetUserId { get; set; }
    public string? Text { get; set; }
    public bool IsMissing { get; set; }
}

public static class ProductionEventActions
{
    public const string BoxOpened = "BOX_OPENED";
    public const string BoxStarted = "BOX_STARTED";
    public const string BoxReopened = "BOX_REOPENED";
    public const string BoxCompleted = "BOX_COMPLETED";
    public const string CoordinatorAssigned = "COORDINATOR_ASSIGNED";
    public const string CoordinatorUnassigned = "COORDINATOR_UNASSIGNED";
    public const string QualityUnassigned = "QUALITY_UNASSIGNED";
    public const string DpiOverrideApproved = "DPI_OVERRIDE_APPROVED";
    public const string DpiOverrideRevoked = "DPI_OVERRIDE_REVOKED";
}
