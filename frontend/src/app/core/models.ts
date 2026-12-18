export interface SafeUser {
  id: number;
  username: string;
  role: string;
  isAdmin: boolean;
  isActive: boolean;
  isSuperAdmin: boolean;
}

export interface LoginResponse {
  accessToken: string;
  expiresAt: string;
  user: SafeUser;
  empresa: TenantOption | null;
}

export type AuthenticationResponse = LoginResponse | TenantSelectionResponse;

export interface TenantOption {
  id: number;
  codigo: string;
  nombre: string;
  role: string;
  nombreProducto?: string | null;
}

export interface TenantSelectionResponse {
  selectionToken: string;
  expiresAt: string;
  user: SafeUser;
  empresas: TenantOption[];
}

export interface CompanySettings {
  nombre: string;
  nombreProducto: string | null;
  descripcion: string | null;
  nivelConfianza: number;
  minDpi: number | null;
  clienteUserId?: number | null;
  isActive: boolean;
}

export interface Company extends CompanySettings {
  id: number;
  codigo: string;
}

export interface AuditResultsDashboard {
  collections: number;
  activeCollections: number;
  files: number;
  filesProcessed: number;
  items: number;
  itemsProcessed: number;
  predictedPages: number;
  duplicateItems: number;
  failedCollections: number;
  recent: RecentAuditResult[];
}

export interface RecentAuditResult {
  resultId: number;
  collectionId: string;
  userId: number;
  username: string;
  createdAt: string;
  status: string;
  files: number;
  pages: number;
  filesProcessed: number;
  items: number;
  itemsProcessed: number;
  predictedPages: number;
  duplicates: number;
}
export interface AuditResultFile { id: number; fileName: string; pages: number; sizeBytes: number; predictions: number; items: number; duplicates: number; }
export interface AuditResultPage {
  page: number;
  rotation: boolean;
  rotationConfidence: number | null;
  inclination: boolean;
  inclinationConfidence: number | null;
  crop: boolean;
  cropConfidence: number | null;
  legibility: boolean;
  legibilityConfidence: number | null;
  blank: boolean;
  blankConfidence: number | null;
  inferenceTime: number | null;
}

export interface Person {
  id: number;
  username: string;
  role: string;
  firstName?: string | null;
  lastName?: string | null;
  /** "Nombre Apellidos (cédula)"; solo la cédula si la cuenta no tiene nombre. */
  displayName?: string | null;
}

/** Texto para mostrar de una cuenta: nombre completo con cédula, o solo el usuario. */
export function personLabel(person: { username: string; displayName?: string | null }): string {
  return person.displayName?.trim() || person.username;
}

export interface ProductionHistoryEvent {
  kind: 'imported' | 'historical-assignment' | 'assigned' | 'reassigned' | 'review-started' | 'review-completed';
  at: string | null;
  actorId: number | null;
  previousUserId: number | null;
  assignedUserId: number | null;
  fileName: string | null;
  importBatchId: number | null;
  observation: string | null;
}

export interface ProductionHistory {
  events: ProductionHistoryEvent[];
  usernames: Record<number, string>;
}

export interface ProductionRecord {
  /** Expediente (caja + ID): se usa en rutas y como llave; `id` es el ID visible. */
  key: number;
  id: string;
  receptionDateRaw: string;
  receptionDate: string | null;
  pysBox: string;
  processingBox: string;
  seriesOrSubseries: string;
  storageUnit: string;
  type: string;
  number: string;
  observations: string;
  additional: string;
  leaderName: string;
  assignedUserId: number | null;
  status: string;
  evidence: LoadEvidence | null;
  workStartedAt: string | null;
  workCompletedAt: string | null;
  processingMinutes: number | null;
}

