import { Injectable } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import {
  InventoryRecordDraft, InventoryRecordFilters, InventoryRecordPage, ProductionInventoryFile,
  AssignmentBatchResult, AssignmentPage, AuditResultFile, AuditResultPage, AuditResultsDashboard, Company, DashboardMetrics, DashboardStatus, ImportSummary, LeaderMapping, LeaderMappingImpact, LoginResponse, Person, ProductionNote,
  CompanySettings, ProductionInventoryBoxPage, ProductionInventoryFileDetail, ProductionInventoryFilePage, ProductionRecord, ProjectUser, RecordLookup, UserAccount,
} from './models';

@Injectable({ providedIn: 'root' })
export class ApiService {
  constructor(private readonly http: HttpClient) {}

  inventoryRecords(page: number, filters: InventoryRecordFilters = {}): Observable<InventoryRecordPage> {
    let params = new HttpParams().set('page', page);
    for (const [key, value] of Object.entries(filters)) params = params.set(key, value);
    return this.http.get<InventoryRecordPage>('/api/production/inventory/records', { params });
  }

  inventoryStatuses(ids: string[]): Observable<ProductionInventoryFile[]> {
    return this.http.post<ProductionInventoryFile[]>('/api/production/inventory/records/statuses', { ids });
  }

  inventoryRecordById(id: string): Observable<RecordLookup> {
    return this.http.get<RecordLookup>('/api/production/inventory/records/by-id', { params: { id } });
  }

  createInventoryRecord(input: InventoryRecordDraft): Observable<{ id: string }> {
    return this.http.post<{ id: string }>('/api/production/inventory/records', input);
  }

  visiblePeople(includeInactive = false): Observable<Person[]> {
    return this.http.get<Person[]>('/api/people', includeInactive ? { params: { includeInactive: true } } : {});
  }

  dashboard(filters: { userId?: number; from?: string; to?: string; status?: DashboardStatus; page?: number }): Observable<DashboardMetrics> {
    let params = new HttpParams();
    if (filters.userId) params = params.set('userId', filters.userId);
    if (filters.from) params = params.set('from', filters.from);
    if (filters.to) params = params.set('to', filters.to);
    if (filters.status) params = params.set('status', filters.status);
    if (filters.page) params = params.set('page', filters.page);
    return this.http.get<DashboardMetrics>('/api/dashboard', { params });
  }

  auditResultsDashboard(userId?: number): Observable<AuditResultsDashboard> {
    let params = new HttpParams();
    if (userId) params = params.set('userId', userId);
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

  productionInventory(filters: { query?: string; userId?: number; from?: string; to?: string; page?: number; pageSize?: number }): Observable<ProductionInventoryBoxPage> {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(filters)) if (value !== undefined && value !== '') params = params.set(key, value);
    return this.http.get<ProductionInventoryBoxPage>('/api/production/inventory', { params });
  }
  productionInventoryFiles(box: string, filters: { query?: string; userId?: number; from?: string; to?: string; page?: number; pageSize?: number; focusId?: string }): Observable<ProductionInventoryFilePage> {
    let params = new HttpParams().set('box', box);
    for (const [key, value] of Object.entries(filters)) if (value !== undefined && value !== '') params = params.set(key, value);
    return this.http.get<ProductionInventoryFilePage>('/api/production/inventory/boxes/files', { params });
  }
  productionInventoryPages(id: string): Observable<ProductionInventoryFileDetail> {
    return this.http.get<ProductionInventoryFileDetail>(`/api/production/inventory/files/${encodeURIComponent(id)}/pages`);
  }

  record(id: string, includeAudit = true): Observable<RecordLookup> {
    return this.http.get<RecordLookup>(`/api/production/${encodeURIComponent(id)}`, { params: { includeAudit } });
  }
  addNote(id: string, kind: 'Missing' | 'Observation', text: string): Observable<ProductionNote> {
    return this.http.post<ProductionNote>(`/api/production/${encodeURIComponent(id)}/notes`, { kind, text });
  }

  upload(kind: 'auto' | 'inventory' | 'observations', file: File): Observable<ImportSummary> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<ImportSummary>(`/api/imports/${kind}`, form);
  }

  template(kind: 'inventory' | 'observations'): Observable<Blob> {
    return this.http.get(`/api/imports/template?kind=${kind}`, { responseType: 'blob' });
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
  createTenantUser(input: { username: string; password: string; role: string; empresaId: number }): Observable<UserAccount> {
    return this.http.post<UserAccount>('/api/admin/users', input);
  }
  updateTenantUser(id: number, input: { username: string; role: string; isActive: boolean; password?: string; empresaId: number }): Observable<UserAccount> {
    return this.http.put<UserAccount>(`/api/admin/users/${id}`, input);
  }
  createUser(input: { username: string; password: string; role: string }): Observable<UserAccount> {
    return this.http.post<UserAccount>('/api/admin/users', input);
  }
  updateUser(id: number, input: { username: string; role: string; isActive: boolean; password?: string }): Observable<UserAccount> {
    return this.http.put<UserAccount>(`/api/admin/users/${id}`, input);
  }
  leaderMappings(): Observable<LeaderMapping[]> { return this.http.get<LeaderMapping[]>('/api/admin/leader-mappings'); }
  saveLeaderMapping(leader: string, userId: number): Observable<LeaderMapping> {
    return this.http.put<LeaderMapping>('/api/admin/leader-mappings', { leader, userId });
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
  assignRecords(recordIds: string[], userId: number): Observable<AssignmentBatchResult> {
    return this.http.put<AssignmentBatchResult>('/api/admin/production/assignments', { recordIds, userId });
  }
  managerUsers(managerId: number): Observable<number[]> { return this.http.get<number[]>(`/api/admin/manager-users/${managerId}`); }
  addManagerUser(managerId: number, userId: number): Observable<void> {
    return this.http.post<void>('/api/admin/manager-users', { managerId, userId });
  }
  removeManagerUser(managerId: number, userId: number): Observable<void> {
    return this.http.delete<void>(`/api/admin/manager-users/${managerId}/${userId}`);
  }
}
