namespace SeguimientoProduccion.Domain;

public sealed class Empresa
{
    public const int DefaultConfidence = 60;
    public int Id { get; set; }
    public string Codigo { get; set; } = "";
    public string Nombre { get; set; } = "";
    public string? NombreProducto { get; set; }
    public string? Descripcion { get; set; }
    public int NivelConfianza { get; set; } = DefaultConfidence;
    public int? MinDpi { get; set; }
    /// <summary>Usuario que figura como cliente del producto (asignación).</summary>
    public int? ClienteUserId { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class EmpresaUsuario
{
    public int EmpresaId { get; set; }
    public int UserId { get; set; }
    public string Role { get; set; } = "user";
    public bool IsActive { get; set; }
    public string? LeaderKey { get; set; }
}

public sealed record EmpresaAccess(Empresa Empresa, string Role);

public sealed class AuditResult
{
    public int EmpresaId { get; set; }
    public int Id { get; set; }
    public string CollectionId { get; set; } = "";
    public int UserId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
}

public sealed class AuditResultFile
{
    public int EmpresaId { get; set; }
    public int Id { get; set; }
    public int ResultId { get; set; }
    public string TaskId { get; set; } = "";
    public string FileName { get; set; } = "";
    public int Pages { get; set; }
    public long SizeBytes { get; set; }
    public string? FileFormat { get; set; }
    public double? DpiX { get; set; }
    public double? DpiY { get; set; }
    public bool? HasOcr { get; set; }
    public int? DpiApprovedByUserId { get; set; }
    public DateTimeOffset? DpiApprovedAtUtc { get; set; }
    public string? DpiApprovalReason { get; set; }
}

public sealed class AuditResultStatus
{
    public int EmpresaId { get; set; }
    public int Id { get; set; }
    public int ResultId { get; set; }
    public string Status { get; set; } = "";
    public int? TotalFiles { get; set; }
    public int? TotalFilesProcessed { get; set; }
    public int? TotalItemsExpected { get; set; }
    public int TotalItemsProcessed { get; set; }
    public DateTime LastUpdated { get; set; }
}

/// <summary>
/// Una página analizada por el worker de la API (<c>dbo.result_page</c>). Llave: archivo + página.
/// <see cref="Failed"/> = el modelo no pudo analizarla; las demás son las páginas "con predicción".
/// La empresa sale del archivo (<see cref="File"/>).
/// </summary>
public sealed class AuditResultPage
{
    public int ResultFileId { get; set; }
    public int Page { get; set; }
    public bool Rotation { get; set; }
    public decimal? RotationConfidence { get; set; }
    public bool Inclination { get; set; }
    public decimal? InclinationConfidence { get; set; }
    public bool Crop { get; set; }
    public decimal? CropConfidence { get; set; }
    /// <summary>La página es ilegible (<c>es_ilegible</c>): es un hallazgo.</summary>
    public bool Legibility { get; set; }
    public decimal? LegibilityConfidence { get; set; }
    public bool Blank { get; set; }
    public decimal? BlankConfidence { get; set; }
    public bool Failed { get; set; }
    public decimal? InferenceTime { get; set; }
    public AuditResultFile? File { get; set; }
}

/// <summary>Par de páginas duplicadas de un archivo (<c>dbo.result_duplicate</c>). La empresa sale del archivo.</summary>
public sealed class AuditResultDuplicate
{
    public int ResultFileId { get; set; }
    public int Page1 { get; set; }
    public int Page2 { get; set; }
    public decimal Similarity { get; set; }
    public AuditResultFile? File { get; set; }
}
