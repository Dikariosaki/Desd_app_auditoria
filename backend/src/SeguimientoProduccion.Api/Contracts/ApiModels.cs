using System.ComponentModel.DataAnnotations;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Api.Contracts;

public sealed record LoginRequest([Required, StringLength(250)] string Username, [Required] string Password);
public sealed record TenantSelectionRequest([Required] string SelectionToken, [Required, Range(0, int.MaxValue)] int? EmpresaId);
public sealed record TenantSelectionResponse(string SelectionToken, DateTimeOffset ExpiresAt, SafeUser User, IReadOnlyList<TenantOption> Empresas);
public sealed record TenantOption(int Id, string Codigo, string Nombre, string Role, string? NombreProducto = null);
public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, SafeUser User, TenantOption? Empresa);
public sealed record SafeUser(int Id, string Username, string Role, bool IsAdmin, bool IsActive, bool IsSuperAdmin = false);
public sealed record AdminUserResponse(int Id, string Username, string Role, bool IsAdmin, bool IsActive, bool IsSuperAdmin, DateTime CreatedAt, DateTime UpdatedAt,
    string? FirstName = null, string? LastName = null, string? DisplayName = null);
public sealed record EmpresaSaveRequest(
    [Required, StringLength(250)] string Nombre,
    [StringLength(250)] string? NombreProducto,
    [StringLength(1000)] string? Descripcion,
    [Range(0, 100)] int NivelConfianza = Empresa.DefaultConfidence,
    [Range(0, int.MaxValue)] int? MinDpi = null,
    bool IsActive = true,
    int? ClienteUserId = null);
public sealed record EmpresaResponse(int Id, string Codigo, string Nombre, string? NombreProducto,
    string? Descripcion, int NivelConfianza, bool IsActive, int? MinDpi = null, int? ClienteUserId = null);
public sealed record BootstrapAdminRequest([Required, StringLength(250)] string Username, [Required, MinLength(12)] string Password);
public sealed record UserCreateRequest(
    [Required(ErrorMessage = "El usuario es obligatorio."), StringLength(250, ErrorMessage = "El usuario admite hasta 250 caracteres.")] string Username,
    [Required(ErrorMessage = "La contraseña es obligatoria."), MinLength(12, ErrorMessage = "La contraseña debe tener al menos 12 caracteres.")] string Password,
    [Required(ErrorMessage = "Selecciona el rol en la empresa.")] string Role,
    int? EmpresaId = null,
    [StringLength(100, ErrorMessage = "Los nombres admiten hasta 100 caracteres.")] string? FirstName = null,
    [StringLength(100, ErrorMessage = "Los apellidos admiten hasta 100 caracteres.")] string? LastName = null);
public sealed record UserUpdateRequest([Required, StringLength(250)] string Username, [Required] string Role, bool IsActive, string? Password, int? EmpresaId = null,
    [StringLength(100, ErrorMessage = "Los nombres admiten hasta 100 caracteres.")] string? FirstName = null,
    [StringLength(100, ErrorMessage = "Los apellidos admiten hasta 100 caracteres.")] string? LastName = null);
public sealed record AddNoteRequest([Required] string Kind, string? Text);
/// <summary>Faltante u observación de un ID que no está en el inventario.</summary>
public sealed record AddMissingNoteRequest([Required, StringLength(250)] string Id, [Required] string Kind, string? Text);
public sealed record LeaderMappingRequest([Required, StringLength(250)] string Leader, [Range(1, int.MaxValue)] int UserId);
public sealed record AssignRecordRequest([Range(1, int.MaxValue)] int UserId);
public sealed record AssignRecordsRequest([Required, MinLength(1), MaxLength(100)] IReadOnlyList<long> RecordKeys, [Range(1, int.MaxValue)] int UserId);
public sealed record AssignBoxesToQualityRequest([Required, MinLength(1), MaxLength(100)] IReadOnlyList<string> BoxCodes, [Range(1, int.MaxValue)] int UserId);
public sealed record AssignBoxesToCoordinatorRequest([Required, MinLength(1), MaxLength(200)] IReadOnlyList<string> BoxCodes, int? CoordinatorUserId,
    string? QualityMode = null);
public sealed record ManagerLinkRequest([Range(1, int.MaxValue)] int ManagerId, [Range(1, int.MaxValue)] int UserId);
public sealed record DpiOverrideRequest([Range(1, int.MaxValue)] int ResultFileId,
    [Range(1, long.MaxValue)] long ProductionRecordKey, [Required, StringLength(500)] string Reason);
public sealed record DpiOverrideRevokeRequest([Range(1, int.MaxValue)] int ResultFileId,
    [Range(1, long.MaxValue)] long ProductionRecordKey);

/// <param name="Key">Expediente (caja + ID = <c>production_record.id</c>): lo usan las rutas; <paramref name="Id"/> es el ID visible.</param>
public sealed record ProductionRecordResponse(
    long Key, string Id, string ReceptionDateRaw, DateOnly? ReceptionDate, string PysBox, string ProcessingBox,
    string SeriesOrSubseries, string StorageUnit, string Type, string Number, string Observations,
    string Additional, string LeaderName, int? AssignedUserId, string Status,
    DateTimeOffset? WorkStartedAt, DateTimeOffset? WorkCompletedAt, double? ProcessingMinutes, LoadEvidence? Evidence)
{
    public static ProductionRecordResponse From(ProductionEntry record) => new(
        record.RecordId, record.Id,
        record.ReceptionDateRaw ?? record.ReceptionDate?.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) ?? "",
        record.ReceptionDate, record.PysBox, record.ProcessingBox,
        record.SeriesOrSubseries, record.StorageUnit, record.Type, record.Number, record.Observations,
        record.Additional, record.LeaderName, record.AssignedUserId, record.Status,
        record.WorkStartedAt, record.WorkCompletedAt, record.ProcessingDuration?.TotalMinutes, record.Evidence);
}

/// <param name="RecordKey">Expediente de la nota; null si el ID no está en el inventario.</param>
public sealed record NoteResponse(long Id, string IdReference, long? RecordKey, string Kind, string Text, DateTimeOffset CreatedAt, int CreatedByUserId)
{
    public static NoteResponse From(ProductionNote note) =>
        new(note.Id, note.ReferenceId, note.RecordKey, note.Kind, note.Text, note.CreatedAt, note.CreatedByUserId);
}

/// <summary>Consulta por ID: un expediente por cada caja que tiene ese ID.</summary>
public sealed record RecordLookupResponse(bool Exists, IReadOnlyList<ProductionRecordResponse> Records, IReadOnlyList<NoteResponse> Notes);
public sealed record PersonResponse(int Id, string Username, string Role, string? DisplayName = null);
public sealed record CompanySettingsRequest([Range(0, int.MaxValue, ErrorMessage = "El DPI mínimo debe ser mayor o igual a 0.")] int? MinDpi);
