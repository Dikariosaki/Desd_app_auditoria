import { Component, DestroyRef, computed, effect, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { finalize } from 'rxjs';
import { ApiService } from '../core/api.service';
import { QualityFileValidation } from '../core/models';
import { errorText, formatNumber } from './format';
import { ModalComponent } from './modal.component';
import { ToastService } from './toast.service';

/** Coordinator approval of a low-DPI file: detected DPI vs company minimum and a mandatory, audited reason. */
@Component({
  selector: 'app-dpi-exception-dialog',
  standalone: true,
  imports: [FormsModule, ModalComponent],
  template: `
    <app-modal [open]="!!file()" title="Aprobar excepción de DPI" [busy]="busy()" (closed)="close()"
      subtitle="La excepción permite finalizar la caja aunque el expediente esté por debajo del mínimo.">
      @if (file(); as current) {
        <p class="modal-file"><span class="muted">Expediente</span><strong>{{ current.fileName }}</strong><span class="muted">ID {{ recordId() }}</span></p>
        <div class="dpi-compare">
          <div class="dpi-compare-item dpi-compare-item--warning"><span>DPI detectado</span><strong class="num">{{ dpi(current) }}</strong></div>
          <div class="dpi-compare-item"><span>Mínimo del producto</span><strong class="num">{{ current.requiredMinDpi ?? 'Sin mínimo' }}</strong></div>
        </div>
        <form id="dpi-exception-form" (ngSubmit)="save()">
          <label for="dpi-reason">Motivo de la excepción <span class="required" aria-hidden="true">*</span></label>
          <textarea id="dpi-reason" name="reason" rows="4" maxlength="500" required [(ngModel)]="reason" [disabled]="busy()"
            aria-describedby="dpi-reason-help" [attr.aria-invalid]="touched() && !valid() ? 'true' : null"
            placeholder="Ej. Documento original de baja calidad; se verificó legibilidad página por página."></textarea>
          <div id="dpi-reason-help" class="field-help" [class.field-help--error]="touched() && !valid()">
            <span>{{ touched() && !valid() ? 'Escribe entre 5 y 500 caracteres.' : 'Obligatorio, entre 5 y 500 caracteres. Queda registrado en la auditoría.' }}</span>
            <span class="num">{{ length() }}/500</span>
          </div>
        </form>
      }
      <ng-container modal-footer>
        <button type="button" class="btn btn-secondary" [disabled]="busy()" (click)="close()">Cancelar</button>
        <button type="submit" form="dpi-exception-form" class="btn btn-primary" [class.is-loading]="busy()" [disabled]="busy() || !valid()">
          Aprobar excepción
        </button>
      </ng-container>
    </app-modal>
  `,
})
export class DpiExceptionDialogComponent {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  readonly file = input<QualityFileValidation | null>(null);
  /** Expediente (caja + ID) al que se aprueba la excepción; `recordId` es el ID que se muestra. */
  readonly recordKey = input<number | null>(null);
  readonly recordId = input<string>('');
  readonly closed = output<void>();
  readonly saved = output<void>();
  readonly busy = signal(false);
  readonly touched = signal(false);
  private readonly reasonValue = signal('');
  get reason(): string { return this.reasonValue(); }
  set reason(value: string) { this.reasonValue.set(value); this.touched.set(true); }
  readonly length = computed(() => this.reasonValue().trim().length);
  readonly valid = computed(() => this.length() >= 5 && this.length() <= 500);

  constructor() {
    effect(() => {
      if (this.file()) { this.reasonValue.set(''); this.touched.set(false); }
    });
  }

  dpi(file: QualityFileValidation): string {
    if (file.dpiX === null && file.dpiY === null) return 'No detectado';
    return `${formatNumber(file.dpiX)} × ${formatNumber(file.dpiY)}`;
  }

  close(): void { if (!this.busy()) this.closed.emit(); }

  save(): void {
    const file = this.file();
    this.touched.set(true);
    const recordKey = this.recordKey();
    if (!file || !recordKey || !this.valid() || this.busy()) return;
    this.busy.set(true);
    this.api.approveDpiOverride(file.fileId, recordKey, this.reasonValue().trim())
      .pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.busy.set(false)))
      .subscribe({
        next: () => {
          this.toast.success('Excepción de DPI aprobada', file.fileName);
          this.saved.emit();
          this.closed.emit();
        },
        error: error => this.toast.error('No se pudo aprobar la excepción', errorText(error, 'Intenta de nuevo.')),
      });
  }
}
