import { Location } from '@angular/common';
import { CommonModule } from '@angular/common';
import { Component, computed, DestroyRef, inject, OnInit, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatSelectModule } from '@angular/material/select';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { catchError, finalize, forkJoin, Observable, of, Subscription } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { ImportCenterComponent } from '../imports/import-center.component';
import { ProductionTrackingComponent } from '../records/production-tracking.component';
import { SearchableSelectDirective } from '../../shared/searchable-select.directive';
import { DpiExceptionDialogComponent } from '../../shared/dpi-exception-dialog.component';
import { BoxExcelButtonComponent } from '../../shared/box-excel-button.component';
import { EmptyStateComponent } from '../../shared/empty-state.component';
import { SkeletonComponent } from '../../shared/skeleton.component';
import { StatusBadgeComponent } from '../../shared/status-badge.component';
import { ToastService } from '../../shared/toast.service';
import { blockedFormatLabel, errorText, formatDateTime, formatNumber, isTiff, normalizedFormat } from '../../shared/format';
import { AssignmentExcelDialogComponent } from './assignment-excel-dialog.component';
import { CoordinatorKpisComponent } from './coordinator-kpis.component';
import { CoordinatorQueueFilters, CoordinatorQueuesComponent } from './coordinator-queues.component';
import { LeaderSummaryComponent } from './leader-summary.component';
import {
  CoordinatorDashboardMetrics, Person, ProductionDashboardOverview, ProductionDashboardQuery,
  ProductionFileMetadata, ProductionInventoryBoxPage, ProductionInventoryFilePage, QualityFileValidation, QualityRecordValidation, LeaderSummaryRow,
} from '../../core/models';

type Batch = 'dashboard' | 'boxes' | 'files' | 'metadata' | 'validation' | 'activity' | 'people';

