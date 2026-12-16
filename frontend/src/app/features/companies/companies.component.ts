import { ToastService } from '../../shared/toast.service';
import { CommonModule } from '@angular/common';
import { Component, ElementRef, ViewChild, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { Company, CompanySettings, UserAccount } from '../../core/models';

@Component({
  selector: 'app-companies',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink],
  templateUrl: './companies.component.html',
})
export class CompaniesComponent {
  @ViewChild('formDialog', { static: true }) private formDialog?: ElementRef<HTMLDialogElement>;
  readonly formOpen = signal(false);
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  readonly companies = signal<Company[]>([]);
  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly busyCompanyId = signal<number | null>(null);
  readonly editing = signal<Company | null>(null);
  readonly error = signal('');
  readonly message = signal('');
  name = '';
  productName = '';
  description = '';
  confidence: number | null = 60;
  minDpi: number | null = null;
  clienteUserId: number | null = null;
  active = true;
  readonly users = signal<UserAccount[]>([]);

  constructor() {
    this.load();
    this.api.users().subscribe({ next: rows => this.users.set(rows.filter(user => user.isActive && !user.isSuperAdmin)), error: () => undefined });
  }

  clientName(id: number | null | undefined): string {
    return id == null ? '—' : this.users().find(user => user.id === id)?.username ?? `ID ${id}`;
  }

  load(): void {
    if (this.saving()) return;
    this.loading.set(true);
    this.error.set('');
    this.api.companies().subscribe({
      next: rows => { this.companies.set(rows); this.loading.set(false); },
      error: error => { this.loading.set(false); this.fail(error); },
    });
  }

  create(): void {
    this.reset();
    this.openForm();
  }

  edit(company: Company): void {
    this.editing.set(company);
    this.name = company.nombre;
    this.productName = company.nombreProducto ?? '';
    this.description = company.descripcion ?? '';
    this.confidence = company.nivelConfianza;
    this.minDpi = company.minDpi;
    this.clienteUserId = company.clienteUserId ?? null;
    this.active = company.isActive;
    this.error.set('');
    this.message.set('');
    this.openForm();
  }

  closeForm(): void {
    if (this.saving()) return;
    this.formDialog?.nativeElement.close?.();
    this.formClosed();
  }

  formClosed(): void {
    this.formOpen.set(false);
    this.reset();
  }

  private openForm(): void {
    this.formOpen.set(true);
    const dialog = this.formDialog?.nativeElement;
    if (dialog && !dialog.open) dialog.showModal?.();
  }

  reset(): void {
    this.editing.set(null);
    this.name = '';
    this.productName = '';
    this.description = '';
    this.confidence = 60;
    this.minDpi = null;
    this.clienteUserId = null;
    this.active = true;
    this.error.set('');
  }

  save(): void {
    const nombre = this.name.trim();
    const nivelConfianza = this.confidence;
    if (this.saving() || this.loading() || !nombre || nivelConfianza === null
      || !Number.isInteger(nivelConfianza) || nivelConfianza < 0 || nivelConfianza > 100) return;
    const editing = this.editing();
    const input: CompanySettings = {
      nombre,
      nombreProducto: this.productName.trim() || null,
      descripcion: this.description.trim() || null,
      nivelConfianza,
      minDpi: this.minDpi === null || this.minDpi === 0 ? null : this.minDpi,
      clienteUserId: this.clienteUserId,
      isActive: this.active,
    };
    this.saving.set(true);
    this.error.set('');
    this.message.set('');
    const request = editing ? this.api.updateCompany(editing.id, input) : this.api.createCompany(input);
    request.subscribe({
      next: company => {
        this.companies.update(rows => [...rows.filter(row => row.id !== company.id), company]
          .sort((a, b) => a.nombre.localeCompare(b.nombre, 'es')));
        this.toast.success(editing ? `Cambios guardados para ${company.nombre}.` : `Empresa ${company.nombre} creada.`);
        this.saving.set(false);
        this.closeForm();
      },
      error: error => { this.saving.set(false); this.fail(error); },
    });
  }

  toggle(company: Company): void {
    if (this.busyCompanyId()) return;
    this.busyCompanyId.set(company.id);
    this.api.updateCompany(company.id, { ...company, isActive: !company.isActive }).subscribe({
      next: saved => {
        this.companies.update(rows => rows.map(row => row.id === saved.id ? saved : row));
        this.toast.success(`Empresa ${saved.isActive ? 'activada' : 'desactivada'}.`);
        this.busyCompanyId.set(null);
      },
      error: error => { this.busyCompanyId.set(null); this.fail(error); },
    });
  }

  enter(company: Company): void {
    if (!company.isActive || this.busyCompanyId()) return;
    this.busyCompanyId.set(company.id);
    this.auth.enterCompany(company.id).subscribe({
      next: () => { void this.router.navigateByUrl('/produccion'); },
      error: error => { this.busyCompanyId.set(null); this.fail(error); },
    });
  }

  private fail(error: HttpErrorResponse): void {
    this.error.set(error.error?.error ?? 'No fue posible guardar o cargar la información.');
  }
}
