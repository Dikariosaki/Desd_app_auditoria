import { Location } from '@angular/common';
import { Component, DestroyRef, computed, inject, OnInit, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { finalize, Subscription } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { QualityBoxSummary, QualityWorkPage } from '../../core/models';
import { EmptyStateComponent } from '../../shared/empty-state.component';
import { errorText, formatDateTime, formatDuration, formatNumber, isoDate } from '../../shared/format';
import { SkeletonComponent } from '../../shared/skeleton.component';
import { StatusBadgeComponent } from '../../shared/status-badge.component';
import { QualityBoxFilters, QualityBoxListComponent } from './quality-box-list.component';

type Preset = 'today' | 'week' | 'month' | '';

/** "Mi trabajo": date range with presets, 5 KPIs, the assigned box list and the traceability of worked boxes. */
@Component({
  selector: 'app-quality-work',
  standalone: true,
  imports: [FormsModule, EmptyStateComponent, SkeletonComponent, StatusBadgeComponent, QualityBoxListComponent],
  templateUrl: './quality-work.component.html',
})
export class QualityWorkComponent implements OnInit {
  private readonly location = inject(Location);
  private readonly api = inject(ApiService);
  private readonly destroyRef = inject(DestroyRef);
  private metricsRequest?: Subscription;
  private boxesRequest?: Subscription;
  readonly company = inject(AuthService).empresa;
  readonly metrics = signal<QualityWorkPage | null>(null);
  readonly boxes = signal<QualityBoxSummary[] | null>(null);
  readonly metricsLoading = signal(false);
  readonly boxesLoading = signal(false);
  readonly metricsError = signal('');
  readonly boxesError = signal('');
  readonly preset = signal<Preset>('');
  readonly boxFilters = signal<QualityBoxFilters>({ query: '', state: 'all' });
  readonly worked = computed(() => (this.boxes() ?? [])
    .filter(box => box.firstOpenedAt || box.processingStartedAt || box.completedAt)
    .sort((a, b) => (b.completedAt ?? b.processingStartedAt ?? b.firstOpenedAt ?? '').localeCompare(a.completedAt ?? a.processingStartedAt ?? a.firstOpenedAt ?? '')));
  readonly n = formatNumber;
  readonly dt = formatDateTime;
  readonly duration = formatDuration;
  from = '';
  to = '';

  ngOnInit(): void {
    this.destroyRef.onDestroy(() => { this.metricsRequest?.unsubscribe(); this.boxesRequest?.unsubscribe(); });
    this.reload();
  }

  applyPreset(preset: Preset): void {
    const today = new Date();
    const start = new Date(today);
    if (preset === 'week') start.setDate(today.getDate() - ((today.getDay() + 6) % 7));
    if (preset === 'month') start.setDate(1);
    if (this.preset() === preset || !preset) {
      this.preset.set('');
      this.from = this.to = '';
    } else {
      this.preset.set(preset);
      this.from = isoDate(start);
      this.to = isoDate(today);
    }
    this.reload();
  }

  onDateChange(): void {
    this.preset.set('');
    if (this.from && this.to && this.from > this.to) return;
    this.reload();
  }

  clearDates(): void {
    this.from = this.to = '';
    this.preset.set('');
    this.reload();
  }

  reload(): void {
    this.loadMetrics();
    this.loadBoxes();
  }

  onBoxFilters(filters: QualityBoxFilters): void {
    this.boxFilters.set(filters);
    this.loadBoxes();
  }

  loadMetrics(): void {
    this.metricsRequest?.unsubscribe();
    this.metricsLoading.set(true);
    this.metricsError.set('');
    this.metricsRequest = this.api.qualityWork({ state: 'all', page: 1, from: this.from || undefined, to: this.to || undefined })
      .pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.metricsLoading.set(false)))
      .subscribe({
        next: data => this.metrics.set(data),
        error: error => this.metricsError.set(errorText(error, 'No fue posible cargar tus indicadores.')),
      });
  }

  loadBoxes(): void {
    const filters = this.boxFilters();
    this.boxesRequest?.unsubscribe();
    this.boxesLoading.set(true);
    this.boxesError.set('');
    this.boxesRequest = this.api.qualityBoxes(filters.query.trim(), filters.state, this.from, this.to)
      .pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.boxesLoading.set(false)))
      .subscribe({
        next: boxes => this.boxes.set(boxes),
        error: error => { this.boxes.set([]); this.boxesError.set(errorText(error, 'No fue posible cargar tus cajas.')); },
      });
  }

  rangeLabel(): string {
    if (!this.from && !this.to) return 'Todo el periodo';
    const label = { today: 'Hoy', week: 'Esta semana', month: 'Este mes', '': '' }[this.preset()];
    return label || `${this.from || '…'} → ${this.to || '…'}`;
  }

  boxUrl(box: string): string { return this.location.prepareExternalUrl(`/calidad/cajas/${encodeURIComponent(box)}`); }
}
