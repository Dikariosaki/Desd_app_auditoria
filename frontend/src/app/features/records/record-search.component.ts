import { CommonModule } from '@angular/common';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { Person, ProductionRecord, RecordLookup } from '../../core/models';

@Component({
  selector: 'app-record-search',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './record-search.component.html',
  styleUrl: './record-search.component.scss',
})
export class RecordSearchComponent implements OnInit {
  private readonly api = inject(ApiService);
  private readonly auth = inject(AuthService);
  readonly records = signal<ProductionRecord[]>([]);
  readonly people = signal<Person[]>([]);
  readonly lookup = signal<RecordLookup | null>(null);
  readonly loading = signal(false);
  readonly lookupLoading = signal(false);
  readonly savingNote = signal(false);
  readonly updatingRecordId = signal<string | null>(null);
  readonly message = signal('');
  readonly error = signal('');
  readonly user = this.auth.user;
  query = '';
  selectedUserId = '';
  from = '';
  to = '';
  lookupId = '';
  noteText = '';
  noteKind: 'Missing' | 'Observation' = 'Missing';

  ngOnInit(): void {
    this.loadRecords();
    if (this.canFilterPeople()) this.api.visiblePeople().subscribe({ next: rows => this.people.set(rows) });
  }

  canFilterPeople(): boolean {
    const user = this.auth.user();
    return user?.isAdmin === true || user?.role.toLowerCase() === 'admin' || ['encargado', 'manager'].includes(user?.role.toLowerCase() ?? '');
  }

  loadRecords(): void {
    this.loading.set(true);
    this.error.set('');
    this.api.searchRecords({
      query: this.query.trim() || undefined,
      userId: this.selectedUserId ? Number(this.selectedUserId) : undefined,
      from: this.from || undefined,
      to: this.to || undefined,
      take: 200,
    }).subscribe({
      next: rows => { this.records.set(rows); this.loading.set(false); },
      error: error => { this.loading.set(false); this.error.set(this.errorText(error, 'No fue posible buscar Produccion.')); },
    });
  }

  findById(): void {
    const id = this.lookupId.trim();
    if (!id) return;
    this.error.set(''); this.message.set(''); this.lookup.set(null);
    this.lookupLoading.set(true);
    this.api.record(id).subscribe({
      next: result => { this.lookup.set(result); this.noteKind = result.exists ? 'Observation' : 'Missing'; this.lookupLoading.set(false); },
      error: error => { this.error.set(this.errorText(error, 'No fue posible consultar el ID.')); this.lookupLoading.set(false); },
    });
  }

  saveNote(): void {
    const result = this.lookup();
    if (!result || !this.lookupId.trim()) return;
    const kind = result.exists ? 'Observation' : this.noteKind;
    this.savingNote.set(true);
    this.api.addNote(this.lookupId.trim(), kind, this.noteText.trim()).subscribe({
      next: () => {
        this.savingNote.set(false);
        this.noteText = '';
        this.message.set(kind === 'Missing' ? 'El faltante quedó registrado.' : 'La observación quedó registrada.');
        this.findById();
        this.loadRecords();
      },
      error: error => { this.savingNote.set(false); this.error.set(this.errorText(error, 'No fue posible guardar el registro.')); },
    });
  }

  start(record: ProductionRecord): void { this.updateWork(record, true); }
  complete(record: ProductionRecord): void { this.updateWork(record, false); }

  private updateWork(record: ProductionRecord, start: boolean): void {
    if (this.updatingRecordId()) return;
    this.updatingRecordId.set(record.id);
    const action = start ? this.api.startWork(record.id) : this.api.completeWork(record.id);
    action.subscribe({
      next: () => {
        this.updatingRecordId.set(null);
        this.message.set(start ? `Iniciaste el registro ${record.id}.` : `Completaste el registro ${record.id}.`);
        this.loadRecords();
        if (this.lookupId.trim() === record.id) this.findById();
      },
      error: error => { this.updatingRecordId.set(null); this.error.set(this.errorText(error, 'No fue posible actualizar el trabajo.')); },
    });
  }

  canStart(record: ProductionRecord): boolean {
    const user = this.user();
    return record.status === 'Pendiente' && (user?.isAdmin === true || user?.role.toLowerCase() === 'admin' || record.assignedUserId === user?.id);
  }

  canComplete(record: ProductionRecord): boolean {
    const user = this.user();
    return record.status === 'En proceso' && (user?.isAdmin === true || user?.role.toLowerCase() === 'admin' || record.assignedUserId === user?.id);
  }

  formatTimestamp(value: string | null): string {
    return value ? new Intl.DateTimeFormat('es-CO', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'America/Bogota' }).format(new Date(value)) : '—';
  }

  formatDuration(minutes: number | null): string {
    if (minutes === null) return '—';
    if (minutes < 60) return `${new Intl.NumberFormat('es-CO', { maximumFractionDigits: 1 }).format(minutes)} min`;
    const hours = Math.floor(minutes / 60);
    const rest = Math.round(minutes % 60);
    return `${hours} h ${rest} min`;
  }

  personName(id: number | null): string {
    if (id === null) return 'Sin asignar';
    if (id === this.user()?.id) return this.user()?.username ?? `Cuenta ${id}`;
    return this.people().find(person => person.id === id)?.username ?? `Cuenta ${id}`;
  }

  private errorText(error: HttpErrorResponse, fallback: string): string {
    return error.error?.error ?? fallback;
  }
}
