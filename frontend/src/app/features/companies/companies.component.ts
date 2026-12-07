import { CommonModule } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { ApiService } from '../../core/api.service';
import { Company } from '../../core/models';

@Component({
  selector: 'app-companies',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './companies.component.html',
  styleUrl: './companies.component.scss',
})
export class CompaniesComponent {
  private readonly api = inject(ApiService);
  readonly companies = signal<Company[]>([]);
  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly error = signal('');
  readonly message = signal('');
  code = '';
  name = '';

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
    this.api.createCompany({ codigo: this.code.trim(), nombre: this.name.trim() }).subscribe({
      next: company => {
        this.companies.update(rows => [...rows, company].sort((a, b) => a.nombre.localeCompare(b.nombre, 'es')));
        this.code = '';
        this.name = '';
        this.message.set(`Empresa ${company.nombre} creada. Ya aparecerá en la selección de tenant del superadmin.`);
        this.saving.set(false);
      },
      error: error => { this.saving.set(false); this.fail(error); },
    });
  }

  private fail(error: HttpErrorResponse): void {
    this.error.set(error.error?.error ?? 'No fue posible guardar o cargar las empresas.');
  }
}
