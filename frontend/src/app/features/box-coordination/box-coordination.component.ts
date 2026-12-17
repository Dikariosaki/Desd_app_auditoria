import { Component, DestroyRef, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatSelectModule } from '@angular/material/select';
import { finalize, forkJoin } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { BoxAssignmentOutcome, CoordinatorBoxAssignment, CoordinatorOption } from '../../core/models';
import { EmptyStateComponent } from '../../shared/empty-state.component';
import { errorText, formatDateTime, formatNumber } from '../../shared/format';
import { SearchableSelectDirective } from '../../shared/searchable-select.directive';
import { SkeletonComponent } from '../../shared/skeleton.component';
import { ToastService } from '../../shared/toast.service';
import { ModalComponent } from '../../shared/modal.component';
import { AssignmentExcelDialogComponent } from '../dashboard/assignment-excel-dialog.component';

const selectionLimit = 200;

/** Administrator: assigns whole boxes to a quality coordinator (screen and Excel). Coordinators then assign them to quality users. */
@Component({
  selector: 'app-box-coordination',
  standalone: true,
  imports: [FormsModule, MatFormFieldModule, MatSelectModule, SearchableSelectDirective, AssignmentExcelDialogComponent, ModalComponent, EmptyStateComponent, SkeletonComponent],
  templateUrl: './box-coordination.component.html',
  styleUrl: './box-coordination.component.scss',
})
export class BoxCoordinationComponent {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  /** Inside the admin panel the page heading becomes a section heading. */
  readonly embedded = input(false);
  readonly boxes = signal<CoordinatorBoxAssignment[] | null>(null);
  readonly coordinators = signal<CoordinatorOption[]>([]);
  readonly selected = signal<ReadonlySet<string>>(new Set());
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly excelOpen = signal(false);
  readonly loadedOpen = signal(false);
  readonly error = signal('');
  readonly outcomes = signal<BoxAssignmentOutcome[]>([]);
  readonly n = formatNumber;
  readonly dt = formatDateTime;
  readonly limit = selectionLimit;
  query = '';
  state = 'all';
  coordinatorFilter = '';
  leader = '';
  target = '';

  readonly leaders = computed(() => [...new Set((this.boxes() ?? []).flatMap(box => box.leaders))]
    .sort((a, b) => a.localeCompare(b, 'es')));
  readonly summary = computed(() => {
    const list = this.boxes() ?? [];
    const assigned = list.filter(box => box.coordinatorUserId !== null || box.mixedCoordinators).length;
    return { total: list.length, assigned, unassigned: list.length - assigned };
  });
  readonly allSelected = computed(() => {
    const list = this.boxes() ?? [];
    return list.length > 0 && list.every(box => this.selected().has(box.boxCode));
  });
  canAssign(): boolean { return this.selected().size > 0 && this.target !== '' && !this.busy(); }

  constructor() {
    this.api.coordinatorOptions().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: options => this.coordinators.set(options),
      error: error => this.toast.error('No se pudo consultar los líderes operativos', errorText(error, 'Intenta de nuevo.')),
    });
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set('');
    this.api.coordinatorBoxAssignments({
      query: this.query.trim() || undefined, state: this.state,
      coordinatorUserId: this.coordinatorFilter ? Number(this.coordinatorFilter) : undefined,
      leader: this.leader || undefined,
    }).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.loading.set(false))).subscribe({
      next: boxes => {
        this.boxes.set(boxes);
        const available = new Set(boxes.map(box => box.boxCode));
        this.selected.update(current => new Set([...current].filter(code => available.has(code))));
      },
      error: error => this.error.set(errorText(error, 'No fue posible consultar las cajas.')),
    });
  }

  clearFilters(): void {
    this.query = this.leader = this.coordinatorFilter = '';
    this.state = 'all';
    this.load();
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
    const list = this.boxes() ?? [];
    this.selected.set(this.allSelected() ? new Set() : new Set(list.slice(0, selectionLimit).map(box => box.boxCode)));
    if (!this.allSelected() && list.length > selectionLimit) this.toast.info(`Se seleccionaron las primeras ${selectionLimit} cajas`, 'Aplica los cambios y repite con el resto.');
  }

  assign(): void {
    if (!this.canAssign()) return;
    this.apply(Number(this.target));
  }

  /** Cajas seleccionadas que ya tienen expedientes asignados a un digitalizador (se avisa antes de quitar). */
  readonly withQuality = computed(() => (this.boxes() ?? []).filter(box => this.selected().has(box.boxCode) && box.qualityAssignedRecords > 0));
  readonly qualityWarning = signal(false);
  readonly qualityRecords = computed(() => this.withQuality().reduce((sum, box) => sum + box.qualityAssignedRecords, 0));

  unassign(): void {
    if (this.selected().size === 0 || this.busy()) return;
    if (this.withQuality().length > 0) { this.qualityWarning.set(true); return; }
    this.apply(null);
  }

  confirmUnassign(mode: 'keep' | 'remove'): void {
    this.qualityWarning.set(false);
    this.apply(null, mode);
  }

  private apply(coordinatorUserId: number | null, qualityMode?: 'keep' | 'remove'): void {
    const codes = [...this.selected()];
    this.busy.set(true);
    this.outcomes.set([]);
    this.api.assignBoxesToCoordinator(codes, coordinatorUserId, qualityMode).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.busy.set(false))).subscribe({
      next: result => {
        this.outcomes.set(result.results.filter(item => item.status === 'unavailable' || item.status === 'conflict'));
        const done = result.results.filter(item => item.status === 'assigned').length;
        const unchanged = result.results.filter(item => item.status === 'unchanged').length;
        const failed = this.outcomes().length;
        this.target = '';   // evita asignar la siguiente selección al mismo líder por error
        const verb = coordinatorUserId === null ? 'sin líder operativo' : 'asignadas';
        if (failed) this.toast.warning(`${done} cajas ${verb}, ${failed} con problemas`, 'Revisa el detalle debajo.');
        else this.toast.success(`${done} cajas ${verb}`, unchanged ? `${unchanged} ya estaban así.` : '');
        this.selected.set(new Set());
        this.load();
      },
      error: error => this.toast.error('No se pudo asignar', errorText(error, 'Intenta de nuevo.')),
    });
  }

  onExcelImported(): void { this.load(); }

  reloadAll(): void {
    forkJoin([this.api.coordinatorOptions()]).pipe(takeUntilDestroyed(this.destroyRef)).subscribe(([options]) => this.coordinators.set(options));
    this.load();
  }

  statusText(status: BoxAssignmentOutcome['status']): string {
    return status === 'unavailable' ? 'La caja no existe en este producto.' : 'La caja cambió mientras se guardaba; vuelve a intentarlo.';
  }
}
