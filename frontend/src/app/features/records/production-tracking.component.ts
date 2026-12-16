import { ToastService } from '../../shared/toast.service';
import { Component, DestroyRef, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize, switchMap } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { ProductionHistory, ProductionHistoryEvent, ProductionRecord } from '../../core/models';

@Component({
  selector: 'app-production-tracking',
  standalone: true,
  template: `
    <details (toggle)="load($any($event.currentTarget).open)">
      <summary>{{ canReadHistory ? 'Historial del registro' : 'Revisión de calidad' }}</summary>
      <p role="status">{{ busy() ? 'Consultando…' : message() }}</p>
      <p role="alert">{{ error() }}</p>
      @if (history(); as timeline) {
        <ol>
          @for (event of timeline.events; track $index) {
            <li>
              <strong>{{ labels[event.kind] }}</strong> · {{ formatDate(event.at) }} · {{ name(event.actorId) }}
              @if (event.previousUserId !== null) { <div>Responsable anterior: {{ name(event.previousUserId) }}</div> }
              @if (event.assignedUserId !== null) { <div>Responsable asignado: {{ name(event.assignedUserId) }}</div> }
              @if (event.fileName) { <div>{{ event.fileName }} · Lote {{ event.importBatchId }}</div> }
              @if (event.observation) { <div>Observación: {{ event.observation }}</div> }
            </li>
          }
        </ol>
      }
      @if (record(); as entry) {
        @if (entry.workStartedAt) { <p>Inicio: {{ formatDate(entry.workStartedAt) }}</p> }
        @if (entry.workCompletedAt) { <p>Finalización: {{ formatDate(entry.workCompletedAt) }}</p> }
        @if (entry.assignedUserId === userId && !entry.workCompletedAt) {
          <button type="button" class="primary" [disabled]="busy()" (click)="save(entry.workStartedAt ? 'complete' : 'start')">
            {{ entry.workStartedAt ? 'Completar revisión' : 'Iniciar revisión' }}
          </button>
        }
      }
    </details>
  `,
})
export class ProductionTrackingComponent {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly auth = inject(AuthService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly dates = new Intl.DateTimeFormat('es-CO', {
    dateStyle: 'medium', timeStyle: 'short', timeZone: 'America/Bogota',
  });
  /** Expediente (caja + ID) del registro. */
  readonly recordKey = input.required<number>();
  readonly canReadHistory = this.auth.isAdmin();
  readonly userId = this.auth.user()?.id;
  readonly busy = signal(false);
  readonly error = signal('');
  readonly message = signal('');
  readonly history = signal<ProductionHistory | null>(null);
  readonly record = signal<ProductionRecord | null>(null);
  readonly labels: Record<ProductionHistoryEvent['kind'], string> = {
    'imported': 'Inventario importado',
    'historical-assignment': 'Asignación histórica',
    'assigned': 'Asignado',
    'reassigned': 'Reasignado',
    'review-started': 'Revisión iniciada',
    'review-completed': 'Revisión completada',
  };

  load(open: boolean): void {
    if (!open || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    const key = this.recordKey();
    if (this.canReadHistory) {
      this.api.productionHistory(key).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.busy.set(false)))
        .subscribe({ next: data => this.history.set(data), error: error => this.fail(error) });
    } else {
      this.api.record(key).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.busy.set(false)))
        .subscribe({ next: data => this.record.set(data), error: error => this.fail(error) });
    }
  }

  save(action: 'start' | 'complete'): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.message.set('');
    const key = this.recordKey();
    this.api.saveProductionReview(key, action).pipe(
      switchMap(() => this.api.record(key)), takeUntilDestroyed(this.destroyRef), finalize(() => this.busy.set(false)),
    ).subscribe({
      next: data => {
        this.record.set(data);
        this.toast.success(action === 'start' ? 'Revisión iniciada.' : 'Revisión completada.');
      },
      error: error => this.fail(error),
    });
  }

  formatDate(value: string | null): string { return value ? this.dates.format(new Date(value)) : 'Fecha no registrada'; }
  name(id: number | null): string { return id === null ? 'Autor no registrado' : this.history()?.usernames[id] ?? `Cuenta ${id}`; }

  private fail(error: { error?: { error?: string } }): void {
    this.error.set(error.error?.error ?? 'No fue posible actualizar el seguimiento del registro.');
  }
}
