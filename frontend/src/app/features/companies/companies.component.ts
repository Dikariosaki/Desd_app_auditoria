import { CommonModule } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { Company } from '../../core/models';

@Component({
  selector: 'app-companies',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink],
  templateUrl: './companies.component.html',
  styleUrl: './companies.component.scss',
})
export class CompaniesComponent {
  private readonly api = inject(ApiService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  readonly companies = signal<Company[]>([]);
  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly busyCompanyId = signal<number | null>(null);
  readonly editing = signal<number | null>(null);
  readonly error = signal('');
  readonly message = signal('');
  name = '';
  editedName = '';

  constructor() { this.load(); }

  load(): void {
    this.loading.set(true);
    this.error.set('');
    this.api.companies().subscribe({
      next: rows => { this.companies.set(rows); this.loading.set(false); },
      error: error => { this.loading.set(false); this.fail(error); },
    });
  }

  create(): void {
    if (this.saving()) return;
    this.saving.set(true);
    this.error.set('');
    this.message.set('');
    this.api.createCompany({ nombre: this.name.trim() }).subscribe({
      next: company => {
        this.companies.update(rows => [...rows, company].sort((a, b) => a.nombre.localeCompare(b.nombre, 'es')));
        this.name = '';
        this.message.set(`Empresa ${company.nombre} creada.`);
        this.saving.set(false);
      },
      error: error => { this.saving.set(false); this.fail(error); },
    });
  }

  edit(company: Company): void {
    this.editing.set(company.id);
    this.editedName = company.nombre;
    this.error.set('');
  }

  save(company: Company): void {
    if (this.busyCompanyId()) return;
    this.busyCompanyId.set(company.id);
    this.api.updateCompany(company.id, { nombre: this.editedName.trim(), isActive: company.isActive }).subscribe({
      next: saved => {
        this.companies.update(rows => rows.map(row => row.id === saved.id ? saved : row));
        this.editing.set(null);
        this.message.set('Empresa actualizada.');
        this.busyCompanyId.set(null);
      },
      error: error => { this.busyCompanyId.set(null); this.fail(error); },
    });
  }

  toggle(company: Company): void {
    if (this.busyCompanyId()) return;
    this.busyCompanyId.set(company.id);
    this.api.updateCompany(company.id, { nombre: company.nombre, isActive: !company.isActive }).subscribe({
      next: saved => {
        this.companies.update(rows => rows.map(row => row.id === saved.id ? saved : row));
        this.message.set(`Empresa ${saved.isActive ? 'activada' : 'desactivada'}.`);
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
