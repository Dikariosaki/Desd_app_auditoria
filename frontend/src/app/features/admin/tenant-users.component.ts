import { CommonModule } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { ApiService } from '../../core/api.service';
import { Company, UserAccount } from '../../core/models';

@Component({
  selector: 'app-tenant-users',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink],
  templateUrl: './tenant-users.component.html',
  styleUrl: './tenant-users.component.scss',
})
export class TenantUsersComponent {
  private readonly api = inject(ApiService);
  private readonly route = inject(ActivatedRoute);
  readonly empresaId = Number(this.route.snapshot.paramMap.get('empresaId'));
  readonly company = signal<Company | null>(null);
  readonly users = signal<UserAccount[]>([]);
  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly savingUserId = signal<number | null>(null);
  readonly editingUserId = signal<number | null>(null);
  readonly error = signal('');
  readonly message = signal('');
  username = '';
  password = '';
  role = 'user';
  editUsername = '';
  editPassword = '';
  editRole = 'user';
  editIsActive = true;

  constructor() {
    if (!Number.isInteger(this.empresaId) || this.empresaId <= 0) {
      this.loading.set(false);
      this.error.set('La empresa seleccionada no es válida.');
      return;
    }
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set('');
    this.api.companies().subscribe({
      next: companies => {
        this.company.set(companies.find(company => company.id === this.empresaId) ?? null);
        if (!this.company()) {
          this.loading.set(false);
          this.error.set('No se encontró la empresa.');
          return;
        }
        this.api.tenantUsers(this.empresaId).subscribe({
          next: users => { this.users.set(users); this.loading.set(false); },
          error: error => { this.loading.set(false); this.fail(error); },
        });
      },
      error: error => { this.loading.set(false); this.fail(error); },
    });
  }

  create(): void {
    if (this.saving()) return;
    this.saving.set(true);
    this.error.set('');
    this.message.set('');
    this.api.createTenantUser({ username: this.username.trim(), password: this.password, role: this.role, empresaId: this.empresaId }).subscribe({
      next: user => {
        this.users.update(rows => [...rows, user].sort((a, b) => a.username.localeCompare(b.username, 'es')));
        this.username = '';
        this.password = '';
        this.role = 'user';
        this.message.set('Usuario creado y vinculado a la empresa.');
        this.saving.set(false);
      },
      error: error => { this.saving.set(false); this.fail(error); },
    });
  }

  edit(user: UserAccount): void {
    this.editingUserId.set(user.id);
    this.editUsername = user.username;
    this.editRole = user.role.toLowerCase() === 'admin' ? 'admin' : ['encargado', 'manager'].includes(user.role.toLowerCase()) ? 'encargado' : 'user';
    this.editIsActive = user.isActive;
    this.editPassword = '';
    this.error.set('');
  }

  save(user: UserAccount): void {
    if (this.savingUserId()) return;
    this.savingUserId.set(user.id);
    this.error.set('');
    this.api.updateTenantUser(user.id, {
      username: this.editUsername.trim(),
      role: this.editRole,
      isActive: this.editIsActive,
      password: this.editPassword || undefined,
      empresaId: this.empresaId,
    }).subscribe({
      next: saved => {
        this.users.update(rows => rows.map(row => row.id === saved.id ? saved : row));
        this.editingUserId.set(null);
        this.editPassword = '';
        this.message.set('Usuario actualizado.');
        this.savingUserId.set(null);
      },
      error: error => { this.savingUserId.set(null); this.fail(error); },
    });
  }

  roleLabel(role: string): string {
    return role.toLowerCase() === 'admin' ? 'Coordinador de calidad' : 'Usuario de calidad';
  }

  private fail(error: HttpErrorResponse): void {
    this.error.set(error.error?.error ?? 'No fue posible guardar o cargar los usuarios.');
  }
}
