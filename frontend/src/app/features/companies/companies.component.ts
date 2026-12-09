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
  editing: Company | null = null;
  name = '';
  productName = '';
  description = '';
  confidence: number | null = 60;
  active = true;

  constructor() { this.load(); }

  load(): void {
    if (this.saving()) return;
    this.loading.set(true);
    this.error.set('');
    this.api.companies().subscribe({
      next: rows => { this.companies.set(rows); this.loading.set(false); },
      error: error => { this.loading.set(false); this.fail(error); },
    });
  }

  edit(company: Company): void {
    this.editing = company;
    this.name = company.nombre;
    this.productName = company.nombreProducto ?? '';
    this.description = company.descripcion ?? '';
    this.confidence = company.nivelConfianza;
    this.active = company.isActive;
    this.error.set('');
    this.message.set('');
  }

  reset(): void {
    this.editing = null;
    this.name = '';
    this.productName = '';
    this.description = '';
    this.confidence = 60;
    this.active = true;
    this.error.set('');
  }

  save(): void {
    const nombre = this.name.trim();
    const nivelConfianza = this.confidence;
    if (this.saving() || this.loading() || !nombre || nivelConfianza === null
      || !Number.isInteger(nivelConfianza) || nivelConfianza < 0 || nivelConfianza > 100) return;

    const editing = this.editing;
    const input = {
      nombre,
      nombreProducto: this.productName.trim() || null,
      descripcion: this.description.trim() || null,
      nivelConfianza,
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
        this.reset();
        this.message.set(editing ? `Cambios guardados para ${company.nombre}.` : `Empresa ${company.nombre} creada.`);
        this.saving.set(false);
      },
      error: error => { this.saving.set(false); this.fail(error); },
    });
  }

  private fail(error: HttpErrorResponse): void {
    this.error.set(error.error?.error ?? 'No fue posible guardar o cargar las empresas.');
  }
}
