export interface SafeUser {
  id: number;
  username: string;
  role: string;
  isAdmin: boolean;
  isActive: boolean;
}

export interface LoginResponse {
  accessToken: string;
  expiresAt: string;
  user: SafeUser;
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
  status: 'Pendiente' | 'En proceso' | 'Completado';
  workStartedAt: string | null;
  workCompletedAt: string | null;
  processingMinutes: number | null;
}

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
}

export interface ImportRowError {
  rowNumber: number;
  id: string | null;
  message: string;
}

export interface ImportSummary {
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
  averageMinutes: number | null;
}

export interface DashboardMetrics {
  total: number;
  pending: number;
  inProgress: number;
  completed: number;
  undatedReceptionRecords: number;
  averageProcessingMinutes: number | null;
  timeline: DailyProduction[];
  byPerson: PersonProduction[];
}

export interface UserAccount extends Person {
  isAdmin: boolean;
  isActive: boolean;
}

export interface LeaderMapping {
  leaderKey: string;
  leaderName: string;
  userId: number;
}
