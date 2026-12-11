import { Component, input, output } from '@angular/core';

/** Empty result with a short explanation and an optional suggested action. */
@Component({
  selector: 'app-empty-state',
  standalone: true,
  template: `
    <div class="empty-block" role="status">
      <span class="empty-icon" aria-hidden="true">{{ icon() }}</span>
      <strong>{{ title() }}</strong>
      @if (text()) { <p>{{ text() }}</p> }
      @if (actionLabel()) { <button type="button" class="btn btn-secondary btn-sm" (click)="action.emit()">{{ actionLabel() }}</button> }
    </div>
  `,
})
export class EmptyStateComponent {
  readonly title = input.required<string>();
  readonly text = input<string>('');
  readonly icon = input<string>('○');
  readonly actionLabel = input<string>('');
  readonly action = output<void>();
}
