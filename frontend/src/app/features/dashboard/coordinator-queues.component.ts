import { Component, DestroyRef, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { catchError, of, Subscription } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { CoordinatorAnalystLoad, CoordinatorBoxSummary, Person, ProductionDashboardOverview } from '../../core/models';
import { EmptyStateComponent } from '../../shared/empty-state.component';
import { errorText, formatDateTime, formatNumber, percent } from '../../shared/format';
import { SkeletonComponent } from '../../shared/skeleton.component';
import { StatusBadgeComponent } from '../../shared/status-badge.component';

export type CoordinatorQueue = 'leader' | 'mine' | 'by-user';

export interface CoordinatorQueueFilters {
  query?: string;
  from?: string;
  to?: string;
  leaderUserId?: number;
  assignedUserId?: number;
}

/** Coordinator box queues ("Mis cajas como líder", "Cajas a mi nombre", "Asignadas por usuario") with analyst load. */
@Component({
  selector: 'app-coordinator-queues',
  standalone: true,
  imports: [EmptyStateComponent, SkeletonComponent, StatusBadgeComponent],
  templateUrl: './coordinator-queues.component.html',
})
export class CoordinatorQueuesComponent {
  private readonly api = inject(ApiService);
  private readonly destroyRef = inject(DestroyRef);
  private boxesRequest?: Subscription;
  private analystsRequest?: Subscription;
  readonly filters = input<CoordinatorQueueFilters>({});
  readonly people = input<Person[]>([]);
  readonly overview = input<ProductionDashboardOverview | null>(null);
  readonly refresh = input(0);
  readonly viewFiles = output<string>();
  readonly openExcel = output<void>();
  readonly queue = signal<CoordinatorQueue>('by-user');
  readonly selectedAnalyst = signal<number | null>(null);
  readonly boxes = signal<CoordinatorBoxSummary[] | null>(null);
  readonly analysts = signal<CoordinatorAnalystLoad[] | null>(null);
  readonly analystsFromOverview = signal(false);
  readonly loading = signal(false);
  readonly analystsLoading = signal(false);
  readonly error = signal('');
  readonly n = formatNumber;
  readonly dt = formatDateTime;
  readonly pct = percent;
  readonly tabs: { id: CoordinatorQueue; label: string; hint: string }[] = [
    { id: 'leader', label: 'Mis cajas como líder', hint: 'Cajas cuyo líder del inventario está vinculado a tu cuenta.' },
    { id: 'mine', label: 'Cajas a mi nombre', hint: 'Cajas con expedientes asignados directamente a ti.' },
    { id: 'by-user', label: 'Asignadas por usuario', hint: 'Carga y avance de cada usuario de calidad.' },
  ];
  readonly activeHint = computed(() => this.tabs.find(tab => tab.id === this.queue())?.hint ?? '');
  readonly selectedAnalystName = computed(() => {
    const id = this.selectedAnalyst();
    return id === null ? '' : this.analysts()?.find(row => row.userId === id)?.userName ?? this.name(id);
  });

  constructor() {
    effect(() => {
      this.filters();
      this.refresh();
      untracked(() => this.reload());
    });
    this.destroyRef.onDestroy(() => { this.boxesRequest?.unsubscribe(); this.analystsRequest?.unsubscribe(); });
  }

  select(queue: CoordinatorQueue): void {
    if (this.queue() === queue) return;
    this.queue.set(queue);
    this.selectedAnalyst.set(null);
    this.reload();
  }

  onTabKey(event: KeyboardEvent, index: number): void {
    if (!['ArrowRight', 'ArrowLeft', 'Home', 'End'].includes(event.key)) return;
    event.preventDefault();
    const last = this.tabs.length - 1;
    const next = event.key === 'Home' ? 0 : event.key === 'End' ? last
      : event.key === 'ArrowRight' ? (index === last ? 0 : index + 1) : (index === 0 ? last : index - 1);
    this.select(this.tabs[next].id);
    (event.currentTarget as HTMLElement).parentElement?.querySelectorAll<HTMLElement>('[role="tab"]')[next]?.focus();
  }

  chooseAnalyst(userId: number | null): void {
    this.selectedAnalyst.set(this.selectedAnalyst() === userId ? null : userId);
    this.loadBoxes();
  }

  reload(): void {
    this.loadBoxes();
    if (this.queue() === 'by-user') this.loadAnalysts();
  }

  loadBoxes(): void {
    const filters = this.filters();
    const queue = this.queue();
    this.boxesRequest?.unsubscribe();
    this.loading.set(true);
    this.error.set('');
    this.boxesRequest = this.api.coordinatorBoxes({
      queue,
      assignedUserId: queue === 'by-user' ? (this.selectedAnalyst() ?? filters.assignedUserId) : undefined,
      query: filters.query, from: filters.from, to: filters.to,
    }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: rows => { this.boxes.set(rows); this.loading.set(false); },
      error: error => { this.boxes.set([]); this.loading.set(false); this.error.set(errorText(error, 'No fue posible consultar las cajas.')); },
    });
  }

  private loadAnalysts(): void {
    const filters = this.filters();
    this.analystsRequest?.unsubscribe();
    this.analystsLoading.set(true);
    this.analystsRequest = this.api.coordinatorAnalysts({ leaderUserId: filters.leaderUserId, from: filters.from, to: filters.to })
      .pipe(catchError(() => of(null)), takeUntilDestroyed(this.destroyRef))
      .subscribe(rows => {
        this.analystsLoading.set(false);
        if (rows) {
          this.analystsFromOverview.set(false);
          this.analysts.set([...rows].sort((a, b) => b.assignedFiles - a.assignedFiles || a.userName.localeCompare(b.userName)));
          return;
        }
        // The analysts endpoint is not available yet: derive load from the production overview.
        this.analystsFromOverview.set(true);
        this.analysts.set((this.overview()?.people ?? []).map(person => ({
          userId: person.userId, userName: person.person, assignedBoxes: 0, finishedBoxes: 0,
          assignedFiles: person.assignedFiles, processedFiles: person.attendedFiles,
          assignedPages: null, processedPages: null,
        })));
      });
  }

  name(id: number): string { return this.people().find(person => person.id === id)?.username ?? `ID ${id}`; }
  names(ids: number[]): string { return ids.map(id => this.name(id)).join(', '); }
  boxState(box: CoordinatorBoxSummary): string { return box.state === 'pending' && box.firstOpenedAt ? 'open' : box.state; }
  boxUrl(box: string): string { return `/calidad/cajas/${encodeURIComponent(box)}`; }
  openBox(box: string): void { window.open(this.boxUrl(box), '_blank', 'noopener'); }
}
