import { CommonModule } from '@angular/common';
import { Component, DestroyRef, EventEmitter, OnInit, Output, inject, signal } from '@angular/core';
import { Subscription } from 'rxjs';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { AuditResultFile, AuditResultPage, AuditResultsDashboard, DashboardMetrics, DashboardStatus, Person } from '../../core/models';

@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './dashboard.component.html',
  styleUrl: './dashboard.component.scss',
})
export class DashboardComponent implements OnInit {
  @Output() loaded = new EventEmitter<void>();
  private readonly api = inject(ApiService);
  private readonly auth = inject(AuthService);
  readonly cards: { status: DashboardStatus; label: string; count: keyof Pick<DashboardMetrics,
    'total' | 'completed' | 'inProgress' | 'pending' | 'loads'> }[] = [
    { status: 'all', label: 'Total de registros', count: 'total' },
    { status: 'completed', label: 'IDs atendidos', count: 'completed' },
    { status: 'in-progress', label: 'Pendientes en curso', count: 'inProgress' },
    { status: 'pending', label: 'Pendientes totales', count: 'pending' },
    { status: 'loads', label: 'Cargas realizadas', count: 'loads' },
  ];
  readonly activeCard = signal<DashboardStatus | null>(null);
  private page = 1;
  private metricsRequest?: Subscription;
  readonly metrics = signal<DashboardMetrics | null>(null);
  readonly auditResults = signal<AuditResultsDashboard | null>(null);
  readonly resultsError = signal('');
  readonly resultsLoading = signal(false);
  readonly expandedResultId = signal<number | null>(null);
  readonly expandedFileId = signal<number | null>(null);
  readonly resultFiles = signal<AuditResultFile[]>([]);
  readonly resultPages = signal<AuditResultPage[]>([]);
  readonly detailLoading = signal(false);
  readonly detailError = signal('');
  readonly people = signal<Person[]>([]);
  readonly error = signal('');
  readonly loading = signal(false);
  readonly appliedFilterCount = signal(0);
  readonly user = this.auth.user;
  private appliedFilters: { userId?: number; from?: string; to?: string } = {};
  private appliedResultUser?: number;
  selectedUserId = '';
  resultsSelectedUserId = '';
  from = '';
  to = '';

  constructor() {
    const timer = setInterval(() => {
      if (!this.loading() && !this.resultsLoading()) this.load(true);
    }, 60_000);
    inject(DestroyRef).onDestroy(() => {
      clearInterval(timer);
      this.metricsRequest?.unsubscribe();
    });
  }

  ngOnInit(): void {
    if (this.canFilterPeople()) this.api.visiblePeople().subscribe({ next: people => this.people.set(people) });
    this.load();
  }

  loadAuditResults(preserveDetails = false): void {
    if (!preserveDetails) {
      this.expandedResultId.set(null); this.expandedFileId.set(null); this.resultFiles.set([]); this.resultPages.set([]);
    }
    this.resultsLoading.set(true);
    this.resultsError.set('');
    if (!preserveDetails) this.appliedResultUser = this.resultsSelectedUserId ? Number(this.resultsSelectedUserId) : undefined;
    this.api.auditResultsDashboard(this.appliedResultUser).subscribe({
      next: data => { this.auditResults.set(data); this.resultsLoading.set(false); },
      error: (error: HttpErrorResponse) => {
        this.resultsLoading.set(false);
        this.resultsError.set(error.error?.error ?? 'No fue posible cargar los resultados de auditoría.');
      },
    });
  }

  toggleResultFiles(resultId: number): void {
    if (this.expandedResultId() === resultId) { this.expandedResultId.set(null); this.expandedFileId.set(null); return; }
    this.expandedResultId.set(resultId); this.expandedFileId.set(null); this.resultPages.set([]); this.detailError.set(''); this.detailLoading.set(true);
    this.api.auditResultFiles(resultId).subscribe({ next: files => { this.resultFiles.set(files); this.detailLoading.set(false); }, error: error => { this.detailLoading.set(false); this.detailError.set(error.error?.error ?? 'No fue posible cargar los archivos.'); } });
  }

  toggleFilePages(resultId: number, fileId: number): void {
    if (this.expandedFileId() === fileId) { this.expandedFileId.set(null); return; }
    this.expandedFileId.set(fileId); this.detailError.set(''); this.detailLoading.set(true);
    this.api.auditResultPages(resultId, fileId).subscribe({ next: pages => { this.resultPages.set(pages); this.detailLoading.set(false); }, error: error => { this.detailLoading.set(false); this.detailError.set(error.error?.error ?? 'No fue posible cargar las páginas.'); } });
  }

  canFilterPeople(): boolean {
    const role = this.auth.user()?.role.toLowerCase();
    return this.auth.user()?.isAdmin === true || role === 'admin' || role === 'encargado' || role === 'manager';
  }

  submitFilters(): void { this.load(); }

  clearFilters(): void {
    this.selectedUserId = '';
    this.resultsSelectedUserId = '';
    this.activeCard.set(null);
    this.from = '';
    this.to = '';
    this.load();
  }

  load(background = false): void {
    if (!background) {
      this.page = 1;
      this.appliedFilters = { userId: this.selectedUserId ? Number(this.selectedUserId) : undefined,
        from: this.from || undefined, to: this.to || undefined };
    }
    this.loadAuditResults(background);
    this.loadMetrics();
  }

  filterByCard(status: DashboardStatus): void {
    this.activeCard.set(this.activeCard() === status ? null : status);
    this.changePage(1);
  }

  changePage(page: number): void {
    this.page = page;
    this.loadMetrics();
  }

  loadMetrics(): void {
    this.metricsRequest?.unsubscribe();
    this.loading.set(true);
    this.error.set('');
    const filterCount = Object.values(this.appliedFilters).filter(Boolean).length;
    const status = this.activeCard() ?? undefined;
    this.metricsRequest = this.api.dashboard({ ...this.appliedFilters, status, page: status ? this.page : undefined }).subscribe({
      next: data => {
        this.page = data.records?.page ?? 1;
        this.metrics.set(data);
        this.appliedFilterCount.set(filterCount);
        this.loading.set(false);
        this.loaded.emit();
      },
      error: (error: HttpErrorResponse) => {
        this.loading.set(false);
        this.error.set(error.error?.error ?? 'No fue posible cargar las métricas.');
      },
    });
  }

  barHeight(count: number): number {
    const max = Math.max(1, ...(this.metrics()?.timeline.map(item => item.completed) ?? []));
    return Math.max(4, (count / max) * 150);
  }

  barX(index: number): number {
    return 28 + index * 36;
  }

  chartWidth(): number { return Math.max(600, (this.metrics()?.timeline.length ?? 0) * 36 + 40); }

  formatDate(value: string): string {
    return new Intl.DateTimeFormat('es-CO', { dateStyle: 'medium', timeZone: 'UTC' }).format(new Date(`${value}T12:00:00Z`));
  }

  formatDateTime(value: string): string {
    const utcValue = /(?:Z|[+-]\d{2}:\d{2})$/i.test(value) ? value : `${value}Z`;
    return new Intl.DateTimeFormat('es-CO', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'America/Bogota' }).format(new Date(utcValue));
  }
}
