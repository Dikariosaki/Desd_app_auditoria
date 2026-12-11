import { CommonModule } from '@angular/common';
import { Component, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse, HttpEventType } from '@angular/common/http';
import { ApiService } from '../../core/api.service';
import { ImportSummary } from '../../core/models';
import { ModalComponent } from '../../shared/modal.component';

@Component({
  selector: 'app-import-center',
  standalone: true,
  imports: [CommonModule, FormsModule, ModalComponent],
  templateUrl: './import-center.component.html',
  styleUrl: './import-center.component.scss',
})
export class ImportCenterComponent {
  private readonly api = inject(ApiService);
  /** `auto` detecta por los encabezados si el libro es inventario u observaciones. */
  readonly kind = input<'auto' | 'inventory' | 'observations'>('auto');
  readonly imported = output<void>();
  readonly file = signal<File | null>(null);
  readonly result = signal<ImportSummary | null>(null);
  readonly error = signal('');
  readonly busy = signal(false);
  readonly dialogOpen = signal(false);
  /** Porcentaje de subida (0-100); al llegar a 100 el servidor sigue validando y guardando. */
  readonly progress = signal(0);
  readonly fileName = signal('');
  /** Desplazamiento del trazo del anillo: circunferencia (r=52) menos el avance. */
  ringOffset(): number { return 326.73 * (1 - Math.min(this.progress(), 100) / 100); }
  readonly inventoryTemplateLoading = signal(false);
  readonly notesTemplateLoading = signal(false);

  selectFile(file?: File): void {
    if (this.busy()) return;
    this.result.set(null);
    this.error.set('');
    if (file && (!file.name.toLowerCase().endsWith('.xlsx') || file.size > 10 * 1024 * 1024)) {
      this.file.set(null);
      this.error.set('Selecciona un archivo .xlsx de hasta 10 MB.');
      return;
    }
    this.file.set(file ?? null);
  }

  drop(event: DragEvent): void {
    event.preventDefault();
    if (event.dataTransfer?.files.length === 1) this.selectFile(event.dataTransfer.files[0]);
    else this.error.set('Selecciona un solo archivo por carga.');
  }

  upload(): void {
    const file = this.file();
    if (!file || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.result.set(null);
    this.progress.set(0);
    this.dialogOpen.set(true);
    this.api.uploadWithProgress(this.kind(), file).subscribe({
      next: event => {
        if (event.type === HttpEventType.UploadProgress && event.total) this.progress.set(Math.round(100 * event.loaded / event.total));
        else if (event.type === HttpEventType.Response && event.body) {
          this.result.set(event.body);
          this.file.set(null);
          this.busy.set(false);
          if (event.body.succeeded) this.imported.emit();
        }
      },
      error: (response: HttpErrorResponse) => {
        this.busy.set(false);
        if (Array.isArray(response.error?.errors)) this.result.set(response.error);
        else { this.error.set(response.error?.error ?? 'No se pudo completar la carga.'); this.dialogOpen.set(false); }
      },
    });
  }

  closeDialog(): void {
    if (this.busy()) return;
    this.dialogOpen.set(false);
  }

  /** Filas rechazadas (para la vista previa del resumen). */
  rejected(): { rowNumber: number; id: string | null; box: string | null; reason: string }[] {
    const report = this.result();
    if (!report) return [];
    if (report.rows?.length) return report.rows.filter(row => row.status === 'Rechazado').map(row => ({ rowNumber: row.rowNumber, id: row.id, box: row.box ?? null, reason: row.reason }));
    return report.errors.map(item => ({ rowNumber: item.rowNumber, id: item.id, box: null, reason: item.message }));
  }

  /** Reporte CSV (UTF-8 con BOM, separador «;» para Excel en español) de las filas cargadas y rechazadas. */
  downloadReport(): void {
    const report = this.result();
    if (!report) return;
    const rows = report.rows?.length ? report.rows
      : report.errors.map(item => ({ rowNumber: item.rowNumber, id: item.id, box: null as string | null, status: 'Rechazado' as const, reason: item.message }));
    if (!rows.length) return;
    const cell = (value: unknown) => `"${String(value ?? '').replace(/"/g, '""')}"`;
    const lines = [['Fila', 'ID', 'Caja', 'Estado', 'Motivo'].map(cell).join(';'),
      ...rows.map(row => [row.rowNumber, row.id, row.box, row.status, row.reason].map(cell).join(';'))];
    const url = URL.createObjectURL(new Blob(['\ufeff' + lines.join('\r\n')], { type: 'text/csv;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = `reporte-carga-${(this.result()?.kind ?? this.kind()).toLowerCase()}-${new Date().toISOString().slice(0, 10)}.csv`;
    link.click();
    URL.revokeObjectURL(url);
  }

  downloadTemplate(kind: 'inventory' | 'observations'): void {
    const loading = kind === 'inventory' ? this.inventoryTemplateLoading : this.notesTemplateLoading;
    if (loading()) return;
    this.error.set('');
    loading.set(true);
    this.api.template(kind).subscribe({
      next: blob => {
        loading.set(false);
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = `plantilla-${kind === 'inventory' ? 'inventario' : 'observaciones'}.xlsx`;
        link.click();
        URL.revokeObjectURL(url);
      },
      error: () => { loading.set(false); this.error.set('No se pudo descargar la plantilla. Inténtalo de nuevo.'); },
    });
  }
}