export interface ProductionInventoryBox {
  processingBox: string; fileCount: number; unassignedFiles: number; pendingFiles: number;
  pendingPages: number; unknownPageFiles: number; completed: boolean;
  pysBox?: string | null; leaderName?: string | null; coordinatorName?: string | null; assignedUsername?: string | null;
}
export interface ProductionInventoryBoxPage {
  items: ProductionInventoryBox[];
  page: number;
  pageSize: number;
  total: number;
  totalFiles: number;
  processedFiles: number;
  completedBoxes: number;
  totalPages: number;
  processedPages: number;
  unassignedFiles: number;
  pendingFiles: number;
  pendingPages: number;
  unknownPageFiles: number;
}
export interface ProductionInventoryFile { key: number; id: string; fileName: string | null; totalPages: number | null; auditStatus: string | null; assignedUserId: number | null; status: string; pendingPages: number | null; pendingReview: boolean; processed: boolean; }
export interface ProductionInventoryFilePage { items: ProductionInventoryFile[]; page: number; pageSize: number; total: number; }
export interface ProductionInventoryPageStatus { page: number; status: 'Pendiente de revisión' | 'Revisada'; prediction?: AuditResultPage | null; }
export interface ProductionInventoryFileDetail { key: number; id: string; fileName: string | null; totalPages: number | null; auditStatus: string | null; pages: ProductionInventoryPageStatus[]; page?: number; pageSize?: number; }

export type QualityWorkState = 'pending' | 'in-progress' | 'completed';
export interface QualityWorkQuery {
  query?: string;
  collection?: string;
  from?: string;
  to?: string;
  state: 'all' | QualityWorkState;
  page: number;
}

export interface QualityWorkItem {
  key: number;
  id: string;
  box: string;
  fileName: string | null;
  collection: string | null;
  pages: number | null;
  pendingPages: number | null;
  receptionDate: string | null;
  state: QualityWorkState;
}

export interface QualityWorkPage {
  total: number;
  boxes: number;
  pending: number;
  completed: number;
  pendingPages: number;
  unknownPages: number;
  items: QualityWorkItem[];
  assignedBoxes: number;
  assignedFiles: number;
  processedBoxes: number;
  processedFiles: number;
  totalImages: number;
}

export interface QualityBoxSummary {
  boxCode: string; recordCount: number; fileCount: number; totalPages: number; assignedAt: string | null;
  state: 'pending' | 'empty' | 'open' | 'in-progress' | 'completed'; firstOpenedAt: string | null; lastOpenedAt: string | null;
  processingStartedAt: string | null; completedAt: string | null; hasInvalidFormat: boolean; lowDpiCount: number;
  approvedDpiOverridesCount: number; canClose: boolean; recordKeys: number[];
}

export interface CoordinatorDashboardMetrics {
  totalBoxes: number; completedBoxes: number; pendingBoxes: number; totalFiles: number;
  processedFiles: number; pendingFiles: number; processedPages: number; totalPages: number;
  externallyCompletedFiles: number;
  /** Expedientes = registros de las cajas; procesado lo marca la otra aplicación; páginas desde result_file. */
  totalRecords: number; processedRecords: number; pendingRecords: number; externalProcessedPages: number;
}

export interface LeaderSummaryRow {
  userId: number; username: string; nombre: string; cajasTotal: number; cajasRealizadas: number; cajasSinAnexos: number;
  expedientes: number; expedientesProcesados: number; paginasTotal: number; paginasProcesadas: number;
}

export interface CoordinatorBoxSummary {
  boxCode: string; recordCount: number; completedRecords: number; pendingRecords: number; unassignedRecords: number;
  assignedUserIds: number[]; leaders: string[]; assignedAt: string | null; firstOpenedAt: string | null;
  processingStartedAt: string | null; completedAt: string | null;
  /** 'empty' = caja sin anexos (todavía no tiene expedientes). */
  state: 'pending' | 'in-progress' | 'completed' | 'empty';
}

export interface QualityRecordValidation {
  key: number;
  recordId: string;
  hasInvalidFormat: boolean;
  lowDpiCount: number;
  unknownDpiCount: number;
  approvedDpiOverridesCount: number;
  canStart: boolean;
  canClose: boolean;
  files: QualityFileValidation[];
  tracking: QualityRecordTracking;
}

export interface QualityRecordTracking {
  openedAt: string | null;
  openedByUserId: number | null;
  openedByUsername: string | null;
  startedAt: string | null;
  startedByUserId: number | null;
  startedByUsername: string | null;
  completedAt: string | null;
  completedByUserId: number | null;
  completedByUsername: string | null;
}

