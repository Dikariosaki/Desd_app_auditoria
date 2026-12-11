import { CommonModule } from '@angular/common';
import { Component, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { ApiService } from '../../core/api.service';
import { ImportSummary } from '../../core/models';

@Component({
  selector: 'app-import-center',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './import-center.component.html',
  styleUrl: './import-center.component.scss',
})
export class ImportCenterComponent {
  private readonly api = inject(ApiService);
  readonly kind = input<'inventory' | 'observations'>('observations');
  readonly imported = output<void>();
  readonly file = signal<File | null>(null);
  readonly result = signal<ImportSummary | null>(null);
  readonly error = signal('');
  readonly busy = signal(false);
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
    this.api.upload(this.kind(), file).subscribe({
      next: summary => {
        this.result.set(summary);
        this.file.set(null);
        this.busy.set(false);
        if (summary.succeeded) this.imported.emit();
      },
      error: (response: HttpErrorResponse) => {
        this.busy.set(false);
        if (Array.isArray(response.error?.errors)) this.result.set(response.error);
        else this.error.set(response.error?.error ?? 'No se pudo completar la carga.');
      },
    });
  }

  /** Reporte CSV (UTF-8 con BOM, separador «;» para Excel en español) de las filas cargadas y rechazadas. */
  downloadReport(): void {
    const rows = this.result()?.rows;
    if (!rows?.length) return;
    const cell = (value: unknown) => `"${String(value ?? '').replace(/"/g, '""')}"`;
    const lines = [['Fila', 'ID', 'Estado', 'Motivo'].map(cell).join(';'),
      ...rows.map(row => [row.rowNumber, row.id, row.status, row.reason].map(cell).join(';'))];
    const url = URL.createObjectURL(new Blob(['\ufeff' + lines.join('\r\n')], { type: 'text/csv;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = `reporte-carga-${this.kind()}-${new Date().toISOString().slice(0, 10)}.csv`;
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
