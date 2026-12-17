import { Component, inject, input, signal } from '@angular/core';
import { finalize } from 'rxjs';
import { ApiService } from '../core/api.service';
import { ToastService } from './toast.service';

/** Descarga el Excel por página de una caja finalizada. */
@Component({
  selector: 'app-box-excel-button',
  standalone: true,
  template: `<button type="button" class="btn btn-secondary btn-sm" [disabled]="busy()" (click)="download()"
    [attr.aria-label]="'Descargar Excel de la caja ' + boxCode()">{{ busy() ? 'Generando…' : '⭳ Excel' }}</button>`,
})
export class BoxExcelButtonComponent {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  readonly boxCode = input.required<string>();
  readonly busy = signal(false);

  download(): void {
    const box = this.boxCode();
    this.busy.set(true);
    this.api.downloadBoxPageReport(box).pipe(finalize(() => this.busy.set(false))).subscribe({
      next: file => {
        const url = URL.createObjectURL(file);
        const link = document.createElement('a');
        link.href = url;
        link.download = `reporte_${box}.xlsx`;
        link.click();
        URL.revokeObjectURL(url);
      },
      error: () => this.toast.error('No se pudo generar el Excel', `Inténtalo de nuevo con la caja ${box}.`),
    });
  }
}
