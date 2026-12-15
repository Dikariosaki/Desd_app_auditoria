import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { finalize } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { CompletedBox, ImportSummary, PendingBox, PlanimetriaPage } from '../../core/models';
import { errorText, formatNumber } from '../../shared/format';
import { ModalComponent } from '../../shared/modal.component';
import { ToastService } from '../../shared/toast.service';

const maxBytes = 10 * 1024 * 1024;

type PendingFilter = 'all' | 'in' | 'out';

/** Expediente de la caja: solo su ID cambia; el número lo da el orden y el resto es común a toda la caja. */
interface BoxRecordDraft { id: string; }

/** Datos que se repiten en todos los expedientes de la caja: se piden una sola vez. */
interface BoxCommon { receptionDate: string; seriesOrSubseries: string; storageUnit: string; type: string; observations: string; }

const blankRecord = (id = ''): BoxRecordDraft => ({ id });
const blankCommon = (): BoxCommon => ({ receptionDate: '', seriesOrSubseries: '', storageUnit: '', type: '', observations: '' });

/**
 * Administrador: planimetría (fuente de verdad PYS ↔ ARCHIVO CENTRAL) y cajas cargadas que aún no están en el inventario.
 * Una caja pendiente solo se puede asociar si está en la planimetría; sus datos se escriben a mano en un formulario.
 */
@Component({
  selector: 'app-planimetria',
  standalone: true,
  imports: [DatePipe, FormsModule, ModalComponent],
  templateUrl: './planimetria.component.html',
  styleUrl: './planimetria.component.scss',
})
export class PlanimetriaComponent {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  readonly number = formatNumber;

  readonly tab = signal<'pending' | 'list' | 'completed'>('pending');
  readonly pending = signal<PendingBox[] | null>(null);
  readonly pendingError = signal('');
  readonly pendingFilter = signal<PendingFilter>('all');
  readonly filteredPending = computed(() => {
    const filter = this.pendingFilter();
    return (this.pending() ?? []).filter(box => filter === 'all' || (filter === 'in') === box.inPlanimetria);
  });
  readonly list = signal<PlanimetriaPage | null>(null);
  readonly listError = signal('');
  readonly loading = signal(false);
  readonly exporting = signal(false);
  query = '';
  page = 1;

  // Carga de la planimetría desde Excel.
  readonly uploadOpen = signal(false);
  readonly downloading = signal(false);
  readonly uploading = signal(false);
  readonly file = signal<File | null>(null);
  readonly fileError = signal('');
  readonly result = signal<ImportSummary | null>(null);
  readonly dragging = signal(false);

  // Asociar una caja pendiente con datos escritos a mano.
  readonly box = signal<{ code: string; pysBox: string } | null>(null);
  readonly boxLoading = signal(false);
  readonly boxSaving = signal(false);
  readonly boxError = signal('');
  readonly boxResult = signal<ImportSummary | null>(null);
  readonly records = signal<BoxRecordDraft[]>([]);
  common: BoxCommon = blankCommon();

  constructor() {
    this.loadPending();
    this.loadList();
    this.loadCompleted();
  }

  setTab(tab: 'pending' | 'list' | 'completed'): void { this.tab.set(tab); }

  // Cajas completadas: todos sus expedientes procesados, estén o no asignadas a un usuario.
  readonly completed = signal<CompletedBox[] | null>(null);
  readonly completedError = signal('');
  completedQuery = '';
  readonly completedFilter = signal('');
  readonly filteredCompleted = computed(() => {
    const text = this.completedFilter().trim().toLowerCase();
    return (this.completed() ?? []).filter(box => !text
      || [box.processingBox, box.pysBox, box.supervisor, box.officials].some(value => value.toLowerCase().includes(text)));
  });

