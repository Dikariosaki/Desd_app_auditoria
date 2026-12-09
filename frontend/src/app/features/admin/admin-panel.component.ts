import { CommonModule } from '@angular/common';
import { ChangeDetectorRef, Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { AuthService } from '../../core/auth.service';
import { ApiService } from '../../core/api.service';
import { LeaderMapping, LeaderMappingImpact, UserAccount } from '../../core/models';

@Component({
  selector: 'app-admin-panel',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './admin-panel.component.html',
  styleUrl: './admin-panel.component.scss',
})
export class AdminPanelComponent {
  private readonly api = inject(ApiService);
  readonly empresa = inject(AuthService).empresa;
  private readonly changeDetector = inject(ChangeDetectorRef);
  readonly users = signal<UserAccount[]>([]);
  readonly userQuery = signal('');
  readonly roleFilter = signal('all');
  readonly statusFilter = signal('all');
  readonly userPage = signal(1);
  readonly pageSize = signal(12);
  readonly activeUsers = computed(() => this.users().filter(user => user.isActive).length);
  readonly inactiveUsers = computed(() => this.users().length - this.activeUsers());
  readonly adminUsers = computed(() => this.users().filter(user => user.isAdmin || user.role.toLowerCase() === 'admin').length);
  readonly filteredUsers = computed(() => {
    const query = this.userQuery().trim().toLocaleLowerCase();
    const role = this.roleFilter();
    const status = this.statusFilter();
    return this.users().filter(user => {
      const matchesQuery = !query || `${user.username} ${this.roleLabel(user.role)} ${user.id}`.toLocaleLowerCase().includes(query);
      const matchesRole = role === 'all' || this.roleKey(user.role) === role;
      const matchesStatus = status === 'all' || (status === 'active' ? user.isActive : !user.isActive);
      return matchesQuery && matchesRole && matchesStatus;
    });
  });
  readonly userPageCount = computed(() => Math.max(1, Math.ceil(this.filteredUsers().length / this.pageSize())));
  readonly visibleUsers = computed(() => {
    const start = (this.userPage() - 1) * this.pageSize();
    return this.filteredUsers().slice(start, start + this.pageSize());
  });
  readonly userRangeStart = computed(() => this.filteredUsers().length ? (this.userPage() - 1) * this.pageSize() + 1 : 0);
  readonly userRangeEnd = computed(() => Math.min(this.userPage() * this.pageSize(), this.filteredUsers().length));
  readonly mappings = signal<LeaderMapping[]>([]);
  readonly teamUserIds = signal<number[]>([]);
  readonly usersLoading = signal(true);
  readonly mappingsLoading = signal(true);
  readonly teamLoading = signal(false);
  readonly editUser = signal<UserAccount | null>(null);
  readonly editBusy = signal(false);
  readonly editError = signal('');
  readonly editMessage = signal('');
  editPassword = '';
  readonly mappingBusy = signal(false);
  readonly mappingImpact = signal<LeaderMappingImpact | null>(null);
  readonly mappingPreviewKey = signal('');
  readonly teamBusy = signal(false);
  readonly error = signal('');
  readonly message = signal('');
  readonly createUserError = signal('');
  readonly busy = signal(false);
  username = '';
  password = '';
  role = 'user';
  leader = '';
  leaderUserId = '';
  managerId = '';
  teamUserId = '';

  constructor() { this.reload(); }

  filterUsers(): void { this.userPage.set(1); }
  setPageSize(size: number): void { this.pageSize.set(size); this.userPage.set(1); }
  setPage(page: number): void { this.userPage.set(Math.max(1, Math.min(page, this.userPageCount()))); }
  initials(username: string): string {
    const words = username.trim().split(/[\s._-]+/).filter(Boolean);
    return Array.from(words[0] ?? '')[0]?.toLocaleUpperCase('es') || '?';
  }
  roleKey(role: string): string {
    const normalized = role.toLowerCase();
    if (normalized === 'admin' || normalized === 'encargado' || normalized === 'manager') return 'admin';
    return 'user';
  }

  reload(): void {
    this.error.set('');
    this.usersLoading.set(true);
    this.mappingsLoading.set(true);
    this.api.users().subscribe({
      next: users => { this.users.set(users); this.usersLoading.set(false); this.userPage.set(1); },
      error: error => { this.usersLoading.set(false); this.fail(error); },
    });
    this.api.leaderMappings().subscribe({
      next: rows => { this.mappings.set(rows); this.mappingsLoading.set(false); },
      error: error => { this.mappingsLoading.set(false); this.fail(error); },
    });
    if (this.managerId) this.loadTeam();
  }

  openCreateUser(dialog: HTMLDialogElement): void {
    if (dialog.open || this.busy()) return;
    this.username = '';
    this.password = '';
    this.role = 'user';
    this.createUserError.set('');
    this.message.set('');
    dialog.showModal();
  }

  createUser(dialog: HTMLDialogElement): void {
    this.createUserError.set(''); this.message.set('');
    if (!this.username.trim()) { this.createUserError.set('El usuario es obligatorio.'); return; }
    if (this.password.length < 12) { this.createUserError.set('La contraseña inicial debe tener al menos 12 caracteres.'); return; }
    this.busy.set(true);
    this.api.createUser({ username: this.username.trim(), password: this.password, role: this.role }).subscribe({
      next: () => { this.busy.set(false); this.username = ''; this.password = ''; this.message.set('Cuenta creada.'); dialog.close(); this.reload(); },
      error: error => { this.busy.set(false); this.createUserError.set(this.errorMessage(error)); },
    });
  }

  closeCreateUser(dialog: HTMLDialogElement): void {
    if (!this.busy()) dialog.close();
  }

  openUser(user: UserAccount, dialog: HTMLDialogElement): void {
    if (dialog.open || this.editBusy()) return;
    this.editUser.set({ ...user, role: this.roleKey(user.role) === 'admin' ? 'admin' : 'user', isAdmin: this.roleKey(user.role) === 'admin' });
    this.editPassword = '';
    this.editError.set('');
    this.editMessage.set('');
    this.changeDetector.detectChanges();
    dialog.showModal();
    dialog.querySelector<HTMLElement>('select')?.focus();
  }
  saveUser(user: UserAccount): void {
    if (this.editBusy()) return;
    this.editBusy.set(true);
    this.editError.set('');
    this.editMessage.set('');
    const { username, role, isActive } = user;
    this.api.updateUser(user.id, { username, role, isActive, password: this.editPassword || undefined }).subscribe({
      next: saved => {
        this.users.update(rows => rows.map(row => row.id === saved.id ? saved : row));
        this.editUser.set({ ...saved });
        this.editPassword = '';
        this.editBusy.set(false);
        this.editMessage.set('Cuenta actualizada.');
      },
      error: error => {
        this.editBusy.set(false);
        this.editError.set(error.error?.error ?? 'No se pudo guardar la cuenta. Inténtalo de nuevo.');
      },
    });
  }

  roleLabel(role: string): string {
    const normalized = role.toLowerCase();
    if (normalized === 'admin' || normalized === 'encargado' || normalized === 'manager') return 'Coordinador de calidad';
    return 'Usuario de calidad';
  }

  dismissUserDialog(event: MouseEvent): void {
    if (this.editBusy() || this.editPassword || event.target !== event.currentTarget) return;
    const dialog = event.currentTarget as HTMLDialogElement;
    const bounds = dialog.getBoundingClientRect();
    const outside = event.clientX < bounds.left || event.clientX > bounds.right || event.clientY < bounds.top || event.clientY > bounds.bottom;
    if (outside && dialog.open) dialog.close();
  }

  requestUserClose(dialog: HTMLDialogElement): void {
    if (!this.editBusy()) dialog.close();
  }

  resetUserDialog(): void {
    this.editUser.set(null);
    this.editPassword = '';
    this.editError.set('');
    this.editMessage.set('');
  }
  private saveMappingImmediately(): void {
    if (!this.leader.trim() || !this.leaderUserId || this.mappingBusy()) return;
    this.mappingBusy.set(true);
    this.api.saveLeaderMapping(this.leader, Number(this.leaderUserId)).subscribe({
      next: saved => { this.mappingBusy.set(false); this.leader = ''; this.leaderUserId = ''; this.clearMappingPreview(); this.mappings.update(rows => [...rows.filter(row => row.leaderKey !== saved.leaderKey), saved].sort((a, b) => a.leaderName.localeCompare(b.leaderName))); this.message.set('Mapeo guardado; solo se asignaron registros pendientes.'); },
      error: error => { this.mappingBusy.set(false); this.fail(error); },
    });
  }

  previewMapping(): void {
    if (!this.leader.trim() || !this.leaderUserId || this.mappingBusy()) return;
    this.mappingBusy.set(true);
    const key = `${this.leader.trim().toLocaleUpperCase()}|${this.leaderUserId}`;
    this.api.previewLeaderMapping(this.leader, Number(this.leaderUserId)).subscribe({
      next: impact => { this.mappingBusy.set(false); this.mappingImpact.set(impact); this.mappingPreviewKey.set(key); },
      error: error => { this.mappingBusy.set(false); this.fail(error); },
    });
  }

  saveMapping(): void {
    const key = `${this.leader.trim().toLocaleUpperCase()}|${this.leaderUserId}`;
    if (!this.mappingImpact() || this.mappingPreviewKey() !== key) { this.previewMapping(); return; }
    this.saveMappingImmediately();
  }

  clearMappingPreview(): void { this.mappingImpact.set(null); this.mappingPreviewKey.set(''); }

  loadTeam(): void {
    if (!this.managerId) { this.teamUserIds.set([]); this.teamLoading.set(false); return; }
    this.teamLoading.set(true);
    this.api.managerUsers(Number(this.managerId)).subscribe({
      next: ids => { this.teamUserIds.set(ids); this.teamLoading.set(false); },
      error: error => { this.teamLoading.set(false); this.fail(error); },
    });
  }

  changeTeam(userId: number, add: boolean): void {
    if (this.teamBusy()) return;
    this.teamBusy.set(true);
    const managerId = Number(this.managerId);
    const request = add ? this.api.addManagerUser(managerId, userId) : this.api.removeManagerUser(managerId, userId);
    request.subscribe({
      next: () => { this.teamBusy.set(false); this.loadTeam(); this.message.set(add ? 'Usuario agregado al equipo.' : 'Usuario retirado del equipo.'); },
      error: error => { this.teamBusy.set(false); this.fail(error); },
    });
  }

  eligibleUsers(): UserAccount[] { return this.users().filter(user => user.isActive && !user.isAdmin); }
  eligibleManagers(): UserAccount[] { return this.users().filter(user => user.isActive && this.roleKey(user.role) === 'admin'); }
  usernameFor(id: number): string { return this.users().find(user => user.id === id)?.username ?? `Cuenta ${id}`; }
  isLinked(id: number): boolean { return this.teamUserIds().includes(id); }
  selectedTeamUserId(): number { return Number(this.teamUserId); }
  private errorMessage(error: HttpErrorResponse): string {
    const validationErrors = error.error?.errors as Record<string, string[]> | undefined;
    const validationMessage = validationErrors ? Object.values(validationErrors).flat().join(' ') : null;
    return error.error?.error ?? validationMessage ?? 'No fue posible completar la operación.';
  }
  private fail(error: HttpErrorResponse): void {
    const validationErrors = error.error?.errors as Record<string, string[]> | undefined;
    const validationMessage = validationErrors ? Object.values(validationErrors).flat().join(' ') : null;
    this.error.set(error.error?.error ?? validationMessage ?? 'No fue posible completar la operación.');
  }
}
