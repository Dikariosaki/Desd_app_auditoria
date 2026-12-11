import { Component, computed, input } from '@angular/core';

/** Placeholder while data loads: table rows, KPI cards or text lines. */
@Component({
  selector: 'app-skeleton',
  standalone: true,
  template: `
    <div class="skeleton-block" [attr.data-variant]="variant()" role="status" aria-live="polite">
      <span class="visually-hidden">{{ label() }}</span>
      @for (row of rowList(); track row) {
        <div class="skeleton-row" aria-hidden="true">
          @for (column of columnList(); track column) { <span class="skeleton"></span> }
        </div>
      }
    </div>
  `,
})
export class SkeletonComponent {
  readonly rows = input(4);
  readonly columns = input(5);
  readonly variant = input<'table' | 'cards' | 'lines'>('table');
  readonly label = input('Cargando…');
  readonly rowList = computed(() => Array.from({ length: this.rows() }, (_, index) => index));
  readonly columnList = computed(() => Array.from({ length: this.columns() }, (_, index) => index));
}
