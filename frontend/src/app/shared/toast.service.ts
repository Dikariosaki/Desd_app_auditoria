import { Injectable, signal } from '@angular/core';

export type ToastKind = 'success' | 'error' | 'info' | 'warning';

export interface Toast {
  id: number;
  kind: ToastKind;
  title: string;
  detail?: string;
}

export interface ConfirmRequest {
  title: string;
  message: string;
  confirmLabel?: string;
  cancelLabel?: string;
  tone?: 'primary' | 'danger';
}

interface PendingConfirm extends ConfirmRequest { resolve: (accepted: boolean) => void; }

/**
 * Transient notifications (replace persistent banners) and an accessible confirm dialog
 * (replaces window.confirm). Rendered by <app-toast-container> in the app shell.
 */
@Injectable({ providedIn: 'root' })
export class ToastService {
  private nextId = 1;
  private readonly timers = new Map<number, ReturnType<typeof setTimeout>>();
  readonly toasts = signal<Toast[]>([]);
  readonly pendingConfirm = signal<PendingConfirm | null>(null);

  success(title: string, detail?: string): void { this.show('success', title, detail); }
  error(title: string, detail?: string): void { this.show('error', title, detail, 8000); }
  info(title: string, detail?: string): void { this.show('info', title, detail); }
  warning(title: string, detail?: string): void { this.show('warning', title, detail, 7000); }

  show(kind: ToastKind, title: string, detail?: string, duration = 4500): void {
    const id = this.nextId++;
    this.toasts.update(list => [...list.slice(-3), { id, kind, title, detail }]);
    this.timers.set(id, setTimeout(() => this.dismiss(id), duration));
  }

  dismiss(id: number): void {
    clearTimeout(this.timers.get(id));
    this.timers.delete(id);
    this.toasts.update(list => list.filter(toast => toast.id !== id));
  }

  confirm(request: ConfirmRequest): Promise<boolean> {
    this.pendingConfirm()?.resolve(false);
    return new Promise(resolve => this.pendingConfirm.set({ ...request, resolve }));
  }

  resolveConfirm(accepted: boolean): void {
    const pending = this.pendingConfirm();
    if (!pending) return;
    this.pendingConfirm.set(null);
    pending.resolve(accepted);
  }
}
