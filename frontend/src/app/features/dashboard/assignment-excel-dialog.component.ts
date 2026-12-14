import { Component, DestroyRef, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { AssignmentImportSummary } from '../../core/models';
import { errorText, formatNumber } from '../../shared/format';
import { ModalComponent } from '../../shared/modal.component';
import { ToastService } from '../../shared/toast.service';

const maxBytes = 10 * 1024 * 1024;

/** Two-step Excel assignment: 1) download the template, 2) upload it and review accepted rows and per-row errors. */
@Component({
  selector: 'app-assignment-excel-dialog',
  standalone: true,
  imports: [ModalComponent],
  templateUrl: './assignment-excel-dialog.component.html',
})
export class AssignmentExcelDialogComponent {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  readonly open = input(false);
  /** 'quality' assigns boxes to quality users (coordinator); 'coordinator' assigns boxes to coordinators (administrator). */
  readonly kind = input<'quality' | 'coordinator'>('quality');
  readonly closed = output<void>();
  readonly imported = output<AssignmentImportSummary>();
  readonly step = signal<1 | 2>(1);
  readonly downloading = signal(false);
  readonly uploading = signal(false);
  readonly file = signal<File | null>(null);
  readonly fileError = signal('');
  readonly result = signal<AssignmentImportSummary | null>(null);
  readonly dragging = signal(false);
  readonly number = formatNumber;

  close(): void {
    if (this.uploading()) return;
    this.step.set(1);
    this.file.set(null);
    this.fileError.set('');
    this.result.set(null);
    this.closed.emit();
  }

  downloadTemplate(withRecords = false): void {
    if (this.downloading()) return;
    this.downloading.set(true);
    const coordinator = this.kind() === 'coordinator';
    (coordinator ? this.api.coordinatorAssignmentTemplate() : withRecords ? this.api.coordinatorRecordsTemplate() : this.api.assignmentTemplate()).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.downloading.set(false))).subscribe({
      next: blob => {
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = coordinator ? 'plantilla-lideres-operativos.xlsx' : withRecords ? 'cajas-asignadas.xlsx' : 'plantilla-asignaciones.xlsx';
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        this.toast.success('Plantilla descargada', 'Complétala y súbela en el paso 2.');
        this.step.set(2);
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
    if (!file.name.toLowerCase().endsWith('.xlsx')) {
      this.file.set(null);
      this.fileError.set('El archivo debe ser un libro de Excel .xlsx.');
      return;
    }
    if (file.size > maxBytes) {
      this.file.set(null);
      this.fileError.set('El archivo supera el límite de 10 MB.');
      return;
    }
    this.file.set(file);
  }

  upload(): void {
    const file = this.file();
    if (!file || this.uploading()) return;
    this.uploading.set(true);
    this.result.set(null);
    (this.kind() === 'coordinator' ? this.api.uploadCoordinatorAssignments(file) : this.api.uploadAssignments(file)).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.uploading.set(false))).subscribe({
      next: result => {
        this.result.set(result);
        this.imported.emit(result);
        if (result.rejectedRows) this.toast.warning(`${result.acceptedRows} filas aplicadas, ${result.rejectedRows} rechazadas`, 'Revisa la tabla de errores.');
        else this.toast.success('Asignaciones aplicadas', `${result.acceptedRows} filas aceptadas.`);
      },
      error: error => {
        const summary = error?.error as AssignmentImportSummary | undefined;
        if (summary && Array.isArray(summary.errors)) {
          this.result.set(summary);
          this.toast.error('El archivo tiene errores', 'No se aplicó ninguna fila. Corrige y vuelve a subirlo.');
        } else {
          this.toast.error('No se pudo importar el archivo', errorText(error, 'Intenta de nuevo.'));
        }
      },
    });
  }

  fileSize(bytes: number): string {
    return bytes < 1024 * 1024 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`;
  }
}