export interface QualityFileValidation {
  fileId: number;
  resultId: number;
  fileName: string;
  pages: number | null;
  normalizedFormat: string | null;
  dpiX: number | null;
  dpiY: number | null;
  requiredMinDpi: number | null;
  hasInvalidFormat: boolean;
  hasLowDpi: boolean;
  hasUnknownDpi: boolean;
  hasApprovedDpiOverride: boolean;
  blockingCode: string | null;
  sizeBytes: number | null;
  hasOcr: boolean | null;
  compression: string | null;
}

export interface ProductionNote {
  id: number;
  idReference: string;
  /** Expediente de la nota; null si el ID no está en el inventario. */
  recordKey: number | null;
  kind: 'Missing' | 'Observation';
  text: string;
  createdAt: string;
  createdByUserId: number;
}

export interface RecordLookup {
  exists: boolean;
  /** Un expediente por cada caja que tiene el ID consultado. */
  records: ProductionRecord[];
  notes: ProductionNote[];
}

export interface ImportRowError {
  rowNumber: number;
  id: string | null;
  message: string;
}

export interface ImportSummary {
  missingIds?: string[];
  succeeded: boolean;
  kind: string;
  totalRows: number;
  acceptedRows: number;
  rejectedRows: number;
  errors: ImportRowError[];
  rows?: ImportRowResult[];
  warnings?: { rowNumber: number; id: string | null; message: string }[] | null;
}

export interface ImportRowResult { rowNumber: number; id: string | null; status: 'Cargado' | 'Completado' | 'Rechazado' | 'Omitido'; reason: string; box?: string | null; }

export interface PlanimetriaRow { id: number; pysBox: string; centralArchive: string; inInventory: boolean; }
export interface PlanimetriaPage { items: PlanimetriaRow[]; page: number; pageSize: number; total: number; inInventory: number; }
/** Caja del reporte de cajas procesadas (todas sus carpetas completadas). */
export interface CompletedBox { processingBox: string; pysBox: string; status: string; folders: number; pendingFolders: number; totalImages: number; closedOn: string | null; supervisor: string; officials: string; }
/** Expediente que se escribe a mano al asociar una caja. */
export interface BoxRecordInput { id: string; receptionDate: string; seriesOrSubseries: string; storageUnit: string; type: string; number: string; observations: string; }
/** Datos de una caja pendiente: su Caja PYS y los ID de los archivos ya cargados. */
export interface PendingBoxData { code: string; pysBox: string; ids: string[]; }
/** Caja que llegó en una carga y todavía no está en el inventario. */
export interface PendingBox { code: string; pysBox: string | null; inPlanimetria: boolean; files: number; }

export interface AssignmentImportSummary {
  acceptedRows: number;
  rejectedRows: number;
  errors: ImportRowError[];
  /** Filas aceptadas con algo que revisar (se respetó lo ya asignado, líder sin cuenta, caja creada…). */
  warnings?: ImportRowError[] | null;
  /** Una fila por fila del Excel de cajas cargadas, con su resultado. */
  details?: LoadedBoxOutcome[] | null;
  /** Documentos del Excel sin cuenta de digitalizador en la base (hay que crearlas). */
  missingUsers?: MissingUser[] | null;
}

export interface LoadedBoxOutcome {
  rowNumber: number; box: string; pysBox: string; document: string; name: string; leader: string;
  status: 'Asignada' | 'Sin cambios' | 'Rechazada'; detail: string;
  assignedRecords: number; leaderWritten: number; coordinatorAssigned: number;
}

export interface MissingUser { document: string; name: string; rows: number; boxes: string[]; }

export interface DailyProduction {
  date: string;
  completed: number;
}

export interface PersonProduction {
  userId: number | null;
  person: string;
  total: number;
  completed: number;
  newOwnRecords: number;
  loads: number;
}

export type DashboardStatus = 'all' | 'completed' | 'in-progress' | 'pending' | 'loads';

export interface DashboardRecordPage {
  items: {
    reference: string;
    processingBox: string;
    assignedUsername: string | null;
    status: string;
    uploadedBy: string | null;
    recordedAt: string | null;
    progress: {
      filesProcessed: number | null;
      totalFiles: number;
      pagesProcessed: number;
      totalPages: number;
      pagesSucceeded: number;
    } | null;
  }[];
  page: number;
  pageSize: number;
  total: number;
}

export interface DashboardMetrics {
  total: number;
  pending: number;
  inProgress: number;
  completed: number;
  undatedReceptionRecords: number;
  loads: number;
  timeline: DailyProduction[];
  byPerson: PersonProduction[];
  records: DashboardRecordPage | null;
}

