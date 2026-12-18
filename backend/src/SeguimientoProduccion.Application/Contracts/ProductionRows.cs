namespace SeguimientoProduccion.Application.Contracts;

public sealed record ProjectUserRow(int Id, string Username, string Role, bool IsAdmin, bool IsActive,
    bool IsSuperAdmin, int? EmpresaId, string? FirstName = null, string? LastName = null)
{
    public string DisplayName => SeguimientoProduccion.Domain.UserNames.Display(Username, FirstName, LastName);
}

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

/// <param name="Box">CAJA PROC (opcional): obligatoria cuando el ID está en varias cajas.</param>
public sealed record ObservationSpreadsheetRow(int RowNumber, string Id, string Observation, bool HasFormula = false, string Box = "");

/// <summary>Expediente de una caja asignada al líder operativo, con su digitalizador actual (si lo tiene).</summary>
public sealed record CoordinatorRecordRow(string Box, string Id, string? AssignedUsername);

public sealed record AssignmentSpreadsheetRow(int RowNumber, string Box, string? Id, string User, string? Observation,
    bool HasFormula = false);

/// <summary>Fila del Excel de cajas cargadas sin asignar: caja, su CAJA PYS, el digitalizador (DOCUMENTO = su username) y el líder.</summary>
public sealed record LoadedBoxRow(int RowNumber, string Box, string PysBox, string Name, string Document, string Leader,
    bool HasFormula = false);

public sealed record ImportRowError(int RowNumber, string? Id, string Message);

public sealed record ImportSummary(
    bool Succeeded,
    string Kind,
    int TotalRows,
    int AcceptedRows,
    int RejectedRows,
    IReadOnlyList<ImportRowError> Errors, IReadOnlyList<string>? MissingIds = null,
    IReadOnlyList<ImportRowResult>? Rows = null, IReadOnlyList<ImportRowError>? Warnings = null);

/// <summary>Resultado por fila de una carga: "Cargado", "Completado", "Omitido" o "Rechazado" con su motivo (alimenta el reporte CSV).</summary>
public sealed record ImportRowResult(int RowNumber, string? Id, string Status, string Reason, string? Box = null);

/// <summary>Resultado de una fila del Excel de cajas cargadas (alimenta el CSV detallado). Status: Asignada, Sin cambios o Rechazada.</summary>
public sealed record LoadedBoxOutcome(int RowNumber, string Box, string PysBox, string Document, string Name, string Leader,
    string Status, string Detail, int AssignedRecords = 0, int LeaderWritten = 0, int CoordinatorAssigned = 0);

/// <summary>Documento del Excel sin cuenta de digitalizador activa en la base: hay que crearla.</summary>
public sealed record MissingUser(string Document, string Name, int Rows, IReadOnlyList<string> Boxes);

/// <param name="Warnings">Avisos de filas aceptadas (algo no se pudo completar o se respetó lo que ya estaba asignado).</param>
/// <param name="Details">Una fila por fila del Excel, con su resultado.</param>
/// <param name="MissingUsers">Documentos sin cuenta de digitalizador, sin repetir.</param>
public sealed record AssignmentImportSummary(int AcceptedRows, int RejectedRows, IReadOnlyList<ImportRowError> Errors,
    IReadOnlyList<ImportRowError>? Warnings = null, IReadOnlyList<LoadedBoxOutcome>? Details = null,
    IReadOnlyList<MissingUser>? MissingUsers = null);

public sealed record ProductionSearch(
    string? Query,
    int? UserId,
    DateOnly? From,
    DateOnly? To,
    int Take = 100);

public sealed record ProductionInventoryBox(string ProcessingBox, int FileCount, int UnassignedFiles,
    int PendingFiles, int PendingPages, int UnknownPageFiles, bool Completed = false,
    string? PysBox = null, string? LeaderName = null, string? CoordinatorName = null, string? AssignedUsername = null);
public sealed record ProductionInventoryBoxAggregate(string ProcessingBox, int FileCount, int UnassignedFiles,
    int PendingFiles, int PendingPages, int UnknownPageFiles, int TotalCount, int TotalFiles,
    int TotalUnassignedFiles, int TotalPendingFiles, int TotalPendingPages, int TotalUnknownPageFiles,
    long TotalPages, long ProcessedPages, bool Completed, int ProcessedFiles, int CompletedBoxes,
    string? PysBox, string? LeaderName, string? CoordinatorName, string? AssignedUsername);
