import { CommonModule } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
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
  readonly inventoryFile = signal<File | null>(null);
  readonly notesFile = signal<File | null>(null);
  readonly inventoryResult = signal<ImportSummary | null>(null);
  readonly notesResult = signal<ImportSummary | null>(null);
  readonly inventoryError = signal('');
  readonly notesError = signal('');
  readonly inventoryLoading = signal(false);
  readonly notesLoading = signal(false);
  readonly inventoryTemplateLoading = signal(false);
  readonly notesTemplateLoading = signal(false);

  selectFile(kind: 'inventory' | 'observations', event: Event): void {
    const file = (event.target as HTMLInputElement).files?.[0] ?? null;
    const error = kind === 'inventory' ? this.inventoryError : this.notesError;
    const target = kind === 'inventory' ? this.inventoryFile : this.notesFile;
    error.set('');
    if (file && !file.name.toLowerCase().endsWith('.xlsx')) {
      target.set(null); error.set('Selecciona un libro .xlsx.'); return;
    }
    if (file && file.size > 10 * 1024 * 1024) {
      target.set(null); error.set('El archivo supera el límite de 10 MB.'); return;
    }
    target.set(file);
  }

  upload(kind: 'inventory' | 'observations'): void {
    const file = kind === 'inventory' ? this.inventoryFile() : this.notesFile();
    const loading = kind === 'inventory' ? this.inventoryLoading : this.notesLoading;
    const error = kind === 'inventory' ? this.inventoryError : this.notesError;
    const result = kind === 'inventory' ? this.inventoryResult : this.notesResult;
    if (!file) { error.set('Selecciona un archivo antes de cargarlo.'); return; }
    loading.set(true); error.set(''); result.set(null);
    this.api.upload(kind, file).subscribe({
      next: summary => {
        loading.set(false); result.set(summary);
      },
      error: (response: HttpErrorResponse) => {
        loading.set(false);
        if (response.error?.errors) result.set(response.error as ImportSummary);
        error.set(response.error?.error ?? (response.status === 0 ? 'No se pudo conectar con el servidor.' : 'Revisa las filas marcadas y vuelve a cargar el archivo.'));
      },
    });
  }

  downloadTemplate(kind: 'inventory' | 'observations'): void {
    const loading = kind === 'inventory' ? this.inventoryTemplateLoading : this.notesTemplateLoading;
    if (loading()) return;
    (kind === 'inventory' ? this.inventoryError : this.notesError).set('');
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
      error: () => { loading.set(false); (kind === 'inventory' ? this.inventoryError : this.notesError).set('No se pudo descargar la plantilla. Inténtalo de nuevo.'); },
    });
  }
}
