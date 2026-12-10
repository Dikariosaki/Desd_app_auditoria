import { Component, ElementRef, effect, input, output, viewChild } from '@angular/core';

let modalSequence = 0;

/** Native <dialog> wrapper with header, scrollable body and footer slot ([modal-footer]). */
@Component({
  selector: 'app-modal',
  standalone: true,
  template: `
    <dialog #dialog class="app-modal" [class.app-modal--wide]="wide()" [attr.aria-labelledby]="titleId"
      (cancel)="onCancel($event)" (click)="onBackdrop($event)">
      <div class="modal-header">
        <div><h2 [id]="titleId">{{ title() }}</h2>@if (subtitle()) { <p>{{ subtitle() }}</p> }</div>
        <button type="button" class="icon-btn" aria-label="Cerrar" [disabled]="busy()" (click)="closed.emit()">×</button>
      </div>
      <div class="modal-body"><ng-content /></div>
      <div class="modal-footer"><ng-content select="[modal-footer]" /></div>
    </dialog>
  `,
})
export class ModalComponent {
  readonly open = input(false);
  readonly title = input.required<string>();
  readonly subtitle = input('');
  readonly wide = input(false);
  readonly busy = input(false);
  readonly closed = output<void>();
  readonly titleId = `modal-title-${++modalSequence}`;
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  constructor() {
    effect(() => {
      const dialog = this.dialog().nativeElement;
      if (this.open() && !dialog.open) {
        if (typeof dialog.showModal === 'function') dialog.showModal(); else dialog.setAttribute('open', '');
      } else if (!this.open() && dialog.open) {
        if (typeof dialog.close === 'function') dialog.close(); else dialog.removeAttribute('open');
      }
    });
  }

  onCancel(event: Event): void {
    event.preventDefault();
    if (!this.busy()) this.closed.emit();
  }

  onBackdrop(event: MouseEvent): void {
    if (event.target !== event.currentTarget || this.busy()) return;
    const bounds = (event.currentTarget as HTMLElement).getBoundingClientRect();
    if (event.clientX < bounds.left || event.clientX > bounds.right || event.clientY < bounds.top || event.clientY > bounds.bottom) {
      this.closed.emit();
    }
  }
}