  loadCompleted(): void {
    this.completedError.set('');
    this.api.completedBoxes().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: boxes => this.completed.set(boxes),
      error: error => { this.completed.set([]); this.completedError.set(errorText(error, 'No se pudieron cargar las cajas completadas.')); },
    });
  }

  filterCompleted(): void { this.completedFilter.set(this.completedQuery); }

  setFilter(filter: PendingFilter): void { this.pendingFilter.set(filter); }

  count(filter: PendingFilter): number {
    const boxes = this.pending() ?? [];
    return filter === 'all' ? boxes.length : boxes.filter(box => box.inPlanimetria === (filter === 'in')).length;
  }

  loadPending(): void {
    this.pendingError.set('');
    this.api.pendingBoxes().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: boxes => this.pending.set(boxes),
      error: error => { this.pending.set([]); this.pendingError.set(errorText(error, 'No se pudieron cargar las cajas sin asociar.')); },
    });
  }

  loadList(): void {
    this.loading.set(true);
    this.listError.set('');
    this.api.planimetria(this.query.trim(), this.page).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.loading.set(false))).subscribe({
      next: page => this.list.set(page),
      error: error => this.listError.set(errorText(error, 'No se pudo cargar la planimetría.')),
    });
  }

  search(): void { this.page = 1; this.loadList(); }

  move(delta: number): void { this.page = Math.max(1, this.page + delta); this.loadList(); }

  rangeStart(page: PlanimetriaPage): number { return (page.page - 1) * page.pageSize + 1; }

  rangeEnd(page: PlanimetriaPage): number { return Math.min(page.total, (page.page - 1) * page.pageSize + page.items.length); }

  lastPage(page: PlanimetriaPage): boolean { return page.page * page.pageSize >= page.total; }

  associableCount(): number { return this.count('in'); }

  /** Descarga en Excel lo que se está viendo: la planimetría (con la búsqueda aplicada) o las cajas sin asociar. */
  downloadExcel(): void {
    if (this.exporting()) return;
    const view = ({ pending: 'pending', list: 'planimetria', completed: 'completed' } as const)[this.tab()];
    const fileName = ({ pending: 'cajas-sin-asociar', list: 'planimetria', completed: 'cajas-completadas' } as const)[this.tab()];
    this.exporting.set(true);
    this.api.exportPlanimetria(view, this.query.trim()).pipe(
      takeUntilDestroyed(this.destroyRef), finalize(() => this.exporting.set(false))).subscribe({
      next: blob => {
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = `${fileName}.xlsx`;
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        this.toast.success('Excel listo', 'Revisa tu carpeta de descargas.');
      },
      error: error => this.toast.error('No se pudo descargar el Excel', errorText(error, 'Intenta de nuevo.')),
    });
  }

  // ---- Asociar caja (formulario manual) ----

  openBox(box: PendingBox): void {
    if (!box.inPlanimetria) return;
    this.boxResult.set(null);
    this.boxError.set('');
    this.records.set([]);
    this.common = blankCommon();
    this.box.set({ code: box.code, pysBox: box.pysBox ?? '' });
    this.boxLoading.set(true);
    this.api.pendingBox(box.code).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.boxLoading.set(false))).subscribe({
      next: data => {
        this.box.set({ code: data.code, pysBox: data.pysBox });
        // Un renglón por cada expediente que ya llegó en los archivos; el administrador completa el resto.
        this.records.set(data.ids.length ? data.ids.map(id => blankRecord(id)) : [blankRecord()]);
      },
      error: error => { this.boxError.set(errorText(error, 'No se pudo cargar la caja.')); this.records.set([blankRecord()]); },
    });
  }

  addRecord(): void { this.records.update(rows => [...rows, blankRecord()]); }

  removeRecord(index: number): void { this.records.update(rows => rows.filter((_, position) => position !== index)); }

  /** IDs repetidos entre los renglones (se avisa antes de enviar). */
  duplicateIds(): Set<string> {
    const seen = new Set<string>();
    const duplicates = new Set<string>();
    for (const row of this.records()) {
      const id = row.id.trim().toLowerCase();
      if (!id) continue;
      if (seen.has(id)) duplicates.add(id);
      seen.add(id);
    }
    return duplicates;
  }

  isDuplicate(row: BoxRecordDraft): boolean { return this.duplicateIds().has(row.id.trim().toLowerCase()); }

  canSaveBox(): boolean {
    const rows = this.records();
    return rows.length > 0 && rows.every(row => row.id.trim().length > 0) && this.duplicateIds().size === 0 && !this.boxSaving() && !this.boxLoading();
  }

  saveBox(): void {
    const box = this.box();
    if (!box || !this.canSaveBox()) return;
    this.boxSaving.set(true);
    this.boxError.set('');
    this.boxResult.set(null);
    // El número es incremental según el orden de la caja (1, 2, 3…); los demás datos son los comunes.
    const records = this.records().map((row, index) => ({ ...this.common, id: row.id.trim(), number: String(index + 1) }));
    this.api.associateBoxManually(box.code, records).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.boxSaving.set(false))).subscribe({
      next: summary => {
        this.toast.success('Caja asociada', `${box.code}: ${formatNumber(summary.acceptedRows)} expedientes en el inventario.`);
        this.box.set(null);
        this.loadPending();
        this.loadList();
      },
      error: (response: HttpErrorResponse) => {
        if (Array.isArray(response.error?.errors)) this.boxResult.set(response.error);
        else this.boxError.set(response.error?.error ?? 'No se pudo asociar la caja.');
      },
    });
  }

  closeBox(): void { if (!this.boxSaving()) this.box.set(null); }

  // ---- Cargar planimetría (Excel) ----

  openPlanimetria(): void { this.resetUpload(); this.uploadOpen.set(true); }

  close(): void {
    if (this.uploading()) return;
    const changed = this.result()?.acceptedRows;
    this.uploadOpen.set(false);
    this.resetUpload();
    if (changed) { this.loadPending(); this.loadList(); }
  }

  private resetUpload(): void {
    this.file.set(null);
    this.fileError.set('');
    this.result.set(null);
    this.dragging.set(false);
  }

  downloadTemplate(): void {
    if (this.downloading()) return;
    this.downloading.set(true);
    this.api.planimetriaTemplate().pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.downloading.set(false))).subscribe({
      next: blob => {
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = 'plantilla-planimetria.xlsx';
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        this.toast.success('Plantilla descargada', 'Complétala y súbela.');
      },
      error: error => this.toast.error('No se pudo descargar la plantilla', errorText(error, 'Intenta de nuevo.')),
    });
  }

  pick(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.select(input.files?.[0] ?? null);
    input.value = '';
  }

  drop(event: DragEvent): void {
    event.preventDefault();
    this.dragging.set(false);
    if (!this.uploading()) this.select(event.dataTransfer?.files?.[0] ?? null);
  }

  select(file: File | null): void {
    this.result.set(null);
    this.fileError.set('');
    if (!file) { this.file.set(null); return; }
    if (!file.name.toLowerCase().endsWith('.xlsx')) { this.file.set(null); this.fileError.set('Solo se admiten archivos .xlsx.'); return; }
    if (file.size > maxBytes) { this.file.set(null); this.fileError.set('El archivo supera el límite de 10 MB.'); return; }
    this.file.set(file);
  }

  fileSize(bytes: number): string { return bytes < 1024 * 1024 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`; }

  upload(): void {
    const file = this.file();
    if (!file || this.uploading()) return;
    this.uploading.set(true);
    this.fileError.set('');
    this.api.importPlanimetria(file).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.uploading.set(false))).subscribe({
      next: summary => {
        this.result.set(summary);
        this.file.set(null);
        this.toast.success('Planimetría actualizada', `${formatNumber(summary.acceptedRows)} filas cargadas.`);
      },
      error: (response: HttpErrorResponse) => {
        if (Array.isArray(response.error?.errors)) this.result.set(response.error);
        else this.fileError.set(response.error?.error ?? 'No se pudo completar la carga.');
      },
    });
  }
}
