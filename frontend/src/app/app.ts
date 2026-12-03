import { CommonModule } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { AuthService } from './core/auth.service';
import { DashboardComponent } from './features/dashboard/dashboard.component';
import { ImportCenterComponent } from './features/imports/import-center.component';
import { LoginComponent } from './features/login/login.component';
import { AdminPanelComponent } from './features/admin/admin-panel.component';
import { RecordSearchComponent } from './features/records/record-search.component';

type Section = 'dashboard' | 'records' | 'imports' | 'admin';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [CommonModule, LoginComponent, DashboardComponent, RecordSearchComponent, ImportCenterComponent, AdminPanelComponent],
  templateUrl: './app.html',
  styleUrl: './app.scss',
})
export class App {
  private readonly auth = inject(AuthService);
  readonly user = this.auth.user;
  readonly section = signal<Section>('dashboard');
  readonly refreshKey = signal(0);
  readonly isAdmin = computed(() => this.user()?.isAdmin === true || this.user()?.role.toLowerCase() === 'admin');
  readonly canImport = computed(() => this.isAdmin() || ['encargado', 'manager'].includes(this.user()?.role.toLowerCase() ?? ''));

  select(section: Section): void { this.section.set(section); }
  changed(): void { this.refreshKey.update(value => value + 1); }
  logout(): void { this.auth.logout(); this.section.set('dashboard'); }
}
