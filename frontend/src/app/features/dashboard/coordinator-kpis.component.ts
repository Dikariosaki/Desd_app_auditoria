import { Component, computed, input } from '@angular/core';
import { CoordinatorDashboardMetrics } from '../../core/models';
import { formatNumber, percent } from '../../shared/format';
import { SkeletonComponent } from '../../shared/skeleton.component';

/** Two compact KPI blocks: boxes (with progress) and files/pages. */
@Component({
  selector: 'app-coordinator-kpis',
  standalone: true,
  imports: [SkeletonComponent],
  template: `
    @if (metrics(); as m) {
      <div class="kpi-blocks">
        <section class="kpi-block" aria-labelledby="kpi-boxes-title">
          <header class="kpi-block-head">
            <h2 id="kpi-boxes-title">Cajas</h2>
            <span class="kpi-percent num">{{ boxesPercent() }} %</span>
          </header>
          <div class="progress-bar" role="progressbar" aria-label="Avance de cajas" aria-valuemin="0" aria-valuemax="100" [attr.aria-valuenow]="boxesPercent()">
            <span [style.width.%]="boxesPercent()"></span>
          </div>
          <dl class="kpi-row">
            <div><dt>Total</dt><dd class="num">{{ n(m.totalBoxes) }}</dd></div>
            <div class="kpi--success"><dt>Realizadas</dt><dd class="num">{{ n(m.completedBoxes) }}</dd></div>
            <div class="kpi--warning"><dt>Pendientes</dt><dd class="num">{{ n(m.pendingBoxes) }}</dd></div>
          </dl>
        </section>
        <section class="kpi-block" aria-labelledby="kpi-files-title">
          <header class="kpi-block-head">
            <h2 id="kpi-files-title">Expedientes y páginas</h2>
            <span class="kpi-percent num">{{ filesPercent() }} %</span>
          </header>
          <div class="progress-bar" role="progressbar" aria-label="Avance de expedientes" aria-valuemin="0" aria-valuemax="100" [attr.aria-valuenow]="filesPercent()">
            <span [style.width.%]="filesPercent()"></span>
          </div>
          <dl class="kpi-row">
            <div><dt>Expedientes</dt><dd class="num">{{ n(m.totalFiles) }}</dd></div>
            <div class="kpi--success"><dt>Procesados</dt><dd class="num">{{ n(m.processedFiles) }}</dd></div>
            <div class="kpi--warning"><dt>Pendientes</dt><dd class="num">{{ n(m.pendingFiles) }}</dd></div>
            <div><dt>Páginas proc. / total</dt><dd class="num">{{ n(m.processedPages) }}<small> / {{ n(m.totalPages) }}</small></dd></div>
          </dl>
          @if (m.externallyCompletedFiles) {
            <p class="kpi-note">{{ n(m.externallyCompletedFiles) }} expedientes se completaron fuera del flujo de calidad.</p>
          }
        </section>
      </div>
    } @else if (loading()) {
      <app-skeleton variant="cards" [rows]="1" [columns]="2" label="Cargando indicadores…" />
    }
  `,
})
export class CoordinatorKpisComponent {
  readonly metrics = input<CoordinatorDashboardMetrics | null>(null);
  readonly loading = input(false);
  readonly n = formatNumber;
  readonly boxesPercent = computed(() => percent(this.metrics()?.completedBoxes, this.metrics()?.totalBoxes));
  readonly filesPercent = computed(() => percent(this.metrics()?.processedFiles, this.metrics()?.totalFiles));
}
