import { CommonModule } from '@angular/common';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { ProductionTrackingComponent } from './production-tracking.component';
import { Person, ProductionRecord, RecordLookup, ProductionInventoryBoxPage, ProductionInventoryFilePage, ProductionInventoryFileDetail } from '../../core/models';

@Component({
  selector: 'app-record-search',
  standalone: true,
  imports: [CommonModule, FormsModule, ProductionTrackingComponent],
  templateUrl: './record-search.component.html',
  styleUrl: './record-search.component.scss',
})
export class RecordSearchComponent implements OnInit {
  private readonly api = inject(ApiService);
  private readonly auth = inject(AuthService);
  readonly records = signal<ProductionRecord[]>([]);
  readonly inventory = signal<ProductionInventoryBoxPage | null>(null);
  readonly boxFiles = signal<Record<string, ProductionInventoryFilePage>>({});
  readonly boxPages = signal<Record<string, number>>({});
  readonly filePages = signal<Record<string, ProductionInventoryFileDetail>>({});
  readonly people = signal<Person[]>([]);
  readonly lookup = signal<RecordLookup | null>(null);
  readonly loading = signal(false);
  readonly lookupLoading = signal(false);
  readonly savingNote = signal(false);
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
  inventoryPage = 1;
  assignmentState: 'all' | 'assigned' | 'unassigned' = 'all';
  reviewState: 'all' | 'pending' | 'reviewed' = 'all';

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
    this.boxFiles.set({}); this.boxPages.set({}); this.filePages.set({});
    this.api.productionInventory({
      query: this.query.trim() || undefined,
      userId: this.selectedUserId ? Number(this.selectedUserId) : undefined,
      from: this.from || undefined,
      to: this.to || undefined,
      page: this.inventoryPage, pageSize: 25, assignmentState: this.assignmentState, reviewState: this.reviewState,
    }).subscribe({
      next: result => { this.inventory.set(result); this.loading.set(false); },
      error: error => { this.loading.set(false); this.error.set(this.errorText(error, 'No fue posible buscar Produccion.')); },
    });
  }

  loadBox(box: string, page = this.boxPages()[box] ?? 1): void {
    this.boxPages.update(pages => ({ ...pages, [box]: page }));
    const key = `${box}::${page}`;
    if (this.boxFiles()[key]) return;
    this.api.productionInventoryFiles(box, { query: this.query.trim() || undefined,
      userId: this.selectedUserId ? Number(this.selectedUserId) : undefined, from: this.from || undefined,
      to: this.to || undefined, page, pageSize: 100,
      assignmentState: this.assignmentState, reviewState: this.reviewState }).subscribe({
      next: result => this.boxFiles.update(files => ({ ...files, [key]: result })),
      error: error => this.error.set(this.errorText(error, 'No fue posible cargar los archivos de la caja.')),
    });
  }

  boxPageKey(box: string): string { return `${box}::${this.boxPages()[box] ?? 1}`; }

  loadFile(id: string): void {
    if (this.filePages()[id]) return;
    this.api.productionInventoryPages(id, this.reviewState === 'pending').subscribe({
      next: result => this.filePages.update(pages => ({ ...pages, [id]: result })),
      error: error => this.error.set(this.errorText(error, 'No fue posible cargar las páginas del archivo.')),
    });
  }

  changeInventoryPage(page: number): void {
    this.inventoryPage = page;
    this.loadRecords();
  }

  totalPages(total: number, pageSize: number): number { return Math.max(1, Math.ceil(total / pageSize)); }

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
