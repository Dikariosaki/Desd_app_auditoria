import { Injectable } from '@angular/core';
import { HttpClient, HttpEvent, HttpParams } from '@angular/common/http';
import { map, Observable } from 'rxjs';
import {
  ProductionFileMetadata, UnlinkedAuditFilePage, PendingBox, PendingBoxData, CompletedBox, BoxRecordInput, PlanimetriaPage, ProductionDashboardQuery, ProductionDashboardOverview, AssignmentBatchResult, AssignmentImportSummary, AssignmentPage, AuditResultFile, AuditResultPage, AuditResultsDashboard, Company, DashboardMetrics, DashboardStatus, ImportSummary, LeaderMapping, LeaderMappingImpact, LoginResponse, Person, ProductionNote, ProductionHistory,
  BoxAssignmentBatchResult, BoxQualityBatchResult, CoordinatorBoxAssignment, CoordinatorOption,
  CompanyQualitySettings, CompanySettings, CoordinatorAnalystLoad, CoordinatorBoxSummary, CoordinatorDashboardMetrics, LeaderSummaryRow, ProductionInventoryBoxPage, ProductionInventoryFileDetail, ProductionInventoryFilePage, ProductionRecord, ProjectUser, QualityBoxSummary, QualityRecordValidation, QualityWorkPage, QualityWorkQuery, RecordLookup, UserAccount,
} from './models';

@Injectable({ providedIn: 'root' })
export class ApiService {
  constructor(private readonly http: HttpClient) {}

  visiblePeople(): Observable<Person[]> { return this.http.get<Person[]>('/api/people'); }

  dashboard(filters: { userId?: number; from?: string; to?: string; status?: DashboardStatus; page?: number }): Observable<DashboardMetrics> {
    let params = new HttpParams();
    if (filters.userId) params = params.set('userId', filters.userId);
    if (filters.from) params = params.set('from', filters.from);
    if (filters.to) params = params.set('to', filters.to);
    if (filters.status) params = params.set('status', filters.status);
    if (filters.page) params = params.set('page', filters.page);
    return this.http.get<DashboardMetrics>('/api/dashboard', { params });
  }

