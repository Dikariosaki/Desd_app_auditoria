import { CommonModule } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../core/api.service';
import { AssignmentOutcome, AssignmentRow, UserAccount } from '../../core/models';

@Component({
  selector: 'app-assignments', standalone: true, imports: [CommonModule, FormsModule],
  templateUrl: './assignments.component.html', styleUrl: './assignments.component.scss',
})
export class AssignmentsComponent {
  private readonly api = inject(ApiService);
  readonly rows = signal<AssignmentRow[]>([]);
  readonly users = signal<UserAccount[]>([]);
  readonly selected = signal<string[]>([]);
  readonly outcomes = signal<AssignmentOutcome[]>([]);
  readonly total = signal(0);
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly message = signal('');
  query = '';
  state = 'unassigned';
  responsible = '';
  target = '';
  page = 1;
  readonly pageSize = 50;

  constructor() {
    this.api.users().subscribe({ next: users => this.users.set(users.filter(user => user.isActive)), error: error => this.fail(error) });
    this.load();
  }

  load(preserveOutcome = false): void {
    this.loading.set(true); this.error.set('');
    this.api.assignments({ query: this.query.trim(), assignmentState: this.state,
      assignedUserId: this.responsible ? Number(this.responsible) : undefined, page: this.page, pageSize: this.pageSize }).subscribe({
      next: data => { this.rows.set(data.items); this.total.set(data.totalCount); this.selected.set([]); if (!preserveOutcome) this.outcomes.set([]); this.loading.set(false); },
      error: error => { this.loading.set(false); this.fail(error); },
    });
  }

  search(): void { this.page = 1; this.load(); }
  changePage(page: number): void { this.page = page; this.load(); }
  isSelected(id: string): boolean { return this.selected().includes(id); }
  toggle(id: string): void { this.selected.update(ids => ids.includes(id) ? ids.filter(item => item !== id) : ids.length >= 100 ? ids : [...ids, id]); }
  toggleEligible(): void {
    const ids = this.rows().filter(row => !row.isLocked && row.assignedUserId !== Number(this.target || 0)).map(row => row.id);
    this.selected.set(ids.slice(0, 100));
  }
  assign(ids: string[]): void {
    const userId = Number(this.target);
    if (!userId || ids.length === 0 || ids.length > 100 || this.busy()) return;
    this.busy.set(true); this.error.set(''); this.message.set('');
    this.api.assignRecords(ids, userId).subscribe({
      next: result => {
        this.outcomes.set(result.results);
        const assigned = result.results.filter(item => item.status === 'assigned').length;
        this.message.set(`${assigned} registro(s) asignado(s). Revisa el resultado de cada ID.`);
        this.busy.set(false); this.load(true);
      },
      error: error => { this.busy.set(false); this.fail(error); },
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
