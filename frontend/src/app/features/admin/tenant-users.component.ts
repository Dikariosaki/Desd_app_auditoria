import { ToastService } from '../../shared/toast.service';
import { CommonModule } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { catchError, forkJoin, map, of } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { Company, ProjectUser } from '../../core/models';
import { AssignmentExcelDialogComponent } from '../dashboard/assignment-excel-dialog.component';

const roleLabels = {
  global: 'Administrador',
  admin: 'Líder operativo',
  user: 'Digitalizador',
};

@Component({
  selector: 'app-tenant-users',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, AssignmentExcelDialogComponent],
  templateUrl: './tenant-users.component.html',
  styleUrl: './tenant-users.component.scss',
})
export class TenantUsersComponent {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly route = inject(ActivatedRoute);
  private readonly routeEmpresaId = this.route.snapshot.paramMap.get('empresaId');
  readonly empresaId = this.routeEmpresaId === null ? null : Number(this.routeEmpresaId);
  readonly companies = signal<Company[]>([]);
  readonly company = computed(() => this.companies().find(company => company.id === this.empresaId));
  readonly activeCompanies = computed(() => this.companies().filter(company => company.isActive));
  readonly users = signal<ProjectUser[]>([]);
  readonly projectFilter = signal<number | null>(null);
  readonly query = signal('');
  readonly roles = Object.entries(roleLabels);
  readonly roleFilter = signal('');
  readonly pageSize = 20;
  readonly page = signal(1);
  readonly filteredUsers = computed(() => {
    const project = this.projectFilter();
    const query = this.query().trim().toLocaleLowerCase('es');
    const role = this.roleFilter();
    return this.users().filter(user => (project === null || user.empresaId === project)
      && (!query || `${user.username} ${user.firstName ?? ''} ${user.lastName ?? ''}`.toLocaleLowerCase('es').includes(query))
      && (!role || this.roleKey(user) === role));
  });
  readonly pageCount = computed(() => Math.max(1, Math.ceil(this.filteredUsers().length / this.pageSize)));
  readonly currentPage = computed(() => Math.min(this.page(), this.pageCount()));
  readonly pageStart = computed(() => (this.currentPage() - 1) * this.pageSize);
  readonly visibleUsers = computed(() => this.filteredUsers().slice(this.pageStart(), this.pageStart() + this.pageSize));
  readonly loading = signal(true);
  readonly usersLoaded = signal(false);
  readonly companiesLoaded = signal(false);
  readonly saving = signal(false);
  readonly editingUser = signal<ProjectUser | null>(null);
  readonly updating = signal(false);
  readonly error = signal('');
  readonly message = signal('');
  readonly namesExcelOpen = signal(false);
  username = '';
  firstName = '';
  lastName = '';
  password = '';
  role = 'user';
  createEmpresaId = this.empresaId;
  editFirstName = '';
  editLastName = '';
  editUsername = '';
  editPassword = '';
  editRole = 'user';
  editIsActive = true;

  constructor() {
    if (this.empresaId !== null && (!Number.isInteger(this.empresaId) || this.empresaId <= 0)) {
      this.loading.set(false);
      this.error.set('El producto seleccionado no es válido.');
      return;
    }
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set('');
    const empresaId = this.empresaId;
    const users = empresaId === null ? this.api.projectUsers() : this.api.tenantUsers(empresaId)
      .pipe(map(rows => rows.map(user => ({ ...user, empresaId }))));
    forkJoin({
      companies: this.api.companies(),
      users: users.pipe(catchError((error: HttpErrorResponse) => {
        this.fail(error, 'No fue posible cargar el directorio de usuarios. Puedes volver a intentarlo con Actualizar.');
        return of(null);
      })),
    }).subscribe({
      next: result => {
        this.companies.set(result.companies);
        this.companiesLoaded.set(true);
        if (result.users !== null) {
          this.users.set(result.users);
          this.usersLoaded.set(true);
        }
        this.loading.set(false);
        if (empresaId !== null && !this.company()) this.error.set('No se encontró el producto.');
      },
      error: error => { this.loading.set(false); this.fail(error); },
    });
  }

  create(): void {
    const username = this.username.trim();
    const isAdministrator = this.role === 'administrator';
    const empresaId = isAdministrator ? null : this.createEmpresaId;
    if (this.saving() || this.loading()
      || (!isAdministrator && (empresaId === null || !this.activeCompanies().some(company => company.id === empresaId)))
      || !username || this.password.length < 12) return;
    this.saving.set(true);
    this.error.set('');
    this.message.set('');
    this.api.createTenantUser({ username, password: this.password, role: this.role, empresaId: empresaId ?? undefined,
      firstName: this.firstName.trim() || undefined, lastName: this.lastName.trim() || undefined }).subscribe({
      next: user => {
        this.users.update(rows => [...rows, { ...user, empresaId }].sort((a, b) => a.username.localeCompare(b.username, 'es')));
        this.username = '';
        this.firstName = '';
        this.lastName = '';
        this.password = '';
        this.role = 'user';
        this.toast.success(isAdministrator ? 'Administrador creado.' : 'Usuario creado y vinculado al producto.');
        this.saving.set(false);
      },
      error: error => { this.saving.set(false); this.fail(error); },
    });
  }

  edit(user: ProjectUser): void {
    this.editingUser.set(user);
    this.editUsername = user.username;
    this.editFirstName = user.firstName ?? '';
    this.editLastName = user.lastName ?? '';
    this.editRole = ['admin', 'encargado', 'manager'].includes(user.role.toLowerCase()) ? 'admin' : 'user';
    this.editIsActive = user.isActive;
    this.editPassword = '';
    this.error.set('');
    this.message.set('');
  }

  save(user: ProjectUser): void {
    if (this.updating() || user.empresaId === null || user.isSuperAdmin) return;
    this.updating.set(true);
    this.error.set('');
    this.api.updateTenantUser(user.id, {
      username: this.editUsername.trim(),
      role: this.editRole,
      isActive: this.editIsActive,
      password: this.editPassword || undefined,
      empresaId: user.empresaId,
      firstName: this.editFirstName.trim() || null,
      lastName: this.editLastName.trim() || null,
    }).subscribe({
      next: () => {
        this.editingUser.set(null);
        this.editPassword = '';
        this.toast.success('Usuario actualizado.');
        this.updating.set(false);
        this.load();
      },
      error: error => { this.updating.set(false); this.fail(error); },
    });
  }

  roleLabel(user: ProjectUser): string {
    return roleLabels[this.roleKey(user)];
  }

  private roleKey(user: ProjectUser): keyof typeof roleLabels {
    if (user.isSuperAdmin) return 'global';
    const role = user.role.toLowerCase();
    if (role === 'admin') return 'admin';
    return ['encargado', 'manager'].includes(role) ? 'admin' : 'user';
  }

  readonly companiesById = computed(() => new Map(this.companies().map(company => [company.id, company])));

  projectLabel(company: Company): string {
    return company.nombreProducto ? `${company.nombreProducto} · ${company.nombre}` : company.nombre;
  }

  private fail(error: HttpErrorResponse, fallback = 'No fue posible guardar o cargar los usuarios.'): void {
    const response = error.error as { error?: string; errors?: Record<string, string[]> } | null;
    const validation = Object.values(response?.errors ?? {}).flat().join(' ');
    this.error.set(response?.error || validation || fallback);
  }
}