public sealed record ProductionInventoryBoxPage(IReadOnlyList<ProductionInventoryBox> Items, int Page, int PageSize, int Total,
    int TotalFiles, int UnassignedFiles, int PendingFiles, int PendingPages, int UnknownPageFiles,
    int ProcessedFiles = 0, int CompletedBoxes = 0, long TotalPages = 0, long ProcessedPages = 0);
public sealed record ProductionInventoryFile(long Key, string Id, string? FileName, int? TotalPages, string? AuditStatus,
    int? AssignedUserId, string Status, int? PendingPages, bool PendingReview, bool Processed = false);
public sealed record ProductionInventoryFileQueryRow(long Key, string Id, string? FileName, int? TotalPages, string? AuditStatus,
    int? AssignedUserId, string Status, int? PendingPages, bool PendingReview, int TotalCount, bool Processed);
public sealed record ProductionInventoryFilePage(IReadOnlyList<ProductionInventoryFile> Items, int Page, int PageSize, int Total);
public sealed record ProductionInventoryPageStatus(int Page, string Status, AuditResultPageRow? Prediction = null);
public sealed record ProductionInventoryFileDetail(long Key, string Id, string? FileName, int? TotalPages, string? AuditStatus,
    IReadOnlyList<ProductionInventoryPageStatus> Pages, int? Page = null, int? PageSize = null);
public sealed record ProductionInventoryAuditFile(int ResultId, int FileId, string FileName, int Pages, string? Status);

public sealed record ProductionAssignmentQuery(
    string? Query, string AssignmentState, int? AssignedUserId, int Page, int PageSize,
    long? IdFrom = null, long? IdTo = null, int? EligibleFor = null, int? CoordinatorUserId = null);

public sealed record ProductionAssignmentRow(
    long Key, string Id, string LeaderName, int? AssignedUserId, string? AssignedUsername,
    string Status, DateTimeOffset ImportedAt, bool IsLocked, string ProcessingBox, DateTimeOffset? AssignedAt, Domain.LoadEvidence? Evidence);

public sealed record ProductionAssignmentPage(
    IReadOnlyList<ProductionAssignmentRow> Items, int Page, int PageSize, int TotalCount);

public sealed record AssignmentOutcome(long Key, string Id, string Status);

public sealed record AssignmentBatchResult(IReadOnlyList<AssignmentOutcome> Results);

/// <summary>Result of assigning a whole box to a quality user. Locked records (started or finished) are skipped.</summary>
public sealed record BoxQualityOutcome(string BoxCode, string Status, int Changed, int Locked);

public sealed record BoxQualityBatchResult(IReadOnlyList<BoxQualityOutcome> Results);

public sealed record CoordinatorBoxAssignmentQuery(string? Query, string State, int? CoordinatorUserId, string? Leader);

/// <summary>A box with the coordinator currently responsible for it (null when none or when records disagree).</summary>
public sealed record CoordinatorBoxAssignment(string BoxCode, int RecordCount, IReadOnlyList<string> Leaders,
    int? CoordinatorUserId, string? CoordinatorUsername, DateTimeOffset? CoordinatorAssignedAt,
    int QualityAssignedRecords, int StartedRecords, bool MixedCoordinators);

public sealed record CoordinatorOption(int UserId, string Username, string? DisplayName = null);

public sealed record BoxAssignmentOutcome(string BoxCode, string Status);

public sealed record BoxAssignmentBatchResult(IReadOnlyList<BoxAssignmentOutcome> Results);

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
    long Key, string Reference, string ProcessingBox, string? AssignedUsername, string Status,
    string? UploadedBy, DateTimeOffset? RecordedAt, DashboardLoadProgress? Progress);

public sealed record DashboardLoadProgress(
    int ResultId, int? FilesProcessed, int TotalFiles, int PagesProcessed, int TotalPages, int PagesSucceeded);

