import { CommonModule } from '@angular/common';
import { Component, DestroyRef, inject, OnInit, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize, forkJoin, Observable, Subscription } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { ImportCenterComponent } from '../imports/import-center.component';
import { ProductionTrackingComponent } from '../records/production-tracking.component';
import {
  Person, ProductionDashboardOverview, ProductionDashboardQuery, ProductionInventoryBoxPage,
  ProductionFileMetadata, ProductionInventoryFilePage, QualityRecordValidation, UnlinkedAuditFilePage, CoordinatorDashboardMetrics, CoordinatorBoxSummary, LeaderMapping,
} from '../../core/models';

type Batch = 'dashboard' | 'coordinator' | 'coordinatorBoxes' | 'boxes' | 'files' | 'metadata' | 'validation' | 'activity' | 'people' | 'unlinked';

@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [CommonModule, FormsModule, ImportCenterComponent, ProductionTrackingComponent],
  templateUrl: './dashboard.component.html',
  styleUrl: './dashboard.component.scss',
})
export class DashboardComponent implements OnInit {
  private readonly api = inject(ApiService);
  private readonly auth = inject(AuthService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly requests = new Map<Batch, Subscription>();
  private debounce?: ReturnType<typeof setTimeout>;
  private activeQuery: ProductionDashboardQuery = {};
  private readonly numbers = new Intl.NumberFormat('es-CO');
  private readonly dates = new Intl.DateTimeFormat('es-CO', {
    dateStyle: 'medium', timeStyle: 'short', timeZone: 'America/Bogota',
  });

  readonly company = this.auth.empresa;
  readonly isCoordinator = this.auth.isQualityCoordinator;
  readonly canManageFiles = this.auth.isAdmin;
  readonly canImportInventory = this.auth.canImport;
  readonly inventoryUploadOpen = signal(false);
  readonly people = signal<Person[]>([]);
  readonly overview = signal<ProductionDashboardOverview | null>(null);
  readonly inventory = signal<ProductionInventoryBoxPage | null>(null);
  readonly coordinatorMetrics = signal<CoordinatorDashboardMetrics | null>(null);
  readonly coordinatorBoxes = signal<CoordinatorBoxSummary[]>([]);
  readonly leaderMappings = signal<LeaderMapping[]>([]);
  readonly filePage = signal<ProductionInventoryFilePage | null>(null);
  readonly fileDetail = signal<ProductionFileMetadata | null | undefined>(undefined);
  readonly fileValidation = signal<QualityRecordValidation | null>(null);
  readonly dpiOverrideBusy = signal(false);
  readonly dpiOverrideError = signal('');
  readonly dpiOverrideMessage = signal('');
  readonly pending = signal<Partial<Record<Batch, boolean>>>({});
  readonly errors = signal<Partial<Record<Batch, string>>>({});
  readonly message = signal('');
  readonly lastUpdated = signal<Date | null>(null);
  readonly expandedBox = signal<string | null>(null);
  readonly expandedFileId = signal<string | null>(null);
  readonly selectedIds = signal<Set<string>>(new Set());
  readonly assigning = signal(false);
  readonly exporting = signal(false);
  readonly exportError = signal('');
  readonly unlinked = signal<UnlinkedAuditFilePage | null>(null);
  readonly showingUnlinked = signal(false);
  readonly linkingFileId = signal<number | null>(null);
  readonly linking = signal(false);
  readonly linkError = signal('');
  linkRecordId = '';
  readonly activityPage = signal(1);
  readonly peoplePage = signal(1);
  readonly overviewBatchSize = 25;

  query = '';
  processingBox = '';
  loadStatus = '';
  boxState = '';
  pageSize = 25;
  assignUserId = '';
  leaderFilter = '';
  assignedFilter = '';
  metricsFrom = '';
  metricsTo = '';
  coordinatorQueue: 'leader' | 'mine' | 'by-user' = 'by-user';
  dpiOverrideReason = '';

  ngOnInit(): void {
    if (this.canManageFiles()) {
      const peopleRequest = this.api.visiblePeople().subscribe({
        next: people => this.people.set(people),
        error: () => this.message.set('No fue posible consultar los usuarios de la empresa.'),
      });
      this.destroyRef.onDestroy(() => peopleRequest.unsubscribe());
    }
    if (this.isCoordinator()) this.api.leaderMappings().pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({ next: mappings => this.leaderMappings.set(mappings), error: () => this.leaderMappings.set([]) });
    this.destroyRef.onDestroy(() => this.cancelRequests());
    this.load();
  }

  load(debounced = false): void {
    this.cancelRequests();
    this.inventory.set(null);
    this.overview.set(null);
    this.unlinked.set(null);
    this.startFileLink(null);
    this.lastUpdated.set(null);
    this.closeBox();
    this.clearSelection();
    this.activityPage.set(1);
    this.peoplePage.set(1);
    this.errors.set({});
    const query: ProductionDashboardQuery = {
      query: this.query.trim() || undefined,
      processingBox: this.processingBox.trim() || undefined,
      loadStatus: this.loadStatus || undefined,
      boxState: this.boxState || undefined,
      assignmentState: 'all',
      reviewState: 'all',
    };
    this.activeQuery = query;
    this.pending.set({ dashboard: true });
    const fetch = () => {
      this.loadUnlinked(1);
      if (this.isCoordinator()) {
        this.request('coordinator', this.api.coordinatorDashboard({
          leaderUserId: this.leaderFilter ? Number(this.leaderFilter) : undefined,
          assignedUserId: this.assignedFilter ? Number(this.assignedFilter) : undefined,
          from: this.metricsFrom || undefined, to: this.metricsTo || undefined,
        }), data => this.coordinatorMetrics.set(data));
        this.loadCoordinatorBoxes();
      }
      this.request('dashboard', forkJoin({
        overview: this.api.productionOverview(query),
        inventory: this.api.productionInventory({ ...query, page: 1, pageSize: this.pageSize }),
      }), data => {
        this.overview.set(data.overview);
        this.inventory.set(data.inventory);
        this.lastUpdated.set(new Date());
        const match = data.inventory.items[0];
        if ((query.query || query.processingBox) && data.inventory.total === 1 && match) {
          this.toggleBox(match.processingBox);
        }
      });
    };
    if (debounced) this.debounce = setTimeout(fetch, 350);
    else fetch();
  }

  clearFilters(): void {
    this.query = this.processingBox = this.loadStatus = this.boxState = '';
    this.leaderFilter = this.assignedFilter = this.metricsFrom = this.metricsTo = '';
    this.load();
  }

  selectCoordinatorQueue(queue: 'leader' | 'mine' | 'by-user'): void {
    this.coordinatorQueue = queue;
    this.loadCoordinatorBoxes();
  }

  private loadCoordinatorBoxes(): void {
    this.request('coordinatorBoxes', this.api.coordinatorBoxes({
      queue: this.coordinatorQueue,
      assignedUserId: this.coordinatorQueue === 'by-user' && this.assignedFilter ? Number(this.assignedFilter) : undefined,
      query: this.query.trim() || undefined, from: this.metricsFrom || undefined, to: this.metricsTo || undefined,
    }), data => this.coordinatorBoxes.set(data));
  }

  filterFiles(state: string): void { this.loadStatus = this.loadStatus === state ? '' : state; this.load(); }
  filterBoxes(state: string): void { this.boxState = this.boxState === state ? '' : state; this.load(); }

  loadUnlinked(page: number): void {
    this.startFileLink(null);
    this.request('unlinked', this.api.unlinkedAuditFiles(this.activeQuery.query ?? '', page),
      data => this.unlinked.set(data));
  }

  toggleUnlinked(): void { this.showingUnlinked.update(open => !open); }

  startFileLink(fileId: number | null): void {
    if (this.linking()) return;
    this.linkingFileId.set(fileId);
    this.linkRecordId = '';
    this.linkError.set('');
  }

  saveFileLink(fileId: number): void {
    const id = this.linkRecordId.trim();
    if (!this.canManageFiles() || this.linking() || !id) return;
    this.linking.set(true);
    this.linkError.set('');
    this.api.linkAuditFile(fileId, id).pipe(takeUntilDestroyed(this.destroyRef),
      finalize(() => this.linking.set(false))).subscribe({
      next: () => {
        this.linking.set(false);
        this.message.set(`Archivo vinculado al ID ${id}.`);
        this.load();
      },
      error: error => this.linkError.set(this.errorText(error, 'No se pudo vincular el archivo.')),
    });
  }

  downloadInventory(): void {
    if (this.exporting()) return;
    this.exporting.set(true);
    this.exportError.set('');
    this.api.exportProductionInventory().pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.exporting.set(false)),
    ).subscribe({
      next: file => {
        const url = URL.createObjectURL(file);
        const link = document.createElement('a');
        link.href = url;
        link.download = 'inventario-produccion.xlsx';
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
      },
      error: () => this.exportError.set('No se pudo descargar el inventario. Intenta de nuevo.'),
    });
  }

  changePageSize(size: number): void {
    this.pageSize = size;
    this.load();
  }

  changeBoxes(page: number): void {
    if (this.pending().boxes || !this.inventory() || page < 1) return;
    this.closeBox();
    this.request('boxes', this.api.productionInventory({ ...this.activeQuery, page, pageSize: this.pageSize }), data => {
      if (page > 1 && !data.items.length) {
        this.load();
        return;
      }
      this.inventory.set(data);
    });
  }

  toggleBox(box: string): void {
    const wasOpen = this.expandedBox() === box;
    this.closeBox();
    if (wasOpen) return;
    this.expandedBox.set(box);
    this.loadBox(1);
  }

  loadBox(page: number): void {
    const box = this.expandedBox();
    if (!box || page < 1) return;
    this.closeFile();
    this.request('files', this.api.productionInventoryFiles(box, {
      ...this.activeQuery, page, pageSize: this.pageSize,
    }), files => this.filePage.set(files));
  }

  toggleFile(id: string): void {
    const wasOpen = this.expandedFileId() === id;
    this.closeFile();
    if (wasOpen) return;
    this.expandedFileId.set(id);
    this.request('metadata', this.api.productionFileMetadata(id), result => this.fileDetail.set(result));
    if (this.isCoordinator()) this.request('validation', this.api.qualityValidation(id), result => this.fileValidation.set(result));
  }

  saveDpiOverride(fileId: number, revoke = false): void {
    const recordId = this.expandedFileId();
    const file = this.fileValidation()?.files.find(item => item.fileId === fileId);
    const reason = this.dpiOverrideReason.trim();
    if (!this.isCoordinator() || !recordId || !file || this.dpiOverrideBusy()) return;
    if (revoke ? !file.hasApprovedDpiOverride : (!file.hasLowDpi || reason.length < 5 || reason.length > 500)) {
      this.dpiOverrideError.set('Para aprobar, el archivo debe tener DPI bajo y el motivo debe tener entre 5 y 500 caracteres.');
      return;
    }
    this.dpiOverrideBusy.set(true); this.dpiOverrideError.set(''); this.dpiOverrideMessage.set('');
    const action = revoke ? this.api.revokeDpiOverride(fileId, recordId)
      : this.api.approveDpiOverride(fileId, recordId, reason);
    action.pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.dpiOverrideBusy.set(false))).subscribe({
      next: () => {
        this.dpiOverrideReason = '';
        this.dpiOverrideMessage.set(revoke ? 'Excepción de DPI revocada.' : 'Excepción de DPI aprobada.');
        this.request('metadata', this.api.productionFileMetadata(recordId), result => this.fileDetail.set(result));
        this.request('validation', this.api.qualityValidation(recordId), result => this.fileValidation.set(result));
      },
      error: error => this.dpiOverrideError.set(this.errorText(error, 'No se pudo guardar la excepción de DPI.')),
    });
  }

  metadataFields(file: ProductionFileMetadata): [string, string | number | null][] {
    return [
      ['ID de archivo', file.id], ['ID de resultado', file.resultId], ['ID de tarea', file.taskId],
      ['Nombre', file.fileName], ['Ruta', file.filePath], ['Origen', file.source],
      ['Páginas', file.pages], ['Tamaño (bytes)', file.sizeBytes === null ? null : this.formatNumber(file.sizeBytes)],
      ['Fecha de creación', file.createdAt ? this.formatDateTime(file.createdAt) : null], ['Formato', file.fileFormat],
      ['DPI horizontal', file.dpiX], ['DPI vertical', file.dpiY],
      ['OCR', file.hasOcr === null ? null : file.hasOcr ? 'Sí' : 'No'],
      ['Compresión', file.compression], ['ID de empresa', file.empresaId],
    ];
  }

  changeOverview(section: 'people' | 'activity', page: number): void {
    if (this.pending()[section] || page < 1) return;
    const pageParam = section === 'people' ? { peoplePage: page } : { activityPage: page };
    this.request(section, this.api.productionOverview({ ...this.activeQuery, ...pageParam }), data => {
      if (section === 'people') {
        this.overview.update(current => current && ({ ...current, people: data.people, peopleTotal: data.peopleTotal }));
        this.peoplePage.set(page);
      } else {
        this.overview.update(current => current && ({ ...current, recent: data.recent }));
        this.activityPage.set(page);
      }
    });
  }

  advanceOnScroll(event: Event, busy: boolean, hasNext: boolean, advance: () => void): void {
    const panel = event.currentTarget as HTMLElement;
    if (!busy && hasNext && panel.scrollTop > 0 && panel.scrollHeight - panel.clientHeight - panel.scrollTop < 12) {
      advance();
      panel.scrollTop = 0;
    }
  }

  readonly nextActivity = () => this.changeOverview('activity', this.activityPage() + 1);
  readonly nextPeople = () => this.changeOverview('people', this.peoplePage() + 1);
  readonly nextBoxes = () => this.changeBoxes((this.inventory()?.page ?? 0) + 1);
  readonly nextFiles = () => this.loadBox((this.filePage()?.page ?? 0) + 1);

  personName(id: number | null): string {
    if (id === null) return 'Sin asignar';
    const user = this.auth.user();
    if (user?.id === id) return user.username;
    return this.people().find(person => person.id === id)?.username ?? `Cuenta ${id}`;
  }

  toggleSelected(id: string, checked: boolean): void {
    this.selectedIds.update(current => {
      const next = new Set(current);
      if (!checked) next.delete(id);
      else if (next.size < 100) next.add(id);
      return next;
    });
  }

  clearSelection(): void { this.selectedIds.set(new Set()); }
  qualityPeople(): Person[] { return this.people().filter(person => person.role.toLowerCase() === 'user'); }
  coordinatorUsernames(ids: number[]): string {
    return ids.map(id => this.people().find(person => person.id === id)?.username ?? `ID ${id}`).join(', ');
  }

  assignSelected(): void {
    const ids = [...this.selectedIds()];
    const target = this.qualityPeople().find(person => person.id === Number(this.assignUserId));
    if (!this.isCoordinator() || this.assigning() || !ids.length || !target ||
        !window.confirm(`¿Asignar ${ids.length} registros a ${target.username}?`)) return;
    this.assigning.set(true);
    this.api.assignRecords(ids, target.id).subscribe({
      next: result => {
        const assigned = result.results.filter(row => row.status === 'assigned').length;
        this.message.set(`${assigned} de ${ids.length} registros asignados.`);
        this.assigning.set(false);
        this.load();
      },
      error: error => {
        this.message.set(this.errorText(error, 'No fue posible asignar los registros seleccionados.'));
        this.assigning.set(false);
      },
    });
  }

  batchPending(section: Batch): boolean { return !!this.pending()[section]; }
  batchError(section: Batch): string | undefined { return this.errors()[section]; }

  totalPages(total: number, size: number): number { return Math.max(1, Math.ceil(total / size)); }
  formatNumber(value: number): string { return this.numbers.format(value); }
  formatDateTime(value: string | Date): string {
    const date = value instanceof Date ? value : new Date(/(?:Z|[+-]\d{2}:\d{2})$/i.test(value) ? value : `${value}Z`);
    return this.dates.format(date);
  }

  private closeBox(): void {
    this.cancel('files');
    this.expandedBox.set(null);
    this.filePage.set(null);
    this.closeFile();
  }

  private closeFile(): void {
    this.cancel('metadata');
    this.cancel('validation');
    this.expandedFileId.set(null);
    this.fileDetail.set(undefined);
    this.fileValidation.set(null);
    this.dpiOverrideError.set('');
    this.dpiOverrideMessage.set('');
  }

  private cancelRequests(): void {
    clearTimeout(this.debounce);
    for (const request of this.requests.values()) request.unsubscribe();
    this.requests.clear();
    this.pending.set({});
  }

  private cancel(batch: Batch): void {
    this.requests.get(batch)?.unsubscribe();
    this.requests.delete(batch);
    this.pending.update(current => ({ ...current, [batch]: false }));
    this.errors.update(current => ({ ...current, [batch]: undefined }));
  }

  private request<T>(batch: Batch, source: Observable<T>, next: (data: T) => void): void {
    this.cancel(batch);
    this.pending.update(current => ({ ...current, [batch]: true }));
    this.requests.set(batch, source.subscribe({
      next: data => {
        this.pending.update(current => ({ ...current, [batch]: false }));
        next(data);
      },
      error: error => {
        this.pending.update(current => ({ ...current, [batch]: false }));
        this.errors.update(current => ({ ...current, [batch]: this.errorText(error, 'No fue posible cargar estos datos.') }));
      },
    }));
  }

  private errorText(error: HttpErrorResponse, fallback: string): string { return error.error?.error ?? fallback; }
}