  productionOverview(filters: ProductionDashboardQuery & { peoplePage?: number; activityPage?: number }): Observable<ProductionDashboardOverview> {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(filters)) if (value !== undefined && value !== '') params = params.set(key, value);
    return this.http.get<ProductionDashboardOverview>('/api/dashboard/production', { params });
  }

  unlinkedAuditFiles(query: string, page: number): Observable<UnlinkedAuditFilePage> {
    return this.http.get<UnlinkedAuditFilePage>('/api/dashboard/results/unlinked-files', { params: { query, page } });
  }

  /** Vincula el archivo al expediente (caja + ID) indicado por su `key`. */
  linkAuditFile(fileId: number, productionRecordKey: number): Observable<boolean> {
    return this.http.put<boolean>(`/api/dashboard/results/files/${fileId}/production-link`, { productionRecordKey });
  }

  auditResultsDashboard(filters: { userId?: number; from?: string; to?: string; collectionId?: string } = {}): Observable<AuditResultsDashboard> {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(filters)) if (value !== undefined && value !== '') params = params.set(key, value);
    return this.http.get<AuditResultsDashboard>('/api/dashboard/results', { params });
  }
  auditResultFiles(resultId: number): Observable<AuditResultFile[]> { return this.http.get<AuditResultFile[]>(`/api/dashboard/results/${resultId}/files`); }
  auditResultPages(resultId: number, fileId: number): Observable<AuditResultPage[]> {
    return this.http.get<AuditResultPage[]>(`/api/dashboard/results/${resultId}/files/${fileId}/pages`);
  }

  searchRecords(filters: { query?: string; userId?: number; from?: string; to?: string; take?: number }): Observable<ProductionRecord[]> {
    let params = new HttpParams();
    if (filters.query) params = params.set('query', filters.query);
    if (filters.userId) params = params.set('userId', filters.userId);
    if (filters.from) params = params.set('from', filters.from);
    if (filters.to) params = params.set('to', filters.to);
    if (filters.take) params = params.set('take', filters.take);
    return this.http.get<ProductionRecord[]>('/api/production', { params });
  }

  qualityWork(filters: QualityWorkQuery): Observable<QualityWorkPage> {
    let params = new HttpParams().set('state', filters.state).set('page', filters.page);
    for (const [key, value] of Object.entries({
      query: filters.query, collection: filters.collection, from: filters.from, to: filters.to,
    })) {
      if (value) params = params.set(key, value);
    }
    return this.http.get<QualityWorkPage>('/api/production/quality-work', { params });
  }
  qualityBoxes(query = '', state = 'all', from = '', to = ''): Observable<QualityBoxSummary[]> {
    let params = new HttpParams().set('state', state);
    if (query) params = params.set('query', query);
    if (from) params = params.set('from', from);
    if (to) params = params.set('to', to);
    return this.http.get<QualityBoxSummary[]>('/api/production/quality/my-boxes', { params });
  }
  qualityBox(box: string): Observable<QualityBoxSummary> {
    return this.http.get<QualityBoxSummary>(`/api/production/quality/boxes/${encodeURIComponent(box)}`);
  }
  qualityBoxOpen(box: string): Observable<void> { return this.http.post<void>(`/api/production/quality/boxes/${encodeURIComponent(box)}/open`, null); }
  coordinatorDashboard(filters: { coordinatorUserId?: number; assignedUserId?: number; from?: string; to?: string }): Observable<CoordinatorDashboardMetrics> {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(filters)) if (value !== undefined && value !== '') params = params.set(key, value);
    return this.http.get<CoordinatorDashboardMetrics>('/api/production/coordinator/dashboard', { params });
  }
  leadersSummary(filters: { from?: string; to?: string }): Observable<LeaderSummaryRow[]> {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(filters)) if (value !== undefined && value !== '') params = params.set(key, value);
    return this.http.get<LeaderSummaryRow[]>('/api/production/admin/leaders-summary', { params });
  }
  coordinatorBoxes(filters: { queue: 'assigned' | 'by-user'; assignedUserId?: number; query?: string; from?: string; to?: string }): Observable<CoordinatorBoxSummary[]> {
    let params = new HttpParams().set('queue', filters.queue);
    for (const [key, value] of Object.entries(filters)) {
      if (key !== 'queue' && value !== undefined && value !== '') params = params.set(key, value);
    }
    return this.http.get<CoordinatorBoxSummary[]>('/api/production/coordinator/boxes', { params });
  }
  /** Per-analyst load; field names are normalized because the API may use `username` or `userName`. */
  coordinatorAnalysts(filters: { coordinatorUserId?: number; from?: string; to?: string } = {}): Observable<CoordinatorAnalystLoad[]> {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(filters)) if (value !== undefined && value !== '') params = params.set(key, value);
    return this.http.get<Record<string, unknown>[]>('/api/production/coordinator/analysts', { params }).pipe(
      map(rows => (Array.isArray(rows) ? rows : []).map(row => {
        const pick = (...keys: string[]) => {
          for (const key of keys) if (row[key] !== undefined && row[key] !== null) return row[key];
          return null;
        };
        const count = (...keys: string[]) => Number(pick(...keys) ?? 0) || 0;
        const optional = (...keys: string[]) => {
          const value = pick(...keys);
          return value === null ? null : Number(value) || 0;
        };
        return {
          userId: count('userId', 'id'),
          userName: String(pick('userName', 'username', 'user', 'name') ?? ''),
          assignedBoxes: count('assignedBoxes', 'totalBoxes', 'boxes'),
          finishedBoxes: count('finishedBoxes', 'completedBoxes', 'processedBoxes'),
          assignedFiles: count('assignedFiles', 'totalFiles', 'files'),
          processedFiles: count('processedFiles', 'completedFiles', 'finishedFiles'),
          assignedPages: optional('assignedPages', 'totalPages'),
          processedPages: optional('processedPages', 'completedPages'),
        } satisfies CoordinatorAnalystLoad;
      })),
    );
  }
  companyQualitySettings(): Observable<CompanyQualitySettings> {
    return this.http.get<CompanyQualitySettings>('/api/admin/company/settings');
  }
  saveCompanyQualitySettings(settings: CompanyQualitySettings): Observable<CompanyQualitySettings> {
    return this.http.put<CompanyQualitySettings>('/api/admin/company/settings', settings);
  }
  qualityValidation(key: number): Observable<QualityRecordValidation> {
    return this.http.get<QualityRecordValidation>(`/api/production/records/${key}/quality-validation`);
  }
  openProductionRecord(key: number): Observable<void> {
    return this.http.post<void>(`/api/production/records/${key}/open`, null);
  }
  approveDpiOverride(resultFileId: number, productionRecordKey: number, reason: string): Observable<void> {
    return this.http.post<void>('/api/production/dpi-overrides', { resultFileId, productionRecordKey, reason });
  }
  revokeDpiOverride(resultFileId: number, productionRecordKey: number): Observable<void> {
    return this.http.delete<void>('/api/production/dpi-overrides', { body: { resultFileId, productionRecordKey } });
  }

  productionInventory(filters: ProductionDashboardQuery & { page?: number; pageSize?: number }): Observable<ProductionInventoryBoxPage> {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(filters)) if (value !== undefined && value !== '') params = params.set(key, value);
    return this.http.get<ProductionInventoryBoxPage>('/api/production/inventory', { params });
  }
  /** Excel de cajas procesadas y faltantes (una fila por caja), con la consulta dbo.sp_reporte_cajas. */
  boxReport(filters: { state: string; from?: string; to?: string; box?: string; complete?: boolean }): Observable<Blob> {
    let params = new HttpParams().set('state', filters.state);
    for (const key of ['from', 'to', 'box'] as const) if (filters[key]) params = params.set(key, filters[key]!);
    if (filters.complete) params = params.set('complete', true);
    return this.http.get('/api/production/boxes/report', { params, responseType: 'blob' });
  }

  /** Excel "Cajas con archivos": un archivo por fila, con su caja, líder y digitalizador. */
  nasFilesInventory(): Observable<Blob> {
    return this.http.get('/api/production/inventory/nas-files/export', { responseType: 'blob' });
  }

  downloadBoxPageReport(boxCode: string): Observable<Blob> {
    return this.http.get(`/api/production/boxes/${encodeURIComponent(boxCode)}/page-report`, { responseType: 'blob' });
  }

  productionInventoryFiles(box: string, filters: ProductionDashboardQuery & { page?: number; pageSize?: number }): Observable<ProductionInventoryFilePage> {
    let params = new HttpParams().set('box', box);
    for (const [key, value] of Object.entries(filters)) if (value !== undefined && value !== '') params = params.set(key, value);
    return this.http.get<ProductionInventoryFilePage>('/api/production/inventory/boxes/files', { params });
  }
  productionFileMetadata(key: number): Observable<ProductionFileMetadata | null> {
    return this.http.get<ProductionFileMetadata | null>(`/api/production/inventory/records/${key}/metadata`);
  }

  productionInventoryPages(key: number, pendingOnly = false, page?: number): Observable<ProductionInventoryFileDetail> {
    return this.http.get<ProductionInventoryFileDetail>(`/api/production/inventory/records/${key}/pages`, { params: page === undefined ? { pendingOnly } : { pendingOnly, page } });
  }

  /** Consulta por ID: devuelve un expediente por cada caja que tiene ese ID. */
  lookup(id: string): Observable<RecordLookup> { return this.http.get<RecordLookup>('/api/production/lookup', { params: { id } }); }
  /** Expediente (caja + ID) por su `key`. */
  record(key: number): Observable<ProductionRecord> { return this.http.get<ProductionRecord>(`/api/production/records/${key}`); }
  addNote(key: number, kind: 'Missing' | 'Observation', text: string): Observable<ProductionNote> {
    return this.http.post<ProductionNote>(`/api/production/records/${key}/notes`, { kind, text });
  }
  /** Faltante u observación de un ID que no está en el inventario. */
  addMissingNote(id: string, kind: 'Missing' | 'Observation', text: string): Observable<ProductionNote> {
    return this.http.post<ProductionNote>('/api/production/notes', { id, kind, text });
  }

  productionHistory(key: number): Observable<ProductionHistory> {
    return this.http.get<ProductionHistory>(`/api/production/records/${key}/history`);
  }

  saveProductionReview(key: number, action: 'start' | 'complete'): Observable<void> {
    return this.http.post<void>(`/api/production/records/${key}/review/${action}`, null);
  }

  upload(kind: 'auto' | 'inventory' | 'observations', file: File): Observable<ImportSummary> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<ImportSummary>(`/api/imports/${kind}`, form);
  }

  /** Igual que `upload`, pero emite eventos de progreso de subida (`UploadProgress`) y la respuesta final (`Response`). */
  uploadWithProgress(kind: 'auto' | 'inventory' | 'observations', file: File): Observable<HttpEvent<ImportSummary>> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<ImportSummary>(`/api/imports/${kind}`, form, { reportProgress: true, observe: 'events' });
  }

  planimetria(query: string, page: number): Observable<PlanimetriaPage> {
    return this.http.get<PlanimetriaPage>('/api/planimetria', { params: { query, page } });
  }
  completedBoxes(): Observable<CompletedBox[]> {
    return this.http.get<CompletedBox[]>('/api/planimetria/completed-boxes');
  }
  exportPlanimetria(view: 'planimetria' | 'pending' | 'completed', query: string): Observable<Blob> {
    return this.http.get('/api/planimetria/export', { params: { view, query }, responseType: 'blob' });
  }
  planimetriaTemplate(): Observable<Blob> {
    return this.http.get('/api/planimetria/template', { responseType: 'blob' });
  }
  importPlanimetria(file: File): Observable<ImportSummary> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<ImportSummary>('/api/planimetria/import', form);
  }
  pendingBoxes(): Observable<PendingBox[]> {
    return this.http.get<PendingBox[]>('/api/planimetria/pending-boxes');
  }
  pendingBox(code: string): Observable<PendingBoxData> {
    return this.http.get<PendingBoxData>(`/api/planimetria/pending-boxes/${encodeURIComponent(code)}`);
  }
  associateBoxManually(code: string, records: BoxRecordInput[]): Observable<ImportSummary> {
    return this.http.post<ImportSummary>(`/api/planimetria/pending-boxes/${encodeURIComponent(code)}/records`, { records });
  }

  template(kind: 'inventory' | 'observations'): Observable<Blob> {
    return this.http.get(`/api/imports/template?kind=${kind}`, { responseType: 'blob' });
  }
  coordinatorRecordsTemplate(): Observable<Blob> {
    return this.http.get('/api/production/assignments/coordinator-records', { responseType: 'blob' });
  }
  assignmentTemplate(): Observable<Blob> {
    return this.http.get('/api/production/assignments/template', { responseType: 'blob' });
  }
  coordinatorOptions(): Observable<CoordinatorOption[]> {
    return this.http.get<CoordinatorOption[]>('/api/production/coordinator-assignments/coordinators');
  }
  coordinatorBoxAssignments(filters: { query?: string; state?: string; coordinatorUserId?: number; leader?: string } = {}): Observable<CoordinatorBoxAssignment[]> {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(filters)) if (value !== undefined && value !== '') params = params.set(key, String(value));
    return this.http.get<CoordinatorBoxAssignment[]>('/api/production/coordinator-assignments/boxes', { params });
  }
  /** `qualityMode` solo aplica al quitar líder operativo: 'keep' respeta lo ya asignado a digitalizadores; 'remove' también lo libera. */
  assignBoxesToCoordinator(boxCodes: string[], coordinatorUserId: number | null, qualityMode?: 'keep' | 'remove'): Observable<BoxAssignmentBatchResult> {
    return this.http.put<BoxAssignmentBatchResult>('/api/production/coordinator-assignments', { boxCodes, coordinatorUserId, ...(qualityMode ? { qualityMode } : {}) });
  }
  coordinatorAssignmentTemplate(): Observable<Blob> {
    return this.http.get('/api/production/coordinator-assignments/template', { responseType: 'blob' });
  }
  uploadCoordinatorAssignments(file: File): Observable<AssignmentImportSummary> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<AssignmentImportSummary>('/api/production/coordinator-assignments/import-excel', form);
  }
  usersTemplate(): Observable<Blob> {
    return this.http.get('/api/admin/users/template', { responseType: 'blob' });
  }
  uploadUsers(file: File): Observable<AssignmentImportSummary> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<AssignmentImportSummary>('/api/admin/users/import-excel', form);
  }
  loadedBoxesTemplate(): Observable<Blob> {
    return this.http.get('/api/production/assignments/loaded-boxes/template', { responseType: 'blob' });
  }
  uploadLoadedBoxes(file: File): Observable<AssignmentImportSummary> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<AssignmentImportSummary>('/api/production/assignments/loaded-boxes/import-excel', form);
  }
  uploadAssignments(file: File): Observable<AssignmentImportSummary> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<AssignmentImportSummary>('/api/production/assignments/import-excel', form);
  }

  users(): Observable<UserAccount[]> { return this.http.get<UserAccount[]>('/api/admin/users'); }
  companies(): Observable<Company[]> { return this.http.get<Company[]>('/api/admin/companies'); }
  createCompany(input: CompanySettings): Observable<Company> { return this.http.post<Company>('/api/admin/companies', input); }
  updateCompany(id: number, input: CompanySettings): Observable<Company> {
    return this.http.put<Company>(`/api/admin/companies/${id}`, input);
  }
  tenantUsers(empresaId: number): Observable<UserAccount[]> {
    return this.http.get<UserAccount[]>('/api/admin/users', { params: { empresaId } });
  }
  projectUsers(): Observable<ProjectUser[]> { return this.http.get<ProjectUser[]>('/api/admin/platform/users'); }
  createTenantUser(input: { username: string; password: string; role: string; empresaId?: number; firstName?: string; lastName?: string }): Observable<UserAccount> {
    return this.http.post<UserAccount>('/api/admin/users', input);
  }
  updateTenantUser(id: number, input: { username: string; role: string; isActive: boolean; password?: string; empresaId: number; firstName?: string | null; lastName?: string | null }): Observable<UserAccount> {
    return this.http.put<UserAccount>(`/api/admin/users/${id}`, input);
  }
  createUser(input: { username: string; password: string; role: string; firstName?: string; lastName?: string }): Observable<UserAccount> {
    return this.http.post<UserAccount>('/api/admin/users', input);
  }
  userNamesTemplate(): Observable<Blob> {
    return this.http.get('/api/admin/users/names-template', { responseType: 'blob' });
  }
  uploadUserNames(file: File, empresaId?: number | null): Observable<AssignmentImportSummary> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<AssignmentImportSummary>('/api/admin/users/import-names-excel', form,
      empresaId ? { params: { empresaId } } : {});
  }
  updateUser(id: number, input: { username: string; role: string; isActive: boolean; password?: string; firstName?: string | null; lastName?: string | null }): Observable<UserAccount> {
    return this.http.put<UserAccount>(`/api/admin/users/${id}`, input);
  }
  leaderMappings(): Observable<LeaderMapping[]> { return this.http.get<LeaderMapping[]>('/api/admin/leader-mappings'); }
  saveLeaderMapping(leader: string, userId: number): Observable<LeaderMapping> {
    return this.http.put<LeaderMapping>('/api/admin/leader-mappings', { leader, userId });
  }
  deleteLeaderMapping(leader: string): Observable<boolean> {
    return this.http.delete<boolean>('/api/admin/leader-mappings', { params: { leader } });
  }
  previewLeaderMapping(leader: string, userId: number): Observable<LeaderMappingImpact> {
    return this.http.post<LeaderMappingImpact>('/api/admin/leader-mappings/preview', { leader, userId });
  }
  assignments(filters: { query?: string; assignmentState?: string; assignedUserId?: number; page?: number; pageSize?: number;
    idFrom?: string; idTo?: string; eligibleFor?: number }): Observable<AssignmentPage> {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(filters)) if (value !== undefined && value !== '') params = params.set(key, value);
    return this.http.get<AssignmentPage>('/api/admin/assignments', { params });
  }
  assignBoxesToQuality(boxCodes: string[], userId: number): Observable<BoxQualityBatchResult> {
    return this.http.put<BoxQualityBatchResult>('/api/production/assignments/boxes', { boxCodes, userId });
  }
  managerUsers(managerId: number): Observable<number[]> { return this.http.get<number[]>(`/api/admin/manager-users/${managerId}`); }
  addManagerUser(managerId: number, userId: number): Observable<void> {
    return this.http.post<void>('/api/admin/manager-users', { managerId, userId });
  }
  removeManagerUser(managerId: number, userId: number): Observable<void> {
    return this.http.delete<void>(`/api/admin/manager-users/${managerId}/${userId}`);
  }
}