@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [BoxExcelButtonComponent, 
    CommonModule, FormsModule, MatFormFieldModule, MatSelectModule, ImportCenterComponent, ProductionTrackingComponent,
    SearchableSelectDirective, DpiExceptionDialogComponent, EmptyStateComponent, SkeletonComponent, StatusBadgeComponent,
    AssignmentExcelDialogComponent, CoordinatorKpisComponent, CoordinatorQueuesComponent,
    LeaderSummaryComponent,
  ],
  templateUrl: './dashboard.component.html',
  styleUrl: './dashboard.component.scss',
})
export class DashboardComponent implements OnInit {
  private readonly location = inject(Location);
  private readonly api = inject(ApiService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly requests = new Map<Batch, Subscription>();
  private metricsRequest?: Subscription;
  private leadersRequest?: Subscription;
  readonly leaders = signal<LeaderSummaryRow[] | null>(null);
  readonly leadersFailed = signal(false);
  private debounce?: ReturnType<typeof setTimeout>;
  private activeQuery: ProductionDashboardQuery = {};

  readonly isCoordinator = this.auth.isQualityCoordinator;
  readonly canViewCoordinatorDashboard = this.auth.canViewCoordinatorDashboard;
  readonly canManageFiles = this.auth.isAdmin;
  readonly canImportInventory = this.auth.canImport;
  readonly inventoryUploadOpen = signal(false);
  readonly excelOpen = signal(false);
  readonly people = signal<Person[]>([]);
  readonly overview = signal<ProductionDashboardOverview | null>(null);
  readonly inventory = signal<ProductionInventoryBoxPage | null>(null);
  readonly coordinatorMetrics = signal<CoordinatorDashboardMetrics | null>(null);
  readonly metricsLoading = signal(false);
  private readonly metricsFallback = signal(false);
  readonly kpis = computed<CoordinatorDashboardMetrics | null>(() => {
    const metrics = this.coordinatorMetrics();
    if (metrics || !this.metricsFallback()) return metrics;
    const stock = this.inventory();
    return stock ? {
      totalBoxes: 0, completedBoxes: stock.completedBoxes, pendingBoxes: 0,
      totalFiles: stock.totalFiles, processedFiles: stock.processedFiles, pendingFiles: stock.totalFiles - stock.processedFiles,
      processedPages: stock.processedPages, totalPages: stock.totalPages, externallyCompletedFiles: 0,
      totalRecords: stock.totalFiles, processedRecords: stock.processedFiles, pendingRecords: stock.totalFiles - stock.processedFiles,
      externalProcessedPages: stock.processedPages,
    } : null;
  });
  readonly queueFilters = signal<CoordinatorQueueFilters>({});
  readonly queueRefresh = signal(0);
  readonly filePage = signal<ProductionInventoryFilePage | null>(null);
  readonly fileDetail = signal<ProductionFileMetadata | null | undefined>(undefined);
  readonly fileValidation = signal<QualityRecordValidation | null>(null);
  readonly dpiDialogFile = signal<QualityFileValidation | null>(null);
  readonly dpiOverrideBusy = signal(false);
  readonly pending = signal<Partial<Record<Batch, boolean>>>({});
  readonly errors = signal<Partial<Record<Batch, string>>>({});
  readonly lastUpdated = signal<Date | null>(null);
  readonly expandedBox = signal<string | null>(null);
  readonly expandedCompleted = computed(() => !!this.inventory()?.items.some(
    box => box.processingBox === this.expandedBox() && box.completed));
  readonly emptyBox = computed(() => this.inventory()?.items.find(
    box => box.processingBox === this.expandedBox() && box.fileCount === 0));
  /** Expediente (caja + ID) abierto en el detalle de archivos. */
  readonly expandedFileKey = signal<number | null>(null);
  /** ID visible del expediente abierto. */
  readonly expandedFileId = computed(() => this.filePage()?.items.find(file => file.key === this.expandedFileKey())?.id ?? null);
  readonly exporting = signal(false);
  readonly activityPage = signal(1);
  readonly peoplePage = signal(1);
  readonly overviewBatchSize = 25;
  readonly isTiff = isTiff;
  readonly blockedFormatLabel = blockedFormatLabel;

  query = '';
  processingBox = '';
  loadStatus = '';
  boxState = '';
  activityStatus = '';
  pageSize = 25;
  assignedFilter = '';
  metricsFrom = '';
  metricsTo = '';

  ngOnInit(): void {
    if (this.canManageFiles()) {
      this.api.visiblePeople().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: people => this.people.set(people),
        error: () => this.toast.error('No fue posible consultar los usuarios del producto.'),
      });
    }
    this.destroyRef.onDestroy(() => { this.cancelRequests(); this.metricsRequest?.unsubscribe(); });
    this.load();
  }

  load(debounced = false): void {
    this.cancelRequests();
    this.inventory.set(null);
    this.overview.set(null);
    this.lastUpdated.set(null);
    this.closeBox();
    this.activityPage.set(1);
    this.peoplePage.set(1);
    this.activityStatus = '';
    this.errors.set({});
    const query: ProductionDashboardQuery = {
      query: this.query.trim() || undefined,
      processingBox: this.processingBox.trim() || undefined,
      loadStatus: this.loadStatus || undefined,
      boxState: this.boxState === 'empty' ? undefined : this.boxState || undefined,
      assignmentState: 'all',
      reviewState: 'all',
    };
    this.activeQuery = query;
    this.pending.set({ dashboard: true });
    const fetch = () => {
      if (this.canViewCoordinatorDashboard()) this.loadCoordinatorMetrics();
      if (this.canImportInventory()) this.loadLeaders();
      if (this.isCoordinator()) {
        this.queueFilters.set({
          query: query.query, from: this.metricsFrom || undefined, to: this.metricsTo || undefined,
          assignedUserId: this.assignedFilter ? Number(this.assignedFilter) : undefined,
        });
      }
      this.request('dashboard', forkJoin({
        overview: this.api.productionOverview(query),
        inventory: this.api.productionInventory({ ...query, boxState: this.boxState || undefined, page: 1, pageSize: this.pageSize }),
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

  refreshAll(): void {
    this.queueRefresh.update(value => value + 1);
    this.load();
  }

  private loadLeaders(): void {
    this.leadersRequest?.unsubscribe();
    this.leaders.set(null);
    this.leadersFailed.set(false);
    this.leadersRequest = this.api.leadersSummary({ from: this.metricsFrom || undefined, to: this.metricsTo || undefined })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({ next: rows => this.leaders.set(rows), error: () => this.leadersFailed.set(true) });
  }

  /** El inventario de respaldo no incluye cifras de planimetría. */
  private loadCoordinatorMetrics(): void {
    this.metricsRequest?.unsubscribe();
    this.metricsLoading.set(true);
    this.metricsRequest = this.api.coordinatorDashboard({
      assignedUserId: this.assignedFilter ? Number(this.assignedFilter) : undefined,
      from: this.metricsFrom || undefined, to: this.metricsTo || undefined,
    }).pipe(catchError(() => of(null)), finalize(() => this.metricsLoading.set(false))).subscribe(metrics => {
      this.coordinatorMetrics.set(metrics);
      this.metricsFallback.set(!metrics);
    });
  }

  activeFilterCount(): number {
    return [this.query, this.processingBox, this.loadStatus, this.assignedFilter, this.metricsFrom, this.metricsTo]
      .filter(value => !!value?.trim()).length;
  }

  clearFilters(): void {
    this.query = this.processingBox = this.loadStatus = this.boxState = '';
    this.assignedFilter = this.metricsFrom = this.metricsTo = '';
    this.load();
  }

  onExcelImported(): void {
    this.queueRefresh.update(value => value + 1);
    this.load();
  }

  viewBoxFiles(box: string): void {
    this.boxState = '';
    this.query = this.loadStatus = '';
    this.processingBox = box;
    this.load();
    setTimeout(() => document.getElementById('inventory-heading')?.scrollIntoView({ behavior: 'smooth', block: 'start' }), 50);
  }

  boxUrl(box: string): string { return this.location.prepareExternalUrl(`/calidad/cajas/${encodeURIComponent(box)}`); }

  filterBoxes(state: string): void { this.boxState = this.boxState === state ? '' : state; this.load(); }

  downloadInventory(complete = false): void {
    if (this.exporting()) return;
    this.exporting.set(true);
    this.api.boxReport({ state: 'todas', complete }).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.exporting.set(false)),
    ).subscribe({
      next: file => {
        const url = URL.createObjectURL(file);
        const link = document.createElement('a');
        link.href = url;
        link.download = complete ? 'reporte-cajas-completo.xlsx' : 'reporte-cajas.xlsx';
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        this.toast.success('Inventario exportado', 'Revisa tu carpeta de descargas.');
      },
      error: error => this.toast.error('No se pudo descargar el reporte', errorText(error, 'Intenta de nuevo.')),
    });
  }

  downloadNasFiles(): void {
    if (this.exporting()) return;
    this.exporting.set(true);
    this.api.nasFilesInventory().pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.exporting.set(false)),
    ).subscribe({
      next: file => {
        const url = URL.createObjectURL(file);
        const link = document.createElement('a');
        link.href = url;
        link.download = 'cajas-con-archivos.xlsx';
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        this.toast.success('Cajas con archivos exportado', 'Revisa tu carpeta de descargas.');
      },
      error: error => this.toast.error('No se pudo descargar el reporte', errorText(error, 'Intenta de nuevo.')),
    });
  }

  changePageSize(size: number): void {
    this.pageSize = size;
    this.load();
  }

  changeBoxes(page: number): void {
    if (this.pending().boxes || !this.inventory() || page < 1) return;
    this.closeBox();
    this.request('boxes', this.api.productionInventory({ ...this.activeQuery, boxState: this.boxState || undefined, page, pageSize: this.pageSize }), data => {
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
    if (!this.emptyBox()) this.loadBox(1);
  }

  loadBox(page: number): void {
    const box = this.expandedBox();
    if (!box || page < 1) return;
    this.closeFile();
    this.request('files', this.api.productionInventoryFiles(box, {
      ...this.activeQuery, page, pageSize: this.pageSize,
    }), files => this.filePage.set(files));
  }

  toggleFile(key: number): void {
    const wasOpen = this.expandedFileKey() === key;
    this.closeFile();
    if (wasOpen) return;
    this.expandedFileKey.set(key);
    this.request('metadata', this.api.productionFileMetadata(key), result => this.fileDetail.set(result));
    if (this.isCoordinator()) this.request('validation', this.api.qualityValidation(key), result => this.fileValidation.set(result));
  }

  reloadValidation(): void {
    const recordKey = this.expandedFileKey();
    if (!recordKey) return;
    this.request('metadata', this.api.productionFileMetadata(recordKey), result => this.fileDetail.set(result));
    this.request('validation', this.api.qualityValidation(recordKey), result => this.fileValidation.set(result));
  }

  async revokeDpiOverride(file: QualityFileValidation): Promise<void> {
    const recordKey = this.expandedFileKey();
    if (!this.isCoordinator() || !recordKey || !file.hasApprovedDpiOverride || this.dpiOverrideBusy()) return;
    const accepted = await this.toast.confirm({
      title: 'Revocar excepción de DPI',
      message: `El expediente ${file.fileName} volverá a bloquear el cierre de la caja mientras esté por debajo del mínimo.`,
      confirmLabel: 'Revocar excepción', tone: 'danger',
    });
    if (!accepted) return;
    this.dpiOverrideBusy.set(true);
    this.api.revokeDpiOverride(file.fileId, recordKey)
      .pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.dpiOverrideBusy.set(false)))
      .subscribe({
        next: () => { this.toast.success('Excepción de DPI revocada', file.fileName); this.reloadValidation(); },
        error: error => this.toast.error('No se pudo revocar la excepción', errorText(error, 'Intenta de nuevo.')),
      });
  }

  validationFor(fileId: number): QualityFileValidation | undefined {
    return this.fileValidation()?.files.find(item => item.fileId === fileId);
  }

  metadataFields(file: ProductionFileMetadata): [string, string | number | null][] {
    return [
      ['ID de expediente', file.id], ['ID de resultado', file.resultId], ['ID de tarea', file.taskId],
      ['Nombre', file.fileName], ['Ruta', file.filePath], ['Origen', file.source],
      ['Páginas', file.pages], ['Tamaño (bytes)', file.sizeBytes === null ? null : this.formatNumber(file.sizeBytes)],
      ['Fecha de creación', file.createdAt ? this.formatDateTime(file.createdAt) : null], ['Formato', file.fileFormat],
      ['DPI horizontal', file.dpiX], ['DPI vertical', file.dpiY],
      ['OCR', file.hasOcr === null ? null : file.hasOcr ? 'Sí' : 'No'],
      ['Compresión', file.compression], ['ID de producto', file.empresaId],
    ];
  }

  isBlockedFormat(format: string | null): boolean {
    const value = normalizedFormat(format);
    return !!value && value !== 'PDF' && value !== 'APPLICATION/PDF';
  }

  /** Filtra la tabla de colecciones por estado (todas / completadas / en curso / fallidas) sin recargar el resto. */
  filterActivity(status: string): void {
    this.activityStatus = status;
    this.activeQuery = { ...this.activeQuery, activityStatus: status || undefined };
    this.request('activity', this.api.productionOverview({ ...this.activeQuery, activityPage: 1 }), data => {
      this.overview.update(current => current && ({ ...current, recent: data.recent, recentTotal: data.recentTotal }));
      this.activityPage.set(1);
    });
  }

  changeOverview(section: 'people' | 'activity', page: number): void {
    if (this.pending()[section] || page < 1) return;
    const pageParam = section === 'people' ? { peoplePage: page } : { activityPage: page };
    this.request(section, this.api.productionOverview({ ...this.activeQuery, ...pageParam }), data => {
      if (section === 'people') {
        this.overview.update(current => current && ({ ...current, people: data.people, peopleTotal: data.peopleTotal }));
        this.peoplePage.set(page);
      } else {
        this.overview.update(current => current && ({ ...current, recent: data.recent, recentTotal: data.recentTotal }));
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
    const person = this.people().find(item => item.id === id);
    return person?.displayName || person?.username || `Cuenta ${id}`;
  }

  qualityPeople(): Person[] { return this.people().filter(person => person.role.toLowerCase() === 'user'); }

  batchPending(section: Batch): boolean { return !!this.pending()[section]; }
  batchError(section: Batch): string | undefined { return this.errors()[section]; }

  totalPages(total: number, size: number): number { return Math.max(1, Math.ceil(total / size)); }
  formatNumber(value: number): string { return formatNumber(value); }
  formatDateTime(value: string | Date): string { return formatDateTime(value); }

  private closeBox(): void {
    this.cancel('files');
    this.expandedBox.set(null);
    this.filePage.set(null);
    this.closeFile();
  }

  private closeFile(): void {
    this.cancel('metadata');
    this.cancel('validation');
    this.expandedFileKey.set(null);
    this.fileDetail.set(undefined);
    this.fileValidation.set(null);
    this.dpiDialogFile.set(null);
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
        this.errors.update(current => ({ ...current, [batch]: errorText(error, 'No fue posible cargar estos datos.') }));
      },
    }));
  }
}
