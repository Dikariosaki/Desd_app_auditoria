import { Component, ElementRef, effect, inject, viewChild } from '@angular/core';
import { ToastService } from './toast.service';

@Component({
  selector: 'app-toast-container',
  standalone: true,
  template: `
    <div class="toast-stack" aria-live="polite" aria-atomic="false">
      @for (toast of toasts.toasts(); track toast.id) {
        <div class="toast" [attr.data-kind]="toast.kind" [attr.role]="toast.kind === 'error' ? 'alert' : 'status'">
          <span class="toast-icon" aria-hidden="true">{{ icon(toast.kind) }}</span>
          <div class="toast-body"><strong>{{ toast.title }}</strong>@if (toast.detail) { <span>{{ toast.detail }}</span> }</div>
          <button type="button" class="toast-close" aria-label="Cerrar notificación" (click)="toasts.dismiss(toast.id)">×</button>
        </div>
      }
    </div>
    <dialog #confirmDialog class="app-modal confirm-modal" aria-labelledby="confirm-title" aria-describedby="confirm-message"
      (cancel)="$event.preventDefault(); toasts.resolveConfirm(false)">
      @if (toasts.pendingConfirm(); as request) {
        <div class="modal-header"><h2 id="confirm-title">{{ request.title }}</h2></div>
        <div class="modal-body"><p id="confirm-message">{{ request.message }}</p></div>
        <div class="modal-footer">
          <button type="button" class="btn btn-secondary" (click)="toasts.resolveConfirm(false)">{{ request.cancelLabel || 'Cancelar' }}</button>
          <button type="button" class="btn" [class.btn-primary]="request.tone !== 'danger'" [class.btn-danger]="request.tone === 'danger'"
            autofocus (click)="toasts.resolveConfirm(true)">{{ request.confirmLabel || 'Confirmar' }}</button>
        </div>
      }
    </dialog>
  `,
})
export class ToastContainerComponent {
  readonly toasts = inject(ToastService);
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('confirmDialog');

  constructor() {
    effect(() => {
      const dialog = this.dialog().nativeElement;
      const open = !!this.toasts.pendingConfirm();
      if (open && !dialog.open) {
        if (typeof dialog.showModal === 'function') dialog.showModal(); else dialog.setAttribute('open', '');
      } else if (!open && dialog.open) {
        if (typeof dialog.close === 'function') dialog.close(); else dialog.removeAttribute('open');
      }
    });
  }

  icon(kind: string): string {
    return kind === 'success' ? '✓' : kind === 'error' ? '!' : kind === 'warning' ? '!' : 'i';
  }
}
