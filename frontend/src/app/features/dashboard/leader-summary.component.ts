import { Component, computed, input } from '@angular/core';
import { LeaderSummaryRow } from '../../core/models';
import { formatNumber, percent } from '../../shared/format';

type LeaderTotals = Omit<LeaderSummaryRow, 'userId' | 'username' | 'nombre'>;

/** Solo administrador: una tarjeta desplegable por líder operativo (y el total) con sus estadísticas. */
@Component({
  selector: 'app-leader-summary',
  standalone: true,
  // Mismo lenguaje visual de las tarjetas de empresas, en versión compacta.
  styles: `
    .leaders { display: flex; flex-wrap: wrap; align-items: flex-start; gap: 1rem; margin: 0; padding: 0; }
    .leader { flex: 1 1 18rem; max-inline-size: 24rem; border: 1px solid #c4c5d5; border-radius: 1.25rem; background: #fff; box-shadow: 0 1px 2px #0000000d; }
    .leader[open] { flex-basis: 100%; max-inline-size: 100%; }
    summary { display: flex; align-items: center; gap: .75rem; padding: .875rem 1rem; border-radius: inherit; cursor: pointer; list-style: none; }
    summary::-webkit-details-marker { display: none; }
    .mark { display: grid; flex: none; place-items: center; inline-size: 2.75rem; aspect-ratio: 1; border-radius: .875rem; background: #f4f2fc; color: #00288e; font-weight: 700; font-size: 1.125rem; }
    .total .mark { background: #00288e; color: #fff; }
    .identity { display: grid; flex: 1; min-inline-size: 0; overflow-wrap: anywhere; }
    .identity strong { font-size: 1rem; }
    .identity small { color: #444653; }
    .chip { flex: none; padding: .25rem .625rem; border-radius: 999px; background: #ecfdf5; color: #065f46; font-size: .75rem; font-weight: 700; }
    .chevron { flex: none; inline-size: .5rem; block-size: .5rem; border: solid #444653; border-width: 0 2px 2px 0; rotate: 45deg; }
    .leader[open] .chevron { rotate: 225deg; }
    .stats { display: grid; grid-template-columns: repeat(auto-fit, minmax(13rem, 1fr)); gap: .75rem; padding: 0 1rem 1rem; }
    .stat { display: grid; gap: .375rem; padding: 1rem; border-radius: 1rem; background: #f4f2fc; }
    .stat span { color: #444653; font-size: .75rem; font-weight: 600; text-transform: uppercase; letter-spacing: .04em; }
    .stat strong { color: #1a1b22; font-size: 1.5rem; line-height: 1.75rem; }
    .stat strong em { color: #444653; font-size: .875rem; font-style: normal; font-weight: 500; }
    .stat small { color: #444653; }
  `,
  template: `
    <section class="card" aria-labelledby="leaders-title">
      <header class="card-head"><h2 id="leaders-title">Líderes operativos</h2></header>
      @if (cards(); as list) {
        <div class="leaders">
          @for (card of list; track card.id) {
            <details class="leader" [class.total]="card.id === 0">
              <summary>
                <span class="mark" aria-hidden="true">{{ card.mark }}</span>
                <span class="identity"><strong>{{ card.title }}</strong><small>{{ card.subtitle }}</small></span>
                <span class="chip" title="Avance de expedientes">{{ pct(card.stats.expedientesProcesados, card.stats.expedientes) }} %</span>
                <span class="chevron" aria-hidden="true"></span>
              </summary>
              <div class="stats">
                @for (stat of metrics(card.stats); track stat.label) {
                  <div class="stat">
                    <span>{{ stat.label }}</span>
                    <strong>{{ n(stat.done) }} <em>de {{ n(stat.all) }}</em></strong>
                    <div class="progress-bar progress-bar--sm"><span [style.width.%]="pct(stat.done, stat.all)"></span></div>
                    <small>{{ n(stat.all - stat.done) }} pendientes · {{ pct(stat.done, stat.all) }} %</small>
                    @if (stat.note) { <small>{{ stat.note }}</small> }
                  </div>
                }
                <div class="stat">
                  <span>Imágenes totales</span>
                  <strong>{{ n(card.stats.paginasTotal) }}</strong>
                </div>
              </div>
            </details>
          } @empty { <p class="muted">No hay líderes para mostrar.</p> }
        </div>
      } @else if (failed()) {
        <p class="callout callout--danger" role="alert">No fue posible consultar los líderes operativos.</p>
      } @else {
        <p class="muted" role="status">Cargando líderes operativos…</p>
      }
    </section>
  `,
})
export class LeaderSummaryComponent {
  readonly rows = input<LeaderSummaryRow[] | null>(null);
  readonly failed = input(false);
  readonly n = formatNumber;
  readonly pct = percent;

  /** Tarjeta del total (id 0) seguida de una por líder. */
  readonly cards = computed(() => {
    const rows = this.rows();
    if (!rows) return null;
    if (!rows.length) return [];
    const total = rows.reduce<LeaderTotals>((sum, row) => ({
      cajasTotal: sum.cajasTotal + row.cajasTotal,
      cajasRealizadas: sum.cajasRealizadas + row.cajasRealizadas,
      cajasSinAnexos: sum.cajasSinAnexos + row.cajasSinAnexos,
      expedientes: sum.expedientes + row.expedientes,
      expedientesProcesados: sum.expedientesProcesados + row.expedientesProcesados,
      paginasTotal: sum.paginasTotal + row.paginasTotal,
      paginasProcesadas: sum.paginasProcesadas + row.paginasProcesadas,
    }), { cajasTotal: 0, cajasRealizadas: 0, cajasSinAnexos: 0, expedientes: 0, expedientesProcesados: 0, paginasTotal: 0, paginasProcesadas: 0 });
    return [
      { id: 0, mark: 'Σ', title: 'Total', subtitle: `${rows.length} líderes`, stats: total },
      ...rows.map(row => {
        const title = row.nombre || row.username;
        return { id: row.userId, mark: title.slice(0, 1).toUpperCase(), title, subtitle: `${this.n(row.cajasTotal)} cajas`,stats: row as LeaderTotals };
      }),
    ];
  });

  metrics(stats: LeaderTotals) {
    return [
      { label: 'Cajas', done: stats.cajasRealizadas, all: stats.cajasTotal, note: `${this.n(stats.cajasSinAnexos)} sin anexos` },
      { label: 'Expedientes', done: stats.expedientesProcesados, all: stats.expedientes, note: '' },
    ];
  }
}
