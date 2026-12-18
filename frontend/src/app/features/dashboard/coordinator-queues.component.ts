import { Location } from '@angular/common';
import { NgTemplateOutlet } from '@angular/common';
import { Component, DestroyRef, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { catchError, of, Subscription } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { CoordinatorAnalystLoad, CoordinatorBoxSummary, Person, ProductionDashboardOverview } from '../../core/models';
import { EmptyStateComponent } from '../../shared/empty-state.component';
import { errorText, formatDateTime, formatNumber, percent } from '../../shared/format';
import { SkeletonComponent } from '../../shared/skeleton.component';
import { StatusBadgeComponent } from '../../shared/status-badge.component';

export type CoordinatorQueue = 'assigned' | 'by-user';

export interface CoordinatorQueueFilters {
  query?: string;
  from?: string;
  to?: string;
  assignedUserId?: number;
}

/** Coordinator box queues ("Cajas asignadas a mí", "Asignadas por usuario") with analyst load. */
@Component({
  selector: 'app-coordinator-queues',
  standalone: true,
  imports: [NgTemplateOutlet, EmptyStateComponent, SkeletonComponent, StatusBadgeComponent],
  templateUrl: './coordinator-queues.component.html',
  styleUrl: './coordinator-queues.component.scss',
})
export class CoordinatorQueuesComponent {
  private readonly location = inject(Location);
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
  readonly expanded = signal<ReadonlySet<number>>(new Set());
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
    { id: 'assigned', label: 'Cajas asignadas a mí', hint: 'Cajas que el administrador te asignó como líder operativo.' },
    { id: 'by-user', label: 'Asignadas por usuario', hint: 'Carga y avance de cada digitalizador.' },
  ];
  readonly activeHint = computed(() => this.tabs.find(tab => tab.id === this.queue())?.hint ?? '');
  /** Boxes grouped by each assigned user (a box with several assignees appears under each one). */
  readonly boxesByUser = computed(() => {
    const map = new Map<number, CoordinatorBoxSummary[]>();
    for (const box of this.boxes() ?? []) {
      for (const id of box.assignedUserIds) map.set(id, [...(map.get(id) ?? []), box]);
    }
    return map;
  });
  /** Users that currently hold boxes, with their load totals. */
  readonly userRows = computed(() => {
    const byUser = this.boxesByUser();
    const only = this.filters().assignedUserId;
    // El avance del encabezado sale de las mismas cajas de la tabla: expedientes completados / expedientes de sus cajas.
    const rows = (this.analysts() ?? []).filter(row => byUser.has(row.userId) || row.assignedBoxes > 0).map(row => {
      const list = byUser.get(row.userId);
      if (!list?.length) return row;
      return { ...row, assignedFiles: list.reduce((sum, box) => sum + box.recordCount, 0),
        processedFiles: list.reduce((sum, box) => sum + box.completedRecords, 0) };
    });
    const known = new Set(rows.map(row => row.userId));
    for (const [userId, list] of byUser) {
      if (known.has(userId)) continue;
      rows.push({ userId, userName: this.name(userId), assignedBoxes: list.length, finishedBoxes: list.filter(box => box.state === 'completed').length,
        assignedFiles: 0, processedFiles: 0, assignedPages: null, processedPages: null });
    }
    return rows.filter(row => only === undefined || row.userId === only);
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
    this.expanded.set(new Set());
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

  toggle(userId: number): void {
    const next = new Set(this.expanded());
    if (!next.delete(userId)) next.add(userId);
    this.expanded.set(next);
  }

  userBoxes(userId: number): CoordinatorBoxSummary[] { return this.boxesByUser().get(userId) ?? []; }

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
      assignedUserId: queue === 'by-user' ? filters.assignedUserId : undefined,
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
    this.analystsRequest = this.api.coordinatorAnalysts({ from: filters.from, to: filters.to })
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

  name(id: number): string { return this.people().find(person => person.id === id)?.displayName || this.people().find(person => person.id === id)?.username || `ID ${id}`; }
  names(ids: number[]): string { return ids.map(id => this.name(id)).join(', '); }
  boxState(box: CoordinatorBoxSummary): string { return box.state === 'pending' && box.firstOpenedAt ? 'open' : box.state; }
  boxUrl(box: string): string { return this.location.prepareExternalUrl(`/calidad/cajas/${encodeURIComponent(box)}`); }
  openBox(box: string): void { window.open(this.boxUrl(box), '_blank', 'noopener'); }
}
