import { Location } from '@angular/common';
import { Component, computed, input, output, signal, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { QualityBoxSummary } from '../../core/models';
import { BoxExcelButtonComponent } from '../../shared/box-excel-button.component';
import { EmptyStateComponent } from '../../shared/empty-state.component';
import { formatDateTime, formatNumber } from '../../shared/format';
import { SkeletonComponent } from '../../shared/skeleton.component';
import { StatusBadgeComponent } from '../../shared/status-badge.component';

export interface QualityBoxFilters { query: string; state: 'all' | QualityBoxSummary['state']; }
type AlertFilter = 'all' | 'tiff' | 'dpi' | 'any' | 'none';

/** Assigned quality boxes with header filters; each row opens the box detail in a new tab. */
@Component({
  selector: 'app-quality-box-list',
  standalone: true,
  imports: [BoxExcelButtonComponent, FormsModule, EmptyStateComponent, SkeletonComponent, StatusBadgeComponent],
  templateUrl: './quality-box-list.component.html',
})
export class QualityBoxListComponent {
  private readonly location = inject(Location);
  private debounce?: ReturnType<typeof setTimeout>;
  readonly boxes = input<QualityBoxSummary[] | null>(null);
  readonly loading = input(false);
  readonly error = input('');
  readonly filtersChange = output<QualityBoxFilters>();
  readonly retry = output<void>();
  readonly alert = signal<AlertFilter>('all');
  readonly n = formatNumber;
  readonly dt = formatDateTime;
  query = '';
  state: QualityBoxFilters['state'] = 'all';
  readonly visible = computed(() => (this.boxes() ?? []).filter(box => {
    const lowDpi = box.lowDpiCount - box.approvedDpiOverridesCount > 0;
    switch (this.alert()) {
      case 'tiff': return box.hasInvalidFormat;
      case 'dpi': return lowDpi;
      case 'any': return box.hasInvalidFormat || lowDpi;
      case 'none': return !box.hasInvalidFormat && !lowDpi;
      default: return true;
    }
  }));
  readonly alertCounts = computed(() => {
    const list = this.boxes() ?? [];
    return {
      tiff: list.filter(box => box.hasInvalidFormat).length,
      dpi: list.filter(box => box.lowDpiCount - box.approvedDpiOverridesCount > 0).length,
    };
  });

  search(debounced = true): void {
    clearTimeout(this.debounce);
    const emit = () => this.filtersChange.emit({ query: this.query.trim(), state: this.state });
    if (debounced) this.debounce = setTimeout(emit, 350); else emit();
  }

  clear(): void {
    this.query = '';
    this.state = 'all';
    this.alert.set('all');
    this.search(false);
  }

  hasFilters(): boolean { return !!this.query.trim() || this.state !== 'all' || this.alert() !== 'all'; }
  pendingDpi(box: QualityBoxSummary): number { return Math.max(0, box.lowDpiCount - box.approvedDpiOverridesCount); }
  boxUrl(box: string): string { return this.location.prepareExternalUrl(`/calidad/cajas/${encodeURIComponent(box)}`); }

  open(box: QualityBoxSummary, event?: Event): void {
    event?.preventDefault();
    window.open(this.boxUrl(box.boxCode), '_blank', 'noopener');
  }

  onRowKey(event: KeyboardEvent, box: QualityBoxSummary): void {
    if (event.key === 'Enter' || event.key === ' ') this.open(box, event);
  }
}
