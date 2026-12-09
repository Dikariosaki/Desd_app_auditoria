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
  isActive: boolean;
}

export interface Company extends CompanySettings {
  id: number;
  codigo: string;
}

export interface AuditResultsDashboard {
  collections: number;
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
}

export interface ProductionRecord {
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

export interface ProductionInventoryBox { processingBox: string; fileCount: number; }
export interface InventoryRecordPage { items: ProductionRecord[]; page: number; pageSize: number; total: number; }
export interface InventoryRecordFilters {
  reception?: string;
  type?: string;
  leader?: string;
  responsibleId?: number;
  unassigned?: boolean;
}
export interface InventoryRecordDraft {
  id: string;
  receptionDate: string;
  pysBox: string;
  processingBox: string;
  seriesOrSubseries: string;
  storageUnit: string;
  type: string;
  number: string;
  observations: string;
  additional: string;
  leader: string;
}
export interface ProductionInventoryBoxPage { items: ProductionInventoryBox[]; page: number; pageSize: number; total: number; }
export interface ProductionInventoryFile { id: string; fileName: string | null; totalPages: number | null; auditStatus: string | null; assignedUserId: number | null; status: string; evidence?: LoadEvidence | null; }
export interface ProductionInventoryFilePage { items: ProductionInventoryFile[]; page: number; pageSize: number; total: number; }
export interface ProductionInventoryPageStatus { page: number; status: 'Pendiente' | 'Procesada sin resultado' | 'Con resultado'; }
export interface ProductionInventoryFileDetail { id: string; fileName: string | null; totalPages: number | null; auditStatus: string | null; pages: ProductionInventoryPageStatus[]; }

export interface ProductionNote {
  id: number;
  idReference: string;
  kind: 'Missing' | 'Observation';
  text: string;
  createdAt: string;
  createdByUserId: number;
}

export interface RecordLookup {
  exists: boolean;
  record: ProductionRecord | null;
  notes: ProductionNote[];
  audit: ProductionInventoryFileDetail | null;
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
}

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
export interface AssignmentOutcome { id: string; status: 'assigned' | 'unchanged' | 'locked' | 'conflict' | 'unavailable'; }
export interface AssignmentBatchResult { results: AssignmentOutcome[]; }
export interface LeaderMappingImpact { eligibleRecords: number; protectedRecords: number; }
