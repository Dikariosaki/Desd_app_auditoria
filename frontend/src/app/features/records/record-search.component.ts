import { CommonModule } from '@angular/common';
import { Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { Subscription } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import {
  InventoryRecordDraft, InventoryRecordFilters, InventoryRecordPage, Person, ProductionInventoryFile, ProductionInventoryFileDetail, RecordLookup,
} from '../../core/models';

function emptyFilterDraft() {
  return { reception: '', type: '', leader: '', responsible: '' as number | string };
}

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
  private readonly destroyRef = inject(DestroyRef);
  private recordsRequest?: Subscription;
  private statusRequest?: Subscription;
  private pageDetailsRequest?: Subscription;
  readonly inventory = signal<InventoryRecordPage | null>(null);
  readonly lookup = signal<RecordLookup | null>(null);
  readonly consultedId = signal('');
  readonly rows = computed(() => {
    const record = this.lookup()?.record;
    return this.consultedId() ? (record ? [record] : []) : this.inventory()?.items ?? [];
  });
  readonly statuses = signal(new Map<string, ProductionInventoryFile>());
  readonly people = signal<Person[]>([]);
  readonly pageDetail = signal<ProductionInventoryFileDetail | null>(null);
  readonly expandedId = signal('');
  readonly pageDetailError = signal('');
  readonly loading = signal(false);
  readonly loadingStatuses = signal(false);
  readonly statusError = signal('');
  readonly cellDetail = signal<{ id: string; label: string; value: string } | null>(null);
  readonly savingNote = signal(false);
  readonly savingRecord = signal(false);
  readonly message = signal('');
  readonly error = signal('');
  readonly canCreate = this.auth.canImport;
  readonly canSeeUnassigned = this.auth.isAdmin;
  readonly createFields: readonly (readonly [Exclude<keyof InventoryRecordDraft, 'id'>, string])[] = [
    ['receptionDate', 'Recepción PYS'], ['pysBox', 'Caja PYS'], ['processingBox', 'Caja PROC'],
    ['seriesOrSubseries', 'Serie o subserie'], ['storageUnit', 'Identificación de la unidad de almacenamiento'],
    ['type', 'Tipo'], ['number', 'Número'], ['observations', 'Observaciones'], ['additional', 'Adicionales'], ['leader', 'Líder'],
  ];
  lookupId = '';
  filterDraft = emptyFilterDraft();
  private appliedFilters: InventoryRecordFilters = {};
  noteText = '';
  noteKind: 'Missing' | 'Observation' = 'Missing';
  draft: InventoryRecordDraft | null = null;

  ngOnInit(): void {
    this.loadPage(1);
    const role = this.auth.user()?.role.toLowerCase();
    if (this.auth.isAdmin() || role === 'encargado' || role === 'manager') {
      this.api.visiblePeople(true).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: rows => this.people.set(rows),
        error: error => this.error.set(this.errorText(error, 'No fue posible cargar la lista de responsables.')),
      });
    } else {
      const user = this.auth.user();
      if (user) this.people.set([user]);
    }
  }

  applyFilters(): void {
    const { reception, type, leader, responsible } = this.filterDraft;
    this.appliedFilters = {};
    if (reception.trim()) this.appliedFilters.reception = reception.trim();
    if (type.trim()) this.appliedFilters.type = type.trim();
    if (leader.trim()) this.appliedFilters.leader = leader.trim();
    if (typeof responsible === 'number') this.appliedFilters.responsibleId = responsible;
    if (responsible === 'unassigned') this.appliedFilters.unassigned = true;
    this.loadPage(1);
  }

  clearFilters(): void {
    this.filterDraft = emptyFilterDraft();
    this.applyFilters();
  }

  hasFilters(): boolean { return Object.keys(this.appliedFilters).length > 0; }

  loadPage(page: number): void {
    this.resetResults();
    this.consultedId.set('');
    this.lookup.set(null);
    this.inventory.set(null);
    this.loading.set(true);
    this.recordsRequest = this.api.inventoryRecords(page, this.appliedFilters).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => {
        this.inventory.set(result);
        this.loading.set(false);
        this.loadStatuses();
      },
      error: error => this.showLookupError(error, 'No fue posible cargar el inventario.'),
    });
  }

  findById(): void {
    const id = this.lookupId.trim();
    if (!id || this.savingRecord() || this.savingNote()) return;
    this.message.set('');
    this.noteText = '';
    this.loadLookup(id);
  }

  clearSearch(): void {
    if (this.savingRecord() || this.savingNote()) return;
    this.lookupId = '';
    this.message.set('');
    this.loadPage(1);
  }

  private loadLookup(id: string): void {
    this.resetResults();
    this.consultedId.set(id);
    this.lookup.set(null);
    this.loading.set(true);
    this.recordsRequest = this.api.inventoryRecordById(id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => {
        this.lookup.set(result);
        this.noteKind = result.exists ? 'Observation' : 'Missing';
        this.loading.set(false);
        this.loadStatuses();
      },
      error: error => this.showLookupError(error, 'No fue posible consultar el ID.'),
    });
  }

  loadStatuses(): void {
    const ids = this.rows().map(row => row.id);
    if (ids.length === 0 || this.loadingStatuses()) return;
    this.statusError.set('');
    this.loadingStatuses.set(true);
    this.statusRequest = this.api.inventoryStatuses(ids).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: statuses => {
        this.statuses.set(new Map(statuses.map(status => [status.id, status])));
        this.loadingStatuses.set(false);
      },
      error: error => {
        this.loadingStatuses.set(false);
        this.statusError.set(this.errorText(error, 'No fue posible consultar los estados de los registros.'));
      },
    });
  }

  startCreate(): void {
    if (!this.canCreate() || this.lookup()?.exists !== false) return;
    this.error.set('');
    this.draft = {
      id: this.consultedId(), receptionDate: '', pysBox: '', processingBox: '', seriesOrSubseries: '', storageUnit: '',
      type: '', number: '', observations: '', additional: '', leader: '',
    };
  }

  createRecord(): void {
    if (!this.draft || !this.canCreate() || this.savingRecord()) return;
    this.savingRecord.set(true);
    this.error.set('');
    this.api.createInventoryRecord(this.draft).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: ({ id }) => {
        this.savingRecord.set(false);
        this.lookupId = id;
        this.message.set('El registro quedó guardado en el inventario.');
        this.loadLookup(id);
      },
      error: error => {
        this.savingRecord.set(false);
        this.error.set(this.errorText(error, 'No fue posible crear el registro.'));
      },
    });
  }

  showPages(id: string): void {
    this.pageDetailsRequest?.unsubscribe();
    if (this.expandedId() === id) {
      this.expandedId.set('');
      return;
    }
    this.expandedId.set(id);
    this.pageDetail.set(null);
    this.pageDetailError.set('');
    this.pageDetailsRequest = this.api.productionInventoryPages(id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => this.pageDetail.set(result),
      error: error => this.pageDetailError.set(this.errorText(error, 'No fue posible cargar el detalle de las páginas.')),
    });
  }

  saveNote(): void {
    const result = this.lookup();
    const text = this.noteText.trim();
    if (!result || this.savingNote() || (!text && this.noteKind === 'Observation')) return;
    const id = this.consultedId();
    this.savingNote.set(true);
    this.error.set('');
    this.api.addNote(id, this.noteKind, text).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.savingNote.set(false);
        this.noteText = '';
        this.message.set('La novedad quedó registrada.');
        this.loadLookup(id);
      },
      error: error => {
        this.savingNote.set(false);
        this.error.set(this.errorText(error, 'No fue posible guardar la novedad.'));
      },
    });
  }

  pageCount(page: InventoryRecordPage): number { return Math.max(1, Math.ceil(page.total / page.pageSize)); }

  scrollInventory(viewport: HTMLElement, direction: -1 | 1): void {
    viewport.scrollLeft += direction * Math.max(120, viewport.clientWidth * 0.65);
  }

  showCell(dialog: HTMLDialogElement, id: string, label: string, value: string): void {
    this.cellDetail.set({ id, label, value });
    dialog.showModal();
  }

  auditStatus(status: string | null): string {
    if (!status) return 'Pendiente de auditoría';
    const normalized = status.toUpperCase();
    if (normalized === 'COMPLETED' || normalized === 'COMPLETADO') return 'Completada';
    if (normalized === 'PROCESSING' || normalized === 'IN_PROGRESS' || normalized === 'EN PROCESO') return 'En proceso';
    return status;
  }

  personName(id: number | null): string {
    if (id === null) return 'Sin asignar';
    const user = this.auth.user();
    return id === user?.id ? user.username : this.people().find(person => person.id === id)?.username ?? 'Cuenta ' + id;
  }

  private resetResults(): void {
    this.recordsRequest?.unsubscribe();
    this.statusRequest?.unsubscribe();
    this.pageDetailsRequest?.unsubscribe();
    this.loadingStatuses.set(false);
    this.statusError.set('');
    this.statuses.set(new Map());
    this.expandedId.set('');
    this.draft = null;
    this.error.set('');
  }

  private showLookupError(error: HttpErrorResponse, fallback: string): void {
    this.loading.set(false);
    this.error.set(this.errorText(error, fallback));
  }

  private errorText(error: HttpErrorResponse, fallback: string): string {
    return error.error?.error ?? fallback;
  }
}
