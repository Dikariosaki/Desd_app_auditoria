import { Component, computed, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatSelectModule } from '@angular/material/select';
import { finalize } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { BoxQualityOutcome, CoordinatorBoxSummary, UserAccount } from '../../core/models';
import { errorText, formatNumber } from '../../shared/format';
import { EmptyStateComponent } from '../../shared/empty-state.component';
import { SearchableSelectDirective } from '../../shared/searchable-select.directive';
import { SkeletonComponent } from '../../shared/skeleton.component';
import { StatusBadgeComponent } from '../../shared/status-badge.component';
import { ToastService } from '../../shared/toast.service';
import { AssignmentExcelDialogComponent } from '../dashboard/assignment-excel-dialog.component';

const selectionLimit = 100;

const problemText: Record<string, string> = {
  unavailable: 'La caja no existe en este producto.',
  forbidden: 'La caja ya no está asignada a tu coordinación.',
  locked: 'La caja ya está iniciada o finalizada; no se puede reasignar.',
  conflict: 'La caja cambió mientras se guardaba; vuelve a intentarlo.',
};

/** Coordinator: assigns whole boxes (the ones the administrator gave them) to quality users. */
@Component({
  selector: 'app-assignments',
  standalone: true,
  imports: [FormsModule, MatFormFieldModule, MatSelectModule, SearchableSelectDirective, AssignmentExcelDialogComponent, EmptyStateComponent, SkeletonComponent, StatusBadgeComponent],
  templateUrl: './assignments.component.html',
  styleUrl: './assignments.component.scss',
})
export class AssignmentsComponent {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  readonly boxes = signal<CoordinatorBoxSummary[] | null>(null);
  readonly users = signal<UserAccount[]>([]);
  readonly selected = signal<ReadonlySet<string>>(new Set());
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly excelOpen = signal(false);
  readonly error = signal('');
  readonly problems = signal<BoxQualityOutcome[]>([]);
  readonly n = formatNumber;
  readonly limit = selectionLimit;
  readonly query = signal('');
  readonly state = signal('all');
  readonly responsible = signal('');
  readonly target = signal('');

  readonly recipients = computed(() => this.users().filter(user => !user.isSuperAdmin && user.role === 'user'));
  /** Solo los digitalizadores que ya tienen cajas asignadas entre las cajas del líder. */
  readonly responsibleOptions = computed(() => {
    const assigned = new Set((this.boxes() ?? []).flatMap(box => box.assignedUserIds));
    return this.recipients().filter(user => assigned.has(user.id));
  });
  readonly names = computed(() => new Map(this.users().map(user => [user.id, user.displayName || user.username])));
  readonly visible = computed(() => (this.boxes() ?? []).filter(box => {
    const text = this.query().trim().toLocaleLowerCase();
    if (text && !`${box.boxCode} ${box.leaders.join(' ')}`.toLocaleLowerCase().includes(text)) return false;
    const state = this.state();
    if (state === 'unassigned' && !this.needsUser(box)) return false;
    if (state === 'assigned' && this.needsUser(box)) return false;
    return !this.responsible() || box.assignedUserIds.includes(Number(this.responsible()));
  }));
  readonly summary = computed(() => {
    const list = this.boxes() ?? [];
    const pending = list.filter(box => this.needsUser(box)).length;
    return { total: list.length, pending, done: list.length - pending };
  });
  readonly counts = computed(() => {
    const list = this.boxes() ?? [];
    const unassigned = list.filter(box => this.needsUser(box)).length;
    return { all: list.length, unassigned, assigned: list.length - unassigned };
  });
  readonly hasFilters = computed(() => !!this.query().trim() || this.state() !== 'all' || !!this.responsible());
  readonly selectedRecords = computed(() => (this.boxes() ?? []).filter(box => this.selected().has(box.boxCode))
    .reduce((total, box) => total + box.recordCount, 0));
  readonly allSelected = computed(() => this.visible().length > 0 && this.visible().every(box => this.selected().has(box.boxCode)));

  constructor() {
    this.api.users().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: users => this.users.set(users.filter(user => user.isActive)),
      error: error => this.toast.error('No se pudo consultar los usuarios', errorText(error, 'Intenta de nuevo.')),
    });
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set('');
    this.api.coordinatorBoxes({ queue: 'assigned' })
      .pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.loading.set(false))).subscribe({
        next: boxes => {
          this.boxes.set(boxes);
          const available = new Set(boxes.map(box => box.boxCode));
          this.selected.update(current => new Set([...current].filter(code => available.has(code))));
        },
        error: error => this.error.set(errorText(error, 'No fue posible consultar tus cajas.')),
      });
  }

  clearFilters(): void {
    this.query.set('');
    this.responsible.set('');
    this.state.set('all');
  }

  responsibles(box: CoordinatorBoxSummary): string {
    return box.assignedUserIds.map(id => this.names().get(id) ?? `Cuenta ${id}`).join(', ');
  }

  toggle(code: string): void {
    this.selected.update(current => {
      const next = new Set(current);
      if (next.has(code)) next.delete(code);
      else if (next.size < selectionLimit) next.add(code);
      return next;
    });
  }

  toggleAll(): void {
    if (this.allSelected()) { this.selected.set(new Set()); return; }
    const codes = this.visible().slice(0, selectionLimit).map(box => box.boxCode);
    this.selected.set(new Set(codes));
    if (this.visible().length > selectionLimit) this.toast.info(`Se seleccionaron las primeras ${selectionLimit} cajas`, 'Aplica y repite con el resto.');
  }

  progress(box: CoordinatorBoxSummary): number {
    return box.recordCount ? Math.round(((box.recordCount - box.unassignedRecords) / box.recordCount) * 100) : 0;
  }

  /** Tiene expedientes sin digitalizador, o es una caja sin anexos que todavía no tiene ninguno. */
  needsUser(box: CoordinatorBoxSummary): boolean {
    return box.unassignedRecords > 0 || box.state === 'empty' && box.assignedUserIds.length === 0;
  }

  selectUnassigned(): void {
    this.selected.set(new Set(this.visible().filter(box => this.needsUser(box)).slice(0, selectionLimit).map(box => box.boxCode)));
  }

  clearSelection(): void { this.selected.set(new Set()); }

  canAssign(): boolean { return this.selected().size > 0 && this.target() !== '' && !this.busy(); }

  assign(): void {
    if (!this.canAssign()) return;
    const codes = [...this.selected()];
    this.busy.set(true);
    this.problems.set([]);
    this.api.assignBoxesToQuality(codes, Number(this.target())).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.busy.set(false))).subscribe({
      next: result => {
        const done = result.results.filter(item => item.status === 'assigned');
        const bad = result.results.filter(item => ['unavailable', 'forbidden', 'locked', 'conflict'].includes(item.status));
        const skipped = done.reduce((total, item) => total + item.locked, 0);
        this.problems.set(bad);
        const who = this.names().get(Number(this.target())) ?? 'el usuario';
        if (bad.length) this.toast.warning(`${done.length} cajas asignadas a ${who}, ${bad.length} con problemas`, 'Revisa el detalle debajo.');
        else this.toast.success(`${done.length} cajas asignadas a ${who}`, skipped ? `${skipped} expedientes iniciados no se reasignaron.` : '');
        this.selected.set(new Set());
        this.target.set('');   // evita asignar la siguiente selección a la misma persona por error
        this.load();
      },
      error: error => this.toast.error('No se pudo asignar', errorText(error, 'Intenta de nuevo.')),
    });
  }

  problem(item: BoxQualityOutcome): string { return problemText[item.status] ?? item.status; }
}
