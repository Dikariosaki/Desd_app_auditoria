import { Component, computed, input } from '@angular/core';
import { formatDate, formatTime } from '../../../shared/format';

export interface TimelineStep { label: string; at: string | null; user: string | null; }

/** Horizontal milestones: Asignada → Abierta → Inicio procesamiento → Finalizada. */
@Component({
  selector: 'app-box-timeline',
  standalone: true,
  template: `
    <ol class="timeline" aria-label="Línea de tiempo de la caja">
      @for (step of steps(); track step.label; let index = $index) {
        <li [class.is-done]="!!step.at" [class.is-current]="index === currentIndex()" [attr.aria-current]="index === currentIndex() ? 'step' : null">
          <span class="timeline-dot" aria-hidden="true">{{ step.at ? '✓' : '' }}</span>
          <span class="timeline-label">{{ step.label }}</span>
          @if (step.at) {
            <span class="timeline-meta num">{{ date(step.at) }} · {{ time(step.at) }}</span>
            <span class="timeline-meta">{{ step.user || 'Usuario no registrado' }}</span>
          } @else {
            <span class="timeline-meta">Pendiente</span>
          }
        </li>
      }
    </ol>
  `,
})
export class BoxTimelineComponent {
  readonly steps = input.required<TimelineStep[]>();
  readonly currentIndex = computed(() => {
    const steps = this.steps();
    const next = steps.findIndex(step => !step.at);
    return next === -1 ? steps.length - 1 : next;
  });
  readonly date = (value: string) => formatDate(value);
  readonly time = (value: string) => formatTime(value);
}
