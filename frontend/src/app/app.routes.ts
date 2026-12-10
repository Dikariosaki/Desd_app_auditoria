import { inject } from '@angular/core';
import { CanActivateFn, Router, Routes } from '@angular/router';
import { AuthService } from './core/auth.service';
import { AdminPanelComponent } from './features/admin/admin-panel.component';
import { DashboardComponent } from './features/dashboard/dashboard.component';
import { CompaniesComponent } from './features/companies/companies.component';
import { ImportCenterComponent } from './features/imports/import-center.component';
import { LoginComponent } from './features/login/login.component';
import { RecordSearchComponent } from './features/records/record-search.component';
import { AssignmentsComponent } from './features/assignments/assignments.component';
import { TenantUsersComponent } from './features/admin/tenant-users.component';

const requireAccess: CanActivateFn = (route, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);
  if (!auth.token()) return router.createUrlTree(['/acceso'], { queryParams: { volver: state.url } });
  if (auth.isGlobalAdmin() && !route.data['superAdmin']) return router.parseUrl('/plataforma');
  if (route.routeConfig?.path === 'produccion' && auth.isQualityUser()) return router.parseUrl('/mi-trabajo');
  if (route.data['quality'] && !auth.isQualityUser()) return router.parseUrl('/produccion');
  if (route.data['admin'] && !auth.isAdmin()) return router.parseUrl('/produccion');
  if (route.data['superAdmin'] && !auth.isSuperAdmin()) return router.parseUrl('/produccion');
  if (route.data['assignments'] && !auth.isQualityCoordinator()) return router.parseUrl('/produccion');
  if (route.data['imports'] && !auth.canImport()) return router.parseUrl('/produccion');
  return true;
};

export const routes: Routes = [
  {
    path: 'acceso', component: LoginComponent, title: 'Iniciar sesión',
    canActivate: [() => {
      const auth = inject(AuthService);
      return auth.token() ? inject(Router).parseUrl(auth.isGlobalAdmin() ? '/plataforma' : '/produccion') : true;
    }],
  },
  { path: '', pathMatch: 'full', redirectTo: 'produccion' },
  { path: 'plataforma', canActivate: [requireAccess], component: CompaniesComponent, title: 'Empresas', data: { superAdmin: true } },
  { path: 'plataforma/usuarios', canActivate: [requireAccess], component: TenantUsersComponent, title: 'Usuarios', data: { superAdmin: true } },
  { path: 'plataforma/empresas/:empresaId/usuarios', canActivate: [requireAccess], component: TenantUsersComponent, title: 'Usuarios de la empresa', data: { superAdmin: true } },
  { path: 'produccion', canActivate: [requireAccess], component: DashboardComponent, title: 'Producción' },
  { path: 'mi-trabajo', canActivate: [requireAccess], data: { quality: true, customHeading: true }, title: 'Mi trabajo',
    loadComponent: () => import('./features/quality-work/quality-work.component').then(module => module.QualityWorkComponent) },
  { path: 'calidad/cajas/:boxCode', canActivate: [requireAccess], data: { quality: true, customHeading: true }, title: 'Detalle de caja',
    loadComponent: () => import('./features/quality-work/quality-work.component').then(module => module.QualityWorkComponent) },
  { path: 'inventario', canActivate: [requireAccess], component: RecordSearchComponent, title: 'Inventario' },
  { path: 'importaciones', canActivate: [requireAccess], component: ImportCenterComponent, title: 'Importaciones', data: { imports: true } },
  { path: 'administracion', canActivate: [requireAccess], component: AdminPanelComponent, title: 'Administración', data: { admin: true } },
  { path: 'asignaciones', canActivate: [requireAccess], component: AssignmentsComponent, title: 'Asignaciones', data: { assignments: true } },
  { path: '**', redirectTo: 'produccion' },
];
