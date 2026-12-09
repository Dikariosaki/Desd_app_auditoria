namespace SeguimientoProduccion.Application.Contracts;

public sealed record ProjectUserRow(int Id, string Username, string Role, bool IsAdmin, bool IsActive,
    bool IsSuperAdmin, int? EmpresaId);

public sealed record ProductionSpreadsheetRow(
    int RowNumber,
    string ReceptionDate,
    string PysBox,
    string ProcessingBox,
    string Id,
    string SeriesOrSubseries,
    string StorageUnit,
    string Type,
    string Number,
    string Observations,
    string Additional,
    string Leader);

public sealed record ObservationSpreadsheetRow(int RowNumber, string Id, string Observation, bool HasFormula = false);

public sealed record ImportRowError(int RowNumber, string? Id, string Message);

public sealed record ImportSummary(
    bool Succeeded,
    string Kind,
    int TotalRows,
    int AcceptedRows,
    int RejectedRows,
    IReadOnlyList<ImportRowError> Errors, IReadOnlyList<string>? MissingIds = null);

public sealed record ProductionSearch(
    string? Query,
    int? UserId,
    DateOnly? From,
    DateOnly? To,
    int Take = 100);

public sealed record ProductionInventoryBox(string ProcessingBox, int FileCount, int UnassignedFiles,
    int PendingFiles, int PendingPages, int UnknownPageFiles);
public sealed record ProductionInventoryBoxAggregate(string ProcessingBox, int FileCount, int UnassignedFiles,
    int PendingFiles, int PendingPages, int UnknownPageFiles, int TotalCount);
public sealed record ProductionInventoryBoxPage(IReadOnlyList<ProductionInventoryBox> Items, int Page, int PageSize, int Total);
public sealed record ProductionInventoryFile(string Id, string? FileName, int? TotalPages, string? AuditStatus,
    int? AssignedUserId, string Status, int? PendingPages, bool PendingReview);
public sealed record ProductionInventoryFileQueryRow(string Id, string? FileName, int? TotalPages, string? AuditStatus,
    int? AssignedUserId, string Status, int? PendingPages, bool PendingReview, int TotalCount);
public sealed record ProductionInventoryFilePage(IReadOnlyList<ProductionInventoryFile> Items, int Page, int PageSize, int Total);
public sealed record ProductionInventoryPageStatus(int Page, string Status);
public sealed record ProductionInventoryFileDetail(string Id, string? FileName, int? TotalPages, string? AuditStatus,
    IReadOnlyList<ProductionInventoryPageStatus> Pages);
public sealed record ProductionInventoryAuditFile(int ResultId, int FileId, string FileName, int Pages, string? Status);

public sealed record ProductionAssignmentQuery(
    string? Query, string AssignmentState, int? AssignedUserId, int Page, int PageSize,
    long? IdFrom = null, long? IdTo = null, int? EligibleFor = null);

public sealed record ProductionAssignmentRow(
    string Id, string LeaderName, int? AssignedUserId, string? AssignedUsername,
    string Status, DateTimeOffset ImportedAt, bool IsLocked, string ProcessingBox, DateTimeOffset? AssignedAt, Domain.LoadEvidence? Evidence);

public sealed record ProductionAssignmentPage(
    IReadOnlyList<ProductionAssignmentRow> Items, int Page, int PageSize, int TotalCount);

public sealed record AssignmentOutcome(string Id, string Status);

public sealed record AssignmentBatchResult(IReadOnlyList<AssignmentOutcome> Results);

public sealed record LeaderMappingImpact(int EligibleRecords, int ProtectedRecords);

public sealed record DashboardMetrics(
    int Total,
    int Pending,
    int InProgress,
    int Completed,
    int UndatedReceptionRecords,
    int Loads,
    IReadOnlyList<DailyProduction> Timeline,
    IReadOnlyList<PersonProduction> ByPerson,
    DashboardRecordPage? Records = null);

public sealed record DashboardRecordPage(IReadOnlyList<DashboardRecord> Items, int Page, int PageSize, int Total);

public sealed record DashboardRecord(
    string Reference, string ProcessingBox, string? AssignedUsername, string Status,
    string? UploadedBy, DateTimeOffset? RecordedAt, DashboardLoadProgress? Progress);

public sealed record DashboardLoadProgress(
    int ResultId, int? FilesProcessed, int TotalFiles, int PagesProcessed, int TotalPages, int PagesSucceeded);

public sealed record AuditResultsDashboard(
    int Collections, int Files, int FilesProcessed, int Items, int ItemsProcessed,
    int PredictedPages, int DuplicateItems, int FailedCollections,
    IReadOnlyList<RecentAuditResult> Recent);

public sealed record RecentAuditResult(
    int ResultId, string CollectionId, int UserId, string Username, DateTime CreatedAt, string Status, int Files, int Pages,
    int FilesProcessed, int Items, int ItemsProcessed, int PredictedPages, int Duplicates);

public sealed record AuditResultFileRow(int Id, string FileName, int Pages, long SizeBytes, int Predictions, int Items, int Duplicates);
public sealed record AuditResultPageRow(int Page, bool Rotation, decimal? RotationConfidence, bool Inclination,
    decimal? InclinationConfidence, bool Crop, decimal? CropConfidence, bool Legibility, decimal? LegibilityConfidence,
    bool Blank, decimal? BlankConfidence, decimal? InferenceTime);

public sealed record DailyProduction(DateOnly Date, int Completed);
public sealed record PersonProduction(int? UserId, string Person, int Total, int Completed, int NewOwnRecords, int Loads);

public sealed record RecordLookup(bool Exists, Domain.ProductionEntry? Record, IReadOnlyList<Domain.ProductionNote> Notes);
public sealed record ServiceResult<T>(T? Value, string? Error = null, int StatusCode = 200)
{
    public bool IsSuccess => Error is null;
    public static ServiceResult<T> Ok(T value) => new(value);
    public static ServiceResult<T> Fail(string error, int statusCode) => new(default, error, statusCode);
}

public sealed record Actor(int UserId, string Role, bool IsAdmin, int EmpresaId = 0, bool IsSuperAdmin = false)
{
    public bool IsAdministrator => IsAdmin || Role.Equals("admin", StringComparison.OrdinalIgnoreCase)
        || Role.Equals("encargado", StringComparison.OrdinalIgnoreCase) || Role.Equals("manager", StringComparison.OrdinalIgnoreCase);
}