public sealed record AuditResultsDashboard(
    int Collections, int ActiveCollections, int Files, int FilesProcessed, int Items, int ItemsProcessed,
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

/// <summary>Consulta por ID: el ID puede estar en varias cajas (un expediente por caja).</summary>
public sealed record RecordLookup(bool Exists, IReadOnlyList<Domain.ProductionEntry> Records, IReadOnlyList<Domain.ProductionNote> Notes);
public sealed record ServiceResult<T>(T? Value, string? Error = null, int StatusCode = 200)
{
    public bool IsSuccess => Error is null;
    public static ServiceResult<T> Ok(T value) => new(value);
    public static ServiceResult<T> Fail(string error, int statusCode) => new(default, error, statusCode);
}

/// <summary>Fila del reporte por página de una caja: un resultado de modelo sobre una página.</summary>
public sealed record BoxPageRow(string Box, string Leader, string Digitizer, string FileName, int Page, double Confidence,
    string ClassName, string Model, double? InferenceSeconds, string FilePath, int NasFiles = 0, long NasPages = 0);

/// <summary>Totales del NAS (dbo.NAS_BOX): cajas, archivos y páginas digitalizadas.</summary>
public sealed record NasTotals(int Boxes, int Files, long Pages, int BoxesInPlanimetria = 0);

/// <summary>Un archivo del NAS (dbo.NAS_FILE) con su caja, líder y digitalizador asignados (por nombre).</summary>
public sealed record NasFileRow(string BoxKey, string? PysBox, string FileName, int? Pages, DateTime? FileMtime,
    string? Leader, string? Digitizer, string? NetworkUser, int InNas = 1);

/// <summary>Cajas, archivos y páginas del NAS de las cajas asignadas a un líder operativo (solo cajas de la planimetría).</summary>
public sealed record NasLeaderTotal(int UserId, int Boxes, int Files, long Pages);

/// <summary>Archivos y páginas de una caja según dbo.NAS_BOX.</summary>
public sealed record NasBoxTotal(string BoxKey, int Files, long Pages);

public sealed record Actor(int UserId, string Role, bool IsAdmin, int EmpresaId = 0, bool IsSuperAdmin = false)
{
    public bool CanImportInventory => EmpresaId > 0 && IsSuperAdmin;
    public bool IsQualityCoordinator => EmpresaId > 0 && !IsSuperAdmin && HasCompanyWideAccess;
    public bool CanViewCoordinatorDashboard => IsQualityCoordinator || CanImportInventory;
    public bool IsQualityUser => EmpresaId > 0 && !IsSuperAdmin && !IsAdministrator && !IsManager && Role == "user";

    public bool IsManager => Role.Equals("encargado", StringComparison.OrdinalIgnoreCase)
        || Role.Equals("manager", StringComparison.OrdinalIgnoreCase);
    public bool IsAdministrator => IsAdmin || Role.Equals("admin", StringComparison.OrdinalIgnoreCase)
        || Role.Equals("coordinador de calidad", StringComparison.OrdinalIgnoreCase)
        || Role.Equals("coordinator", StringComparison.OrdinalIgnoreCase);
    public bool HasCompanyWideAccess => IsAdministrator && !IsManager;
}

public sealed record ProductionHistoryEvent(string Kind, DateTimeOffset? At, int? ActorId,
    int? PreviousUserId = null, int? AssignedUserId = null, string? FileName = null, int? ImportBatchId = null,
    string? Observation = null);

public sealed record ProductionHistory(IReadOnlyList<ProductionHistoryEvent> Events, IReadOnlyDictionary<int, string> Usernames);

public sealed record QualityWorkQuery(string? Query, string? Collection, DateOnly? From, DateOnly? To,
    string State = "all", int Page = 1, int PageSize = 20);

public sealed record QualityWorkItem(long Key, string Id, string Box, string? FileName, string? Collection,
    int? Pages, int? PendingPages, DateOnly? ReceptionDate, string State);

public sealed record QualityWorkPage(int Total, int Boxes, int Pending, int Completed, long PendingPages,
    int UnknownPages, IReadOnlyList<QualityWorkItem> Items, int AssignedBoxes = 0, int AssignedFiles = 0,
    int ProcessedBoxes = 0, int ProcessedFiles = 0, long TotalImages = 0);

public sealed record QualityWorkMetrics(int AssignedBoxes, int AssignedFiles, int ProcessedBoxes,
    int ProcessedFiles, long TotalImages);

public sealed record QualityFileValidationResponse(int FileId, int ResultId, string FileName, int? Pages,
    string? NormalizedFormat, double? DpiX, double? DpiY, int? RequiredMinDpi, bool HasInvalidFormat,
    bool HasLowDpi, bool HasUnknownDpi, bool HasApprovedDpiOverride, string? BlockingCode,
    long? SizeBytes = null, bool? HasOcr = null, string? Compression = null);

public sealed record QualityRecordValidation(long Key, string RecordId, bool HasInvalidFormat, int LowDpiCount,
    int UnknownDpiCount, int ApprovedDpiOverridesCount, bool CanStart, bool CanClose,
    IReadOnlyList<QualityFileValidationResponse> Files, QualityRecordTracking Tracking);

public sealed record QualityRecordTracking(DateTimeOffset? OpenedAt, int? OpenedByUserId, string? OpenedByUsername,
    DateTimeOffset? StartedAt, int? StartedByUserId, string? StartedByUsername,
    DateTimeOffset? CompletedAt, int? CompletedByUserId, string? CompletedByUsername);

public sealed record QualityBoxSummary(string BoxCode, int RecordCount, int FileCount, long TotalPages,
    DateTimeOffset? AssignedAt, string State, DateTimeOffset? FirstOpenedAt, DateTimeOffset? LastOpenedAt,
    DateTimeOffset? ProcessingStartedAt, DateTimeOffset? CompletedAt, bool HasInvalidFormat,
    int LowDpiCount, int ApprovedDpiOverridesCount, bool CanClose, IReadOnlyList<long> RecordKeys);

/// <summary>Fila de dbo.sp_resumen_lideres_operativos (vista del administrador).</summary>
public sealed record LeaderSummaryRow(int UserId, string Username, string Nombre, int CajasTotal, int CajasRealizadas,
    int CajasSinAnexos, int Expedientes, int ExpedientesProcesados, long PaginasTotal, long PaginasProcesadas);

public sealed record CoordinatorDashboardMetrics(int TotalBoxes, int CompletedBoxes, int PendingBoxes,
    int TotalFiles, int ProcessedFiles, int PendingFiles, long ProcessedPages, long TotalPages,
    int ExternallyCompletedFiles, int TotalRecords = 0, int ProcessedRecords = 0, int PendingRecords = 0,
    long ExternalProcessedPages = 0);
// Expedientes = registros de las cajas. "Procesado" lo marca la otra aplicación (evidencia de carga COMPLETED);
// las páginas salen de result_file, una sola vez por archivo.

public sealed record CoordinatorBoxSummary(string BoxCode, int RecordCount, int CompletedRecords, int PendingRecords,
    int UnassignedRecords, IReadOnlyList<int> AssignedUserIds, IReadOnlyList<string> Leaders,
    DateTimeOffset? AssignedAt, DateTimeOffset? FirstOpenedAt, DateTimeOffset? ProcessingStartedAt,
    DateTimeOffset? CompletedAt, string State);

public sealed record ProductionDashboardQuery(string? Query, int? UserId, DateOnly? From, DateOnly? To,
    string AssignmentState = "all", string ReviewState = "all", string? ProcessingBox = null,
    string? CollectionId = null, string? LoadStatus = null, string? BoxState = null, string? ActivityStatus = null);

public sealed record ProductionDashboardOverview(int Collections, int ActiveCollections, int FailedCollections,
    long Files, long FilesProcessed, long Items, long ItemsProcessed, long PredictedPages, long DuplicateItems,
    int PeopleTotal, IReadOnlyList<ProductionDashboardPerson> People, IReadOnlyList<RecentAuditResult> Recent, int RecentTotal = 0);

public sealed record ProductionDashboardPerson(int UserId, string Person, int AssignedFiles, int AttendedFiles,
    int PendingFiles, long PendingPages, int UnknownPageFiles, int Loads);

public sealed record ProductionFileMetadata(int Id, int ResultId, string? TaskId, string? FileName,
    string? FilePath, string? Source, int? Pages, long? SizeBytes, DateTime? CreatedAt, string? FileFormat,
    double? DpiX, double? DpiY, bool? HasOcr, string? Compression, int EmpresaId,
    int? DpiApprovedByUserId = null, DateTimeOffset? DpiApprovedAtUtc = null, string? DpiApprovalReason = null);

public sealed record InventoryExportRow(bool BoxCompleted, bool FileProcessed, string ProcessingBox, string PysBox,
    string RecordId, string ReceptionDate, string Series, string StorageUnit, string RecordType, string RecordNumber,
    string Observations, string Additional, string Leader, string? AssignedTo, int? ResultId, string? CollectionId,
    string? LoadStatus, string? FileName, string? FilePath, string? Source, int? Pages, long? SizeBytes,
    DateTime? FileCreatedAt, string? FileFormat, double? DpiX, double? DpiY, bool? HasOcr, string? Compression, int? FileId, string? TaskId, int EmpresaId);

/// <summary>Una caja del reporte de cajas procesadas y faltantes (dbo.sp_reporte_cajas).</summary>
public sealed record BoxReportRow(string ProcessingBox, string PysBox, string Status, int Folders, int PendingFolders,
    long TotalImages, DateOnly? ClosedOn, string Supervisor, string Officials,
    string Origin = "Inventario", int NasFiles = 0, long NasPages = 0, int InNas = 0);

public sealed record UnlinkedAuditFile(int FileId, int ResultId, string FileName, string CollectionId,
    int Pages, DateTime CreatedAt, int TotalCount);
public sealed record UnlinkedAuditFilePage(IReadOnlyList<UnlinkedAuditFile> Items, int Page, int PageSize, int Total);

public sealed record CompanySettings(int? MinDpi);

/// <summary>Link between a production record and an audit file (result_file), with its page count.</summary>
public sealed record RecordFileLink(long RecordId, int FileId, long? Pages);

/// <summary>Production record slice used to compute coordinator/analyst KPIs.</summary>
public sealed record KpiRecordRow(long RecordId, string BoxCode, int? AssignedUserId, DateTimeOffset? AssignedAt,
    DateTimeOffset? WorkStartedAt, DateTimeOffset? WorkCompletedAt, int? WorkCompletedByUserId,
    string? ExternalStatus = null);

/// <summary>Load and progress of one quality analyst (assignee) for the coordinator.</summary>
public sealed record CoordinatorAnalystLoad(int UserId, string Username, int AssignedBoxes, int CompletedBoxes,
    int InProgressBoxes, int PendingBoxes, int AssignedRecords, int CompletedRecords, int Files,
    int ProcessedFiles, long TotalPages, long ProcessedPages);

/// <summary>Una caja de la planimetría: PYS ↔ ARCHIVO CENTRAL (= CAJA PROC).</summary>
public sealed record PlanimetriaPair(string PysBox, string CentralArchive);

public sealed record PlanimetriaRow(int Id, string PysBox, string CentralArchive, bool InInventory);

public sealed record PlanimetriaTotals(int Total, int InInventory);

public sealed record PlanimetriaPage(IReadOnlyList<PlanimetriaRow> Items, int Page, int PageSize, int Total, int InInventory);

public sealed record PlanimetriaSpreadsheetRow(int RowNumber, string PysBox, string CentralArchive, string Leader = "");

/// <summary>Líder del Excel de planimetría para una caja (tenga o no expedientes).</summary>
public sealed record BoxLeader(string PysBox, string CentralArchive, string Leader);

/// <summary>Qué pasó al guardar el líder de una caja: <paramref name="Warning"/> explica lo que se conservó o faltó.</summary>
public sealed record BoxLeaderOutcome(bool Changed, string? Warning = null);

/// <summary>Caja que llegó en una carga (carpeta de los archivos) y todavía no está en el inventario.</summary>
public sealed record PendingBox(string Code, string? PysBox, bool InPlanimetria, int Files);

/// <summary>Expediente de una caja pendiente que el administrador escribe a mano al asociarla.</summary>
public sealed record BoxRecordInput(string Id, string? ReceptionDate, string? SeriesOrSubseries, string? StorageUnit,
    string? Type, string? Number, string? Observations = null);

/// <summary>Datos para precargar la plantilla de asociación de una caja pendiente.</summary>
public sealed record PendingBoxTemplate(string Code, string PysBox, IReadOnlyList<string> Ids);
