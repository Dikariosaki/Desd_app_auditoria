import { Component, computed, DestroyRef, inject, OnInit, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { finalize } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { errorText } from '../../shared/format';
import { SkeletonComponent } from '../../shared/skeleton.component';
import { ToastService } from '../../shared/toast.service';

/** Company-level quality settings for the company Admin (minimum DPI that blocks closing boxes in Quality). */
@Component({
  selector: 'app-company-settings',
  standalone: true,
  imports: [FormsModule, SkeletonComponent],
  styles: [`
    :host { display: block; grid-column: 1 / -1; }
    .settings-inline { display: flex; flex-wrap: wrap; align-items: center; gap: .5rem; }
    .settings-inline input { inline-size: 8rem; min-block-size: 2.2rem; padding: .25rem .55rem; }
    .field-help { display: block; max-inline-size: 48rem; }
  `],
  template: `
    <section class="card company-settings" aria-labelledby="company-settings-title">
      <header class="card-head">
        <div>
          <h3 id="company-settings-title">Configuración de calidad</h3>
          <p class="card-sub">Aplica a todas las cajas de {{ companyName() || 'el producto activo' }}.</p>
        </div>
      </header>
      @if (loading()) {
        <app-skeleton variant="lines" [rows]="2" [columns]="1" label="Cargando configuración…" />
      } @else if (loadError()) {
        <div class="inline-alert inline-alert--danger" role="alert"><span>{{ loadError() }}</span>
          <button type="button" class="btn btn-secondary btn-sm" (click)="load()">Reintentar</button></div>
      } @else {
        <form class="settings-form" (ngSubmit)="save()">
          <div class="form-row">
            <label for="settings-min-dpi">DPI mínimo permitido</label>
            <div class="settings-inline">
              <input id="settings-min-dpi" name="minDpi" type="number" inputmode="numeric" min="0" max="2400" step="1" class="num"
                [(ngModel)]="minDpi" [disabled]="saving()" aria-describedby="settings-min-dpi-help" [attr.aria-invalid]="invalid() ? 'true' : null">
              <span class="muted small">DPI</span>
              <button type="submit" class="btn btn-primary btn-sm" [class.is-loading]="saving()" [disabled]="saving() || invalid() || !dirty()">Guardar</button>
            </div>
            <p id="settings-min-dpi-help" class="field-help" [class.field-help--error]="invalid()">
              @if (invalid()) { Escribe un número entero entre 0 y 2400. }
              @else { En Calidad, una caja no se puede finalizar si alguno de sus expedientes tiene una resolución menor a este valor, salvo que el líder operativo apruebe una excepción. Vacío o 0 desactiva la validación. }
            </p>
          </div>
        </form>
      }
    </section>
  `,
})
export class CompanySettingsComponent implements OnInit {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly auth = inject(AuthService);
  readonly companyName = computed(() => this.auth.empresa()?.nombre ?? '');
  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly loadError = signal('');
  private saved: number | null = null;
  minDpi: number | null = null;

  ngOnInit(): void { this.load(); }

  load(): void {
    this.loading.set(true);
    this.loadError.set('');
    this.api.companyQualitySettings().pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.loading.set(false))).subscribe({
      next: settings => { this.saved = settings?.minDpi ?? null; this.minDpi = this.saved; },
      error: error => this.loadError.set(errorText(error, 'No fue posible consultar la configuración del producto.')),
    });
  }

  normalized(): number | null {
    return this.minDpi === null || (this.minDpi as unknown) === '' || Number(this.minDpi) === 0 ? null : Number(this.minDpi);
  }

  invalid(): boolean {
    const value = this.normalized();
    return value !== null && (!Number.isInteger(value) || value < 0 || value > 2400);
  }

  dirty(): boolean { return this.normalized() !== this.saved; }

  save(): void {
    if (this.saving() || this.invalid() || !this.dirty()) return;
    this.saving.set(true);
    const minDpi = this.normalized();
    this.api.saveCompanyQualitySettings({ minDpi }).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.saving.set(false))).subscribe({
      next: settings => {
        this.saved = settings?.minDpi ?? minDpi;
        this.minDpi = this.saved;
        this.toast.success('Configuración guardada', this.saved ? `DPI mínimo: ${this.saved}.` : 'La validación de DPI quedó desactivada.');
      },
      error: error => this.toast.error('No se pudo guardar la configuración', errorText(error, 'Intenta de nuevo.')),
    });
  }
}
