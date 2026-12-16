import { Component, computed, input } from '@angular/core';

export type BadgeKind =
  | 'pending' | 'open' | 'in-progress' | 'completed' | 'empty'
  | 'tiff' | 'blocked' | 'low-dpi' | 'dpi-approved' | 'unknown-dpi' | 'neutral' | 'info';

const labels: Record<BadgeKind, string> = {
  pending: 'Pendiente', open: 'Abierta', 'in-progress': 'En proceso', completed: 'Finalizada', empty: 'Sin anexos',
  tiff: 'TIFF bloqueado', blocked: 'Formato bloqueado', 'low-dpi': 'DPI bajo', 'dpi-approved': 'DPI aprobado',
  'unknown-dpi': 'DPI no detectado', neutral: '', info: '',
};

const tones: Record<BadgeKind, string> = {
  pending: 'neutral', open: 'info', 'in-progress': 'progress', completed: 'success', empty: 'warning',
  tiff: 'danger', blocked: 'danger', 'low-dpi': 'warning', 'dpi-approved': 'success',
  'unknown-dpi': 'neutral', neutral: 'neutral', info: 'info',
};

/** Consistent state/alert pill. Box states: Pendiente, Abierta, En proceso, Finalizada. */
@Component({
  selector: 'app-status-badge',
  standalone: true,
  template: `<span class="badge" [attr.data-tone]="tone()" [attr.title]="hint() || null"><span class="badge-dot" aria-hidden="true"></span>{{ text() }}</span>`,
  host: { class: 'status-badge-host' },
})
export class StatusBadgeComponent {
  readonly kind = input.required<BadgeKind | string>();
  readonly label = input<string | null>(null);
  readonly hint = input<string | null>(null);
  readonly text = computed(() => this.label() || labels[this.kind() as BadgeKind] || String(this.kind()));
  readonly tone = computed(() => tones[this.kind() as BadgeKind] ?? 'neutral');
}