export interface UserAccount extends Person {
  createdAt?: string;
  updatedAt?: string;
  isSuperAdmin?: boolean;
  isAdmin: boolean;
  isActive: boolean;
}

export interface ProjectUser extends UserAccount {
  empresaId: number | null;
}

export interface LeaderMapping {
  leaderKey: string;
  leaderName: string;
  userId: number;
}

export interface LoadEvidence {
  resultId: number;
  matchType: string;
  userId: number;
  username: string | null;
  recordedAt: string;
  status: string;
}

export interface AssignmentRow {
  key: number;
  processingBox: string;
  assignedAt: string | null;
  evidence: LoadEvidence | null;
  id: string;
  leaderName: string;
  assignedUserId: number | null;
  assignedUsername: string | null;
  status: string;
  importedAt: string;
  isLocked: boolean;
}
export interface AssignmentPage {
  items: AssignmentRow[];
  page: number;
  pageSize: number;
  totalCount: number;
}
export interface AssignmentOutcome { key: number; id: string; status: 'assigned' | 'unchanged' | 'locked' | 'conflict' | 'unavailable'; }
export interface AssignmentBatchResult { results: AssignmentOutcome[]; }
export interface BoxQualityOutcome { boxCode: string; status: 'assigned' | 'unchanged' | 'locked' | 'conflict' | 'unavailable' | 'forbidden'; changed: number; locked: number; }
export interface BoxQualityBatchResult { results: BoxQualityOutcome[]; }
export interface LeaderMappingImpact { eligibleRecords: number; protectedRecords: number; }

export interface ProductionDashboardQuery {
  query?: string;
  userId?: number;
  from?: string;
  to?: string;
  assignmentState?: string;
  reviewState?: string;
  processingBox?: string;
  collectionId?: string;
  loadStatus?: string;
  boxState?: string;
  activityStatus?: string;
}

export interface ProductionDashboardOverview extends AuditResultsDashboard {
  peopleTotal: number;
  recentTotal?: number;
  people: {
    userId: number;
    person: string;
    assignedFiles: number;
    attendedFiles: number;
    pendingFiles: number;
    pendingPages: number;
    unknownPageFiles: number;
    loads: number;
  }[];
}

export interface ProductionFileMetadata {
  id: number;
  resultId: number;
  taskId: string | null;
  fileName: string | null;
  filePath: string | null;
  source: string | null;
  pages: number | null;
  sizeBytes: number | null;
  createdAt: string | null;
  fileFormat: string | null;
  dpiX: number | null;
  dpiY: number | null;
  hasOcr: boolean | null;
  compression: string | null;
  empresaId: number;
  dpiApprovedByUserId: number | null;
  dpiApprovedAtUtc: string | null;
  dpiApprovalReason: string | null;
}

export interface UnlinkedAuditFile {
  fileId: number;
  resultId: number;
  fileName: string;
  collectionId: string;
  pages: number;
  createdAt: string;
}

export interface UnlinkedAuditFilePage {
  items: UnlinkedAuditFile[];
  page: number;
  pageSize: number;
  total: number;
}

/** Company-level settings editable by the company Admin (GET/PUT api/admin/company/settings). */
export interface CompanyQualitySettings {
  minDpi: number | null;
}

/** Per-analyst load and progress (GET api/production/coordinator/analysts). */
export interface CoordinatorAnalystLoad {
  userId: number;
  userName: string;
  assignedBoxes: number;
  finishedBoxes: number;
  assignedFiles: number;
  processedFiles: number;
  assignedPages?: number | null;
  processedPages?: number | null;
}

export interface CoordinatorOption { userId: number; username: string; displayName?: string | null; }

export interface CoordinatorBoxAssignment {
  boxCode: string; recordCount: number; leaders: string[];
  coordinatorUserId: number | null; coordinatorUsername: string | null; coordinatorAssignedAt: string | null;
  qualityAssignedRecords: number; startedRecords: number; mixedCoordinators: boolean;
}

export interface BoxAssignmentOutcome { boxCode: string; status: 'assigned' | 'unchanged' | 'unavailable' | 'conflict'; }
export interface BoxAssignmentBatchResult { results: BoxAssignmentOutcome[]; }
