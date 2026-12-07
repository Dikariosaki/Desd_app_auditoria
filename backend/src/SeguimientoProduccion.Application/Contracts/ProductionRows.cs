namespace SeguimientoProduccion.Application.Contracts;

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
    IReadOnlyList<ImportRowError> Errors);

public sealed record ProductionSearch(
    string? Query,
    int? UserId,
    DateOnly? From,
    DateOnly? To,
    int Take = 100);

public sealed record ProductionAssignmentQuery(
    string? Query, string AssignmentState, int? AssignedUserId, int Page, int PageSize);

public sealed record ProductionAssignmentRow(
    string Id, string LeaderName, int? AssignedUserId, string? AssignedUsername,
    string Status, DateTimeOffset ImportedAt, bool IsLocked);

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
    double? AverageProcessingMinutes,
    IReadOnlyList<DailyProduction> Timeline,
    IReadOnlyList<PersonProduction> ByPerson);

public sealed record AuditResultsDashboard(
    int Collections, int Files, int FilesProcessed, int Items, int ItemsProcessed,
    int PredictedPages, int DuplicateItems, int FailedCollections,
    IReadOnlyList<RecentAuditResult> Recent);

public sealed record RecentAuditResult(
    string CollectionId, int UserId, string Username, DateTime CreatedAt, string Status, int Files, int Pages,
    int FilesProcessed, int Items, int ItemsProcessed, int PredictedPages, int Duplicates);

public sealed record DailyProduction(DateOnly Date, int Completed);
public sealed record PersonProduction(int? UserId, string Person, int Total, int Completed, double? AverageMinutes);

public sealed record RecordLookup(bool Exists, Domain.ProductionEntry? Record, IReadOnlyList<Domain.ProductionNote> Notes);
public sealed record ServiceResult<T>(T? Value, string? Error = null, int StatusCode = 200)
{
    public bool IsSuccess => Error is null;
    public static ServiceResult<T> Ok(T value) => new(value);
    public static ServiceResult<T> Fail(string error, int statusCode) => new(default, error, statusCode);
}

public sealed record Actor(int UserId, string Role, bool IsAdmin, int EmpresaId = 0, bool IsSuperAdmin = false)
{
    public bool IsAdministrator => IsAdmin || Role.Equals("admin", StringComparison.OrdinalIgnoreCase);
}
