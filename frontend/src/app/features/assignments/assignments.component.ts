import { ToastService } from '../../shared/toast.service';
import { CommonModule } from '@angular/common';
import { Component, computed, DestroyRef, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../core/api.service';
import { AssignmentImportSummary, AssignmentOutcome, AssignmentRow, AuditResultFile, UserAccount } from '../../core/models';

@Component({
  selector: 'app-assignments', standalone: true, imports: [CommonModule, FormsModule],
  templateUrl: './assignments.component.html', styleUrl: './assignments.component.scss',
})
export class AssignmentsComponent {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  readonly rows = signal<AssignmentRow[]>([]);
  readonly users = signal<UserAccount[]>([]);
  readonly recipients = computed(() => this.users().filter(user => !user.isSuperAdmin && user.role === 'user'));
  readonly selected = signal<string[]>([]);
  readonly outcomes = signal<AssignmentOutcome[]>([]);
  readonly importResult = signal<AssignmentImportSummary | null>(null);
  readonly resultId = signal<number | null>(null);
  readonly files = signal<AuditResultFile[] | null>(null);
  readonly total = signal(0);
  readonly loading = signal(false);
  readonly selectingRange = signal(false);
  readonly busy = signal(false);
  readonly importing = signal(false);
  readonly downloadingTemplate = signal(false);
  readonly error = signal('');
  readonly message = signal('');
  readonly selectionNotice = signal('');
  readonly rangeError = signal('');
  query = '';
  state = 'unassigned';
  responsible = '';
  target = '';
  idFrom = '';
  idTo = '';
  page = 1;
  readonly pageSize = 50;
  readonly selectionLimit = 100;
  private filters: Parameters<ApiService['assignments']>[0] = { assignmentState: 'unassigned' };

  constructor() {
    this.api.users().subscribe({ next: users => this.users.set(users.filter(user => user.isActive)), error: error => this.fail(error) });
    this.load();
    const timer = setInterval(() => {
      if (!this.controlsDisabled()) this.load(true, true);
    }, 60_000);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }

  showResult(id: number): void {
    this.resultId.set(id);
    this.files.set(null);
    this.api.auditResultFiles(id).subscribe({
      next: files => { if (this.resultId() === id) this.files.set(files); },
      error: error => { if (this.resultId() === id) { this.resultId.set(null); this.fail(error); } },
    });
  }

  private request = 0;

  load(preserveOutcome = false, background = false): void {
    const request = ++this.request;
    if (!background) this.loading.set(true);
    this.error.set('');
    this.api.assignments({ ...this.filters, page: this.page, pageSize: this.pageSize }).subscribe({
      next: data => {
        if (request !== this.request) return;
        this.total.set(data.totalCount);
        if (this.page > Math.max(1, this.pageCount())) {
          this.page = Math.max(1, this.pageCount());
          this.load(preserveOutcome);
          return;
        }
        this.rows.set(data.items);
        if (!preserveOutcome) this.outcomes.set([]);
        this.loading.set(false);
      },
      error: error => { if (request === this.request) { this.loading.set(false); this.fail(error); } },
    });
  }

  search(): void {
    if (this.controlsDisabled()) return;
    const from = this.idFrom.trim().replace(/^0+(?=\d)/, '');
    const to = this.idTo.trim().replace(/^0+(?=\d)/, '');
    if (from || to) {
      if (!/^\d{1,19}$/.test(from) || !/^\d{1,19}$/.test(to)
          || BigInt(from) > BigInt(to) || BigInt(to) > 9223372036854775807n) {
        this.rangeError.set('Escribe dos IDs numéricos válidos. El ID final debe ser igual o mayor que el inicial.');
        return;
      }
    }
    this.filters = {
      query: this.query.trim(), assignmentState: this.state,
      assignedUserId: this.responsible ? Number(this.responsible) : undefined,
      idFrom: from || undefined, idTo: to || undefined,
    };
    this.rangeError.set('');
    this.clearSelection();
    this.page = 1;
    this.load();
  }
  clearRange(): void {
    this.idFrom = '';
    this.idTo = '';
    this.search();
  }
  hasRange(): boolean { return this.filters.idFrom !== undefined; }
  appliedRange(): string { return `${this.filters.idFrom}–${this.filters.idTo}`; }
  controlsDisabled(): boolean { return this.loading() || this.selectingRange() || this.busy() || this.importing(); }
  clearSelection(): void {
    this.selected.set([]);
    this.selectionNotice.set('');
  }
  selectRange(): void {
    if (!this.hasRange() || !this.target || this.controlsDisabled()) return;
    this.selectingRange.set(true);
    this.selectionNotice.set('');
    this.error.set('');
    this.api.assignments({ ...this.filters, eligibleFor: Number(this.target), page: 1, pageSize: this.selectionLimit }).subscribe({
      next: data => {
        this.selectingRange.set(false);
        if (data.totalCount > this.selectionLimit) {
          this.selectionNotice.set(`Hay ${data.totalCount} registros elegibles. Reduce el rango o selecciona hasta ${this.selectionLimit} por lote.`);
          return;
        }
        this.selected.set(data.items.map(row => row.id));
        this.selectionNotice.set(data.items.length ? '' : 'No hay registros elegibles en este rango con los filtros aplicados.');
      },
      error: error => { this.selectingRange.set(false); this.fail(error); },
    });
  }
  changePage(page: number): void { this.page = page; this.load(); }
  isSelected(id: string): boolean { return this.selected().includes(id); }
  toggle(id: string): void {
    this.selectionNotice.set('');
    this.selected.update(ids => ids.includes(id) ? ids.filter(item => item !== id) : [...ids, id]);
  }
  toggleEligible(): void {
    const ids = this.rows().filter(row => !row.isLocked && row.assignedUserId !== Number(this.target)).map(row => row.id);
    const combined = [...new Set([...this.selected(), ...ids])];
    if (combined.length > this.selectionLimit) {
      this.selectionNotice.set(`No caben todos los registros de esta página. El límite es de ${this.selectionLimit} por lote.`);
      return;
    }
    this.selected.set(combined);
    this.selectionNotice.set(ids.length ? '' : 'No hay registros elegibles en esta página.');
  }
  assign(ids: string[]): void {
    const userId = Number(this.target);
    if (!userId || ids.length === 0 || ids.length > this.selectionLimit || this.controlsDisabled()) return;
    this.busy.set(true); this.error.set(''); this.message.set('');
    this.api.assignRecords(ids, userId).subscribe({
      next: result => {
        this.outcomes.set(result.results);
        this.selected.update(selected => selected.filter(id => !ids.includes(id)));
        this.selectionNotice.set('');
        const assigned = result.results.filter(item => item.status === 'assigned').length;
        this.toast.success(`${assigned} registro(s) asignado(s). Revisa el resultado de cada ID.`);
        this.busy.set(false); this.load(true);
      },
      error: error => { this.busy.set(false); this.fail(error); },
    });
  }

  downloadTemplate(): void {
    if (this.controlsDisabled() || this.downloadingTemplate()) return;
    this.downloadingTemplate.set(true);
    this.api.assignmentTemplate().subscribe({
      next: blob => {
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url; link.download = 'plantilla-asignaciones.xlsx'; link.click();
        URL.revokeObjectURL(url);
        this.downloadingTemplate.set(false);
      },
      error: error => { this.downloadingTemplate.set(false); this.fail(error); },
    });
  }

  importFile(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file || this.controlsDisabled()) return;
    if (!file.name.toLowerCase().endsWith('.xlsx') || file.size > 10 * 1024 * 1024) {
      this.error.set('Selecciona un archivo .xlsx de hasta 10 MB.');
      return;
    }
    this.importing.set(true); this.error.set(''); this.message.set('');
    this.api.uploadAssignments(file).subscribe({
      next: result => {
        this.importResult.set(result); this.importing.set(false);
        this.toast.success(`Filas aceptadas: ${result.acceptedRows}. Rechazadas: ${result.rejectedRows}.`);
        this.clearSelection(); this.load(true);
      },
      error: error => {
        this.importing.set(false);
        const result = error?.error as AssignmentImportSummary | undefined;
        if (result && Array.isArray(result.errors)) this.importResult.set(result);
        this.fail(error);
      },
    });
  }

  outcomeFor(id: string): string | undefined { return this.outcomes().find(item => item.id === id)?.status; }
  rangeEnd(): number { return Math.min(this.page * this.pageSize, this.total()); }
  pageCount(): number { return Math.ceil(this.total() / this.pageSize); }
  resultLabel(status: string | undefined): string {
    return ({ assigned: 'Asignado', unchanged: 'Sin cambios', locked: 'Bloqueado por trabajo iniciado', conflict: 'Conflicto; vuelve a consultar', unavailable: 'No disponible' } as Record<string, string>)[status ?? ''] ?? '';
  }
  private fail(error: any): void { this.error.set(error?.error?.error ?? 'No fue posible completar la operación.'); }
}
