import { CommonModule } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { ApiService } from '../../core/api.service';
import { LeaderMapping, UserAccount } from '../../core/models';

@Component({
  selector: 'app-admin-panel',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './admin-panel.component.html',
  styleUrl: './admin-panel.component.scss',
})
export class AdminPanelComponent {
  private readonly api = inject(ApiService);
  readonly users = signal<UserAccount[]>([]);
  readonly mappings = signal<LeaderMapping[]>([]);
  readonly teamUserIds = signal<number[]>([]);
  readonly error = signal('');
  readonly message = signal('');
  readonly busy = signal(false);
  username = '';
  password = '';
  role = 'user';
  leader = '';
  leaderUserId = '';
  managerId = '';
  teamUserId = '';

  constructor() { this.reload(); }

  reload(): void {
    this.error.set('');
    this.api.users().subscribe({ next: users => this.users.set(users), error: error => this.fail(error) });
    this.api.leaderMappings().subscribe({ next: rows => this.mappings.set(rows), error: error => this.fail(error) });
    if (this.managerId) this.loadTeam();
  }

  createUser(): void {
    this.error.set(''); this.message.set(''); this.busy.set(true);
    this.api.createUser({ username: this.username.trim(), password: this.password, role: this.role }).subscribe({
      next: () => { this.busy.set(false); this.username = ''; this.password = ''; this.message.set('Cuenta creada.'); this.reload(); },
      error: error => { this.busy.set(false); this.fail(error); },
    });
  }

  saveUser(user: UserAccount, password: string): void {
    this.error.set(''); this.message.set('');
    this.api.updateUser(user.id, { username: user.username, role: user.role, isActive: user.isActive, password: password || undefined }).subscribe({
      next: saved => { this.users.update(rows => rows.map(row => row.id === saved.id ? saved : row)); this.message.set(`Cuenta ${saved.username} actualizada.`); },
      error: error => this.fail(error),
    });
  }

  saveMapping(): void {
    if (!this.leader.trim() || !this.leaderUserId) return;
    this.api.saveLeaderMapping(this.leader, Number(this.leaderUserId)).subscribe({
      next: saved => { this.leader = ''; this.mappings.update(rows => [...rows.filter(row => row.leaderKey !== saved.leaderKey), saved].sort((a, b) => a.leaderName.localeCompare(b.leaderName))); this.message.set('Mapeo de líder guardado; los registros coincidentes fueron asignados.'); },
      error: error => this.fail(error),
    });
  }

  loadTeam(): void {
    if (!this.managerId) { this.teamUserIds.set([]); return; }
    this.api.managerUsers(Number(this.managerId)).subscribe({ next: ids => this.teamUserIds.set(ids), error: error => this.fail(error) });
  }

  changeTeam(userId: number, add: boolean): void {
    const managerId = Number(this.managerId);
    const request = add ? this.api.addManagerUser(managerId, userId) : this.api.removeManagerUser(managerId, userId);
    request.subscribe({ next: () => { this.loadTeam(); this.message.set(add ? 'Usuario agregado al equipo.' : 'Usuario retirado del equipo.'); }, error: error => this.fail(error) });
  }

  eligibleUsers(): UserAccount[] { return this.users().filter(user => user.isActive && !user.isAdmin); }
  eligibleManagers(): UserAccount[] { return this.users().filter(user => user.isActive && ['encargado', 'manager'].includes(user.role.toLowerCase())); }
  usernameFor(id: number): string { return this.users().find(user => user.id === id)?.username ?? `Cuenta ${id}`; }
  isLinked(id: number): boolean { return this.teamUserIds().includes(id); }
  selectedTeamUserId(): number { return Number(this.teamUserId); }
  private fail(error: HttpErrorResponse): void { this.error.set(error.error?.error ?? 'No fue posible completar la operación.'); }
}
