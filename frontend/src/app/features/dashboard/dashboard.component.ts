import { CommonModule } from '@angular/common';
import { Component, EventEmitter, Input, OnChanges, OnInit, Output, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { DashboardMetrics, Person } from '../../core/models';

@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './dashboard.component.html',
  styleUrl: './dashboard.component.scss',
})
export class DashboardComponent implements OnInit, OnChanges {
  @Input() refreshKey = 0;
  @Output() loaded = new EventEmitter<void>();
  private readonly api = inject(ApiService);
  private readonly auth = inject(AuthService);
  readonly metrics = signal<DashboardMetrics | null>(null);
  readonly people = signal<Person[]>([]);
  readonly error = signal('');
  readonly loading = signal(false);
  readonly user = this.auth.user;
  selectedUserId = '';
  from = '';
  to = '';

  ngOnInit(): void {
    if (this.canFilterPeople()) this.api.visiblePeople().subscribe({ next: people => this.people.set(people) });
    this.load();
  }

  ngOnChanges(): void {
    if (this.refreshKey > 0) this.load();
  }

  canFilterPeople(): boolean {
    const role = this.auth.user()?.role.toLowerCase();
    return this.auth.user()?.isAdmin === true || role === 'admin' || role === 'encargado' || role === 'manager';
  }

  submitFilters(): void { this.load(); }

  load(): void {
    this.loading.set(true);
    this.error.set('');
    const userId = this.selectedUserId ? Number(this.selectedUserId) : undefined;
    this.api.dashboard({ userId, from: this.from || undefined, to: this.to || undefined }).subscribe({
      next: data => { this.metrics.set(data); this.loading.set(false); this.loaded.emit(); },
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
}
