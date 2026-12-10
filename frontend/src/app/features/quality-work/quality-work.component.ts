import { Component, DestroyRef, ElementRef, inject, OnInit, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import { catchError, finalize, from, map, mergeMap, of, Subscription, toArray } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { AuditResultPage, ProductionInventoryFileDetail, ProductionFileMetadata, QualityBoxSummary, QualityRecordValidation, QualityWorkItem, QualityWorkPage, QualityWorkQuery, QualityWorkState, RecordLookup } from '../../core/models';

@Component({
  selector: 'app-quality-work',
  imports: [FormsModule],
  templateUrl: './quality-work.component.html',
  styleUrl: './quality-work.component.scss',
})
export class QualityWorkComponent implements OnInit {
  private readonly api = inject(ApiService);
  private readonly route = inject(ActivatedRoute);
  private readonly destroy = inject(DestroyRef);
  readonly company = inject(AuthService).empresa;
  private readonly numbers = new Intl.NumberFormat('es-CO');
  private readonly dates = new Intl.DateTimeFormat('es-CO', { dateStyle: 'medium', timeZone: 'UTC' });
  private readonly dateTimes = new Intl.DateTimeFormat('es-CO', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'America/Bogota' });
  private listRequest?: Subscription;
  private pageRequest?: Subscription;
  private detailTrigger?: HTMLElement;
  private readonly detailHeading = viewChild.required<ElementRef<HTMLElement>>('detailHeading');
  private applied: QualityWorkQuery = { state: 'all', page: 1 };
  readonly pageSize = 20;
  readonly results = signal<QualityWorkPage | null>(null);
  readonly boxes = signal<QualityBoxSummary[]>([]);
  readonly boxDetail = signal<string | null>(null);
  readonly page = signal(1);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly message = signal('');
  readonly selected = signal<QualityWorkItem | null>(null);
  readonly selectedIds = signal<ReadonlySet<string>>(new Set());
  readonly saving = signal(false);
  readonly detail = signal<ProductionInventoryFileDetail | null>(null);
  readonly recordInfo = signal<RecordLookup | null>(null);
  readonly fileMetadata = signal<ProductionFileMetadata | null>(null);
  readonly validation = signal<QualityRecordValidation | null>(null);
  readonly validationError = signal('');
  readonly detailLoading = signal(false);
  readonly detailError = signal('');
  readonly states: Record<QualityWorkState, string> = {
    pending: 'Pendiente', 'in-progress': 'En revisión', completed: 'Revisado',
  };
  search = '';
  collection = '';
  from = '';
  to = '';
  state: QualityWorkQuery['state'] = 'all';

  ngOnInit(): void {
    const boxCode = this.route.snapshot.paramMap.get('boxCode');
    if (!boxCode) { this.load(); return; }
    this.boxDetail.set(boxCode);
    this.search = boxCode;
    this.applied = { query: boxCode, state: 'all', page: 1 };
    this.api.qualityBox(boxCode).pipe(takeUntilDestroyed(this.destroy)).subscribe({
      next: summary => this.boxes.set([summary]),
      error: error => this.error.set(error.error?.error ?? 'No fue posible cargar el detalle de la caja.'),
    });
    this.api.qualityBoxOpen(boxCode).pipe(takeUntilDestroyed(this.destroy)).subscribe({
      next: () => this.load(),
      error: error => { this.error.set(error.error?.error ?? 'No fue posible abrir la caja.'); this.load(); },
    });
  }

  apply(): void {
    this.applied = {
      query: this.search.trim(), collection: this.collection.trim(), from: this.from, to: this.to,
      state: this.state, page: 1,
    };
    this.closeDetail();
    this.load();
  }

  clear(): void {
    this.search = this.collection = this.from = this.to = '';
    this.state = 'all';
    this.apply();
  }

  load(page = 1, keepMessage = false): void {
    this.listRequest?.unsubscribe();
    this.error.set('');
    if (!keepMessage) this.message.set('');
    this.loading.set(true);
    this.api.qualityBoxes(this.search.trim(), this.state, this.from, this.to).pipe(takeUntilDestroyed(this.destroy))
      .subscribe({ next: boxes => this.boxes.set(boxes), error: () => this.boxes.set([]) });
    this.selectedIds.set(new Set());
    this.listRequest = this.api.qualityWork({ ...this.applied, page })
      .pipe(takeUntilDestroyed(this.destroy), finalize(() => this.loading.set(false)))
      .subscribe({
        next: data => {
          const lastPage = Math.max(1, Math.ceil(data.total / this.pageSize));
          if (page > lastPage) {
            this.load(lastPage, keepMessage);
            return;
          }
          this.page.set(page);
          this.results.set(data);
          const boxCode = this.boxDetail();
          const first = boxCode ? data.items.find(item => item.box.localeCompare(boxCode, undefined, { sensitivity: 'base' }) === 0) : undefined;
          if (first && this.selected()?.id !== first.id) this.open(first, document.activeElement as HTMLElement);
        },
        error: error => this.error.set(error.error?.error ?? 'No fue posible cargar tus expedientes.'),
      });
  }

  openBox(box: QualityBoxSummary, trigger: HTMLElement): void {
    window.open(`/calidad/cajas/${encodeURIComponent(box.boxCode)}`, '_blank');
    trigger.blur();
  }

  reviewBox(action: 'start' | 'complete'): void {
    const boxCode = this.boxDetail();
    if (!boxCode || this.saving()) return;
    this.saving.set(true);
    this.api.qualityBoxReview(boxCode, action).pipe(takeUntilDestroyed(this.destroy), finalize(() => this.saving.set(false)))
      .subscribe({ next: () => { this.message.set('Caja actualizada.'); this.load(this.page(), true); },
        error: error => this.message.set(error.error?.error ?? 'No fue posible actualizar la caja.') });
  }

  open(item: QualityWorkItem, trigger: HTMLElement): void {
    this.detailTrigger = trigger;
    this.selected.set(item);
    this.detail.set(null);
    this.recordInfo.set(null);
    this.fileMetadata.set(null);
    this.validation.set(null);
    this.validationError.set('');
    this.api.openProductionRecord(item.id).pipe(takeUntilDestroyed(this.destroy)).subscribe({
      next: () => this.loadValidation(item.id),
      error: error => { if (this.selected()?.id === item.id) this.detailError.set(error.error?.error ?? 'No fue posible registrar la apertura.'); },
    });
    this.api.record(item.id).pipe(takeUntilDestroyed(this.destroy)).subscribe({
      next: info => { if (this.selected()?.id === item.id) this.recordInfo.set(info); },
    });
    this.api.productionFileMetadata(item.id).pipe(takeUntilDestroyed(this.destroy)).subscribe({
      next: metadata => { if (this.selected()?.id === item.id) this.fileMetadata.set(metadata); },
    });
    this.loadPages(1);
    this.detailHeading().nativeElement.focus();
  }

  closeDetail(): void {
    this.selected.set(null);
    this.detail.set(null);
    this.recordInfo.set(null);
    this.fileMetadata.set(null);
    this.validation.set(null);
    this.validationError.set('');
    this.detailError.set('');
    this.pageRequest?.unsubscribe();
  }

  closeFromDetail(): void {
    this.closeDetail();
    this.detailTrigger?.focus();
  }

  loadPages(page: number): void {
    const item = this.selected();
    if (!item) return;
    this.pageRequest?.unsubscribe();
    this.detailError.set('');
    this.detailLoading.set(true);
    this.pageRequest = this.api.productionInventoryPages(item.id, false, page)
      .pipe(takeUntilDestroyed(this.destroy), finalize(() => this.detailLoading.set(false)))
      .subscribe({
        next: data => this.detail.set(data),
        error: error => this.detailError.set(error.error?.error ?? 'No fue posible consultar las páginas.'),
      });
  }

  select(id: string, checked: boolean): void {
    const ids = new Set(this.selectedIds());
    if (checked) ids.add(id);
    else ids.delete(id);
    this.selectedIds.set(ids);
  }

  eligible(action: 'start' | 'complete'): string[] {
    const state = action === 'start' ? 'pending' : 'in-progress';
    return (this.results()?.items ?? []).filter(item => item.state === state && this.selectedIds().has(item.id))
      .map(item => item.id);
  }

  save(action: 'start' | 'complete', ids: string[]): void {
    if (this.saving() || !ids.length) return;
    this.saving.set(true);
    this.message.set('');
    from(ids).pipe(
      mergeMap(id => this.api.saveProductionReview(id, action).pipe(
        map(() => ({ id, error: '' })),
        catchError(error => of({ id, error: error.error?.error ?? 'No fue posible actualizar la revisión.' })),
      ), 3),
      toArray(), takeUntilDestroyed(this.destroy), finalize(() => this.saving.set(false)),
    ).subscribe(outcomes => {
      const succeeded = outcomes.filter(result => !result.error);
      const item = this.selected();
      if (item && succeeded.some(result => result.id === item.id)) {
        this.selected.set({ ...item, state: action === 'start' ? 'in-progress' : 'completed' });
        this.loadValidation(item.id);
      }
      const failed = outcomes.filter(result => result.error);
      const summary = succeeded.length ? `Expedientes actualizados: ${succeeded.length} de ${ids.length}.` : '';
      this.message.set([summary, failed[0]?.error].filter(Boolean).join(' '));
      this.load(this.page(), true);
    });
  }

  number(value: number): string { return this.numbers.format(value); }
  date(value: string | null): string { return value ? this.dates.format(new Date(value)) : 'Sin fecha'; }
  dateTime(value: string | null): string { return value ? this.dateTimes.format(new Date(value)) : 'Sin fecha'; }

  private loadValidation(id: string): void {
    this.validationError.set('');
    this.api.qualityValidation(id).pipe(takeUntilDestroyed(this.destroy)).subscribe({
      next: data => { if (this.selected()?.id === id) this.validation.set(data); },
      error: error => { if (this.selected()?.id === id) this.validationError.set(error.error?.error ?? 'No fue posible validar los archivos.'); },
    });
  }

  findings(prediction: AuditResultPage | null | undefined): string {
    if (!prediction) return '—';
    const details = [
      prediction.rotation && 'Rotación', prediction.inclination && 'Inclinación', prediction.crop && 'Corte',
      prediction.legibility && 'Legibilidad', prediction.blank && 'Página en blanco',
    ].filter(Boolean);
    return details.length ? details.join(', ') : 'Sin hallazgos registrados';
  }

  confidence(prediction: AuditResultPage | null | undefined): string {
    if (!prediction) return '—';
    const scores = [prediction.rotationConfidence, prediction.inclinationConfidence, prediction.cropConfidence,
      prediction.legibilityConfidence, prediction.blankConfidence].filter((score): score is number => score != null);
    return scores.length ? this.number(Math.round(Math.min(...scores) * 10) / 10) + ' %' : '—';
  }
}
