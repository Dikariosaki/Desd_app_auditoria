import { Component, DestroyRef, computed, inject, OnInit, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { catchError, EMPTY, expand, forkJoin, from, map, mergeMap, Observable, of, reduce, Subscription, switchMap } from 'rxjs';
import { ApiService } from '../../../core/api.service';
import { AuthService } from '../../../core/auth.service';
import { Person, QualityFileValidation, QualityRecordTracking } from '../../../core/models';
import { DpiExceptionDialogComponent } from '../../../shared/dpi-exception-dialog.component';
import { EmptyStateComponent } from '../../../shared/empty-state.component';
import { blockedFormatLabel, errorText, formatDateTime, formatNumber, isTiff, normalizedFormat } from '../../../shared/format';
import { SkeletonComponent } from '../../../shared/skeleton.component';
import { StatusBadgeComponent } from '../../../shared/status-badge.component';
import { ToastService } from '../../../shared/toast.service';
import { BoxRecordRow, BoxRecordsTableComponent } from './box-records-table.component';
import { BoxTimelineComponent, TimelineStep } from './box-timeline.component';

type BoxState = 'pending' | 'open' | 'in-progress' | 'completed';

interface BoxHeader {
  boxCode: string;
  state: BoxState;
  recordCount: number;
  fileCount: number | null;
  totalPages: number | null;
  assignedAt: string | null;
  firstOpenedAt: string | null;
  processingStartedAt: string | null;
  completedAt: string | null;
  canClose: boolean | null;
  assignedUserIds: number[];
}

interface FileAlert { recordId: string; file: QualityFileValidation; }

/**
 * Box detail opened in a new tab. Quality users open, start and finish the box; coordinators and company
 * admins see it in read mode and can approve DPI exceptions.
 */
@Component({
  selector: 'app-quality-box-detail',
  standalone: true,
  imports: [BoxRecordsTableComponent, BoxTimelineComponent, DpiExceptionDialogComponent, EmptyStateComponent, SkeletonComponent, StatusBadgeComponent],
  templateUrl: './quality-box-detail.component.html',
})
export class QualityBoxDetailComponent implements OnInit {
  private readonly api = inject(ApiService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(ToastService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private detailRequest?: Subscription;
  readonly boxCode = this.route.snapshot.paramMap.get('boxCode') ?? '';
  readonly readMode = computed(() => !this.auth.isQualityUser());
  readonly canApproveDpi = computed(() => this.auth.isQualityCoordinator() || this.auth.isAdmin());
  readonly header = signal<BoxHeader | null>(null);
  readonly rows = signal<BoxRecordRow[]>([]);
  readonly people = signal<Person[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly saving = signal<'start' | 'complete' | null>(null);
  readonly revoking = signal<number | null>(null);
  readonly dpiFile = signal<FileAlert | null>(null);
  readonly n = formatNumber;
  readonly dt = formatDateTime;
  readonly isTiff = isTiff;
  readonly blockedLabel = blockedFormatLabel;
  readonly format = (value: string | null) => normalizedFormat(value) || 'Formato no detectado';

  readonly recordsLoaded = computed(() => this.rows().length > 0 && this.rows().every(row => !row.loading));
  readonly blockingFiles = computed<FileAlert[]>(() => this.rows().flatMap(row =>
    (row.validation?.files ?? []).filter(file => file.hasInvalidFormat).map(file => ({ recordId: row.id, file }))));
  readonly lowDpiFiles = computed<FileAlert[]>(() => this.rows().flatMap(row =>
    (row.validation?.files ?? []).filter(file => file.hasLowDpi).map(file => ({ recordId: row.id, file }))));
  readonly pendingDpi = computed(() => this.lowDpiFiles().filter(alert => !alert.file.hasApprovedDpiOverride).length);
  readonly totals = computed(() => {
    const files = this.rows().flatMap(row => row.validation?.files ?? []);
    const header = this.header();
    return {
      files: files.length || header?.fileCount || 0,
      pages: files.length ? files.reduce((sum, file) => sum + (file.pages ?? 0), 0) : header?.totalPages ?? 0,
    };
  });

  readonly startBlocker = computed(() => {
    const header = this.header();
    if (!header) return 'Cargando la caja…';
    if (this.readMode()) return 'Modo lectura: solo el usuario de calidad asignado puede iniciar el procesamiento.';
    if (header.state === 'completed') return 'La caja ya está finalizada.';
    if (header.state === 'in-progress') return 'El procesamiento ya está iniciado.';
    if (!this.recordsLoaded()) return 'Espera a que terminen de cargar las validaciones.';
    if (this.blockingFiles().length) return `Hay ${this.blockingFiles().length} expediente(s) TIFF o no PDF que bloquean la caja.`;
    return '';
  });

  readonly closeBlocker = computed(() => {
    const header = this.header();
    if (!header) return 'Cargando la caja…';
    if (this.readMode()) return 'Modo lectura: solo el usuario de calidad asignado puede finalizar la caja.';
    if (header.state === 'completed') return 'La caja ya está finalizada.';
    if (header.state !== 'in-progress') return 'Primero inicia el procesamiento.';
    if (!this.recordsLoaded()) return 'Espera a que terminen de cargar las validaciones.';
    if (this.blockingFiles().length) return `Hay ${this.blockingFiles().length} expediente(s) TIFF o no PDF que bloquean el cierre.`;
    if (this.pendingDpi()) return `${this.pendingDpi()} expediente(s) con DPI bajo necesitan una excepción del coordinador.`;
    if (header.canClose === false) return 'La caja no cumple las validaciones para finalizar.';
    return '';
  });

  readonly timeline = computed<TimelineStep[]>(() => {
    const header = this.header();
    const tracks = this.rows().map(row => row.validation?.tracking).filter((track): track is QualityRecordTracking => !!track);
    const earliest = (key: 'openedAt' | 'startedAt', user: 'openedByUsername' | 'startedByUsername') => {
      const sorted = tracks.filter(track => track[key]).sort((a, b) => a[key]!.localeCompare(b[key]!));
      return sorted[0]?.[user] ?? null;
    };
    const lastCompleted = tracks.filter(track => track.completedAt).sort((a, b) => b.completedAt!.localeCompare(a.completedAt!))[0];
    return [
      { label: 'Asignada', at: header?.assignedAt ?? null, user: this.assignees() || null },
      { label: 'Abierta', at: header?.firstOpenedAt ?? null, user: earliest('openedAt', 'openedByUsername') },
      { label: 'Inicio procesamiento', at: header?.processingStartedAt ?? null, user: earliest('startedAt', 'startedByUsername') },
      { label: 'Finalizada', at: header?.completedAt ?? null, user: lastCompleted?.completedByUsername ?? null },
    ];
  });

  readonly assignees = computed(() => {
    const header = this.header();
    if (!header) return '';
    if (!this.readMode()) return this.auth.user()?.username ?? '';
    const ids = header.assignedUserIds.length ? header.assignedUserIds
      : [...new Set(this.rows().map(row => row.record?.assignedUserId).filter((id): id is number => id !== null && id !== undefined))];
    return ids.map(id => this.people().find(person => person.id === id)?.username ?? `Cuenta ${id}`).join(', ');
  });

  ngOnInit(): void {
    if (this.readMode()) {
      this.api.visiblePeople().pipe(catchError(() => of([])), takeUntilDestroyed(this.destroyRef)).subscribe(people => this.people.set(people));
    }
    this.destroyRef.onDestroy(() => this.detailRequest?.unsubscribe());
    this.load(true);
  }

  load(registerOpen = false): void {
    if (!this.boxCode) { this.loading.set(false); this.error.set('El enlace no incluye un código de caja.'); return; }
    this.detailRequest?.unsubscribe();
    this.loading.set(true);
    this.error.set('');
    const source = this.readMode() ? this.coordinatorBox() : this.qualityBox(registerOpen);
    this.detailRequest = source.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: ({ header, ids }) => {
        this.header.set(header);
        this.loading.set(false);
        this.loadRecords(ids);
      },
      error: error => { this.loading.set(false); this.error.set(errorText(error, 'No fue posible cargar la caja.')); },
    });
  }

  /** Quality user: register the opening (idempotent) and read the assigned box. */
  private qualityBox(registerOpen: boolean): Observable<{ header: BoxHeader; ids: string[] }> {
    const open = registerOpen ? this.api.qualityBoxOpen(this.boxCode).pipe(catchError(error => {
      this.toast.warning('No se registró la apertura de la caja', errorText(error, ''));
      return of(null);
    })) : of(null);
    return open.pipe(
      switchMap(() => this.api.qualityBox(this.boxCode)),
      map(box => ({
        ids: box.recordIds,
        header: {
          boxCode: box.boxCode, state: box.state, recordCount: box.recordCount, fileCount: box.fileCount, totalPages: box.totalPages,
          assignedAt: box.assignedAt, firstOpenedAt: box.firstOpenedAt, processingStartedAt: box.processingStartedAt,
          completedAt: box.completedAt, canClose: box.canClose, assignedUserIds: [],
        },
      })),
    );
  }

  /** Coordinator / admin read mode: box summary from the coordinator queue and record IDs from the inventory. */
  private coordinatorBox(): Observable<{ header: BoxHeader; ids: string[] }> {
    const pageSize = 50;
    const ids$ = this.api.productionInventoryFiles(this.boxCode, { page: 1, pageSize }).pipe(
      expand(page => page.page * page.pageSize < page.total
        ? this.api.productionInventoryFiles(this.boxCode, { page: page.page + 1, pageSize }) : EMPTY),
      reduce((all, page) => [...all, ...page.items.map(item => item.id)], [] as string[]),
    );
    const summary$ = this.api.coordinatorBoxes({ queue: 'by-user', query: this.boxCode }).pipe(
      map(boxes => boxes.find(box => box.boxCode.localeCompare(this.boxCode, undefined, { sensitivity: 'base' }) === 0) ?? null),
      catchError(() => of(null)),
    );
    return forkJoin({ ids: ids$, summary: summary$ }).pipe(map(({ ids, summary }) => {
      if (!ids.length && !summary) throw { error: { error: 'La caja no existe o no está disponible en el producto activo.' } };
      const state: BoxState = summary ? (summary.state === 'pending' && summary.firstOpenedAt ? 'open' : summary.state) : 'pending';
      return {
        ids,
        header: {
          boxCode: summary?.boxCode ?? this.boxCode, state, recordCount: summary?.recordCount ?? ids.length,
          fileCount: null, totalPages: null, assignedAt: summary?.assignedAt ?? null, firstOpenedAt: summary?.firstOpenedAt ?? null,
          processingStartedAt: summary?.processingStartedAt ?? null, completedAt: summary?.completedAt ?? null,
          canClose: null, assignedUserIds: summary?.assignedUserIds ?? [],
        },
      };
    }));
  }

  private loadRecords(ids: string[]): void {
    const existing = new Map(this.rows().map(row => [row.id, row]));
    this.rows.set(ids.map(id => existing.get(id) ?? { id, record: null, validation: null, pages: null, loading: true, predictionsLoading: true, error: '' }));
    const patch = (id: string, change: Partial<BoxRecordRow>) =>
      this.rows.update(rows => rows.map(row => row.id === id ? { ...row, ...change } : row));
    from(ids).pipe(
      mergeMap(id => forkJoin({
        lookup: this.api.record(id).pipe(catchError(() => of(null))),
        validation: this.api.qualityValidation(id).pipe(catchError(error => of({ failed: errorText(error, 'No se pudo validar el expediente.') }))),
      }).pipe(map(result => ({ id, ...result }))), 4),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(({ id, lookup, validation }) => {
      const failed = 'failed' in validation ? validation.failed : '';
      patch(id, { record: lookup?.record ?? null, validation: failed ? null : validation as BoxRecordRow['validation'], loading: false, error: failed });
    });
    from(ids).pipe(
      mergeMap(id => this.api.productionInventoryPages(id, false).pipe(
        map(pages => ({ id, pages })), catchError(() => of({ id, pages: null }))), 3),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(({ id, pages }) => patch(id, { pages, predictionsLoading: false }));
  }

  async review(action: 'start' | 'complete'): Promise<void> {
    if (this.saving() || (action === 'start' ? this.startBlocker() : this.closeBlocker())) return;
    if (action === 'complete') {
      const accepted = await this.toast.confirm({
        title: 'Finalizar caja',
        message: `Se registrará el cierre de la caja ${this.boxCode} con ${this.n(this.rows().length)} expedientes. Después no podrás modificar su procesamiento.`,
        confirmLabel: 'Finalizar caja',
      });
      if (!accepted) return;
    }
    this.saving.set(action);
    this.api.qualityBoxReview(this.boxCode, action).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.saving.set(null);
        this.toast.success(action === 'start' ? 'Procesamiento iniciado' : 'Caja finalizada', `Caja ${this.boxCode}`);
        this.load();
      },
      error: error => {
        this.saving.set(null);
        this.toast.error(action === 'start' ? 'No se pudo iniciar el procesamiento' : 'No se pudo finalizar la caja', errorText(error, 'Intenta de nuevo.'));
      },
    });
  }

  async revoke(alert: FileAlert): Promise<void> {
    if (this.revoking() !== null) return;
    const accepted = await this.toast.confirm({
      title: 'Revocar excepción de DPI',
      message: `${alert.file.fileName} volverá a bloquear el cierre mientras esté por debajo del mínimo.`,
      confirmLabel: 'Revocar', tone: 'danger',
    });
    if (!accepted) return;
    this.revoking.set(alert.file.fileId);
    this.api.revokeDpiOverride(alert.file.fileId, alert.recordId).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => { this.revoking.set(null); this.toast.success('Excepción de DPI revocada', alert.file.fileName); this.refreshRecord(alert.recordId); },
      error: error => { this.revoking.set(null); this.toast.error('No se pudo revocar la excepción', errorText(error, 'Intenta de nuevo.')); },
    });
  }

  refreshRecord(recordId: string): void {
    this.api.qualityValidation(recordId).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: validation => this.rows.update(rows => rows.map(row => row.id === recordId ? { ...row, validation } : row)),
    });
  }

  dpi(file: QualityFileValidation): string {
    if (file.dpiX === null && file.dpiY === null) return 'No detectado';
    return `${file.dpiX === null ? '—' : this.n(Math.round(file.dpiX))} × ${file.dpiY === null ? '—' : this.n(Math.round(file.dpiY))}`;
  }

  /** Closes the tab when it was opened from the list; otherwise navigates back to the user's home. */
  close(): void {
    const home = this.readMode() ? '/produccion' : '/mi-trabajo';
    try { window.close(); } catch { /* Not script-closable. */ }
    setTimeout(() => { if (!window.closed) void this.router.navigateByUrl(home); }, 150);
  }
}
