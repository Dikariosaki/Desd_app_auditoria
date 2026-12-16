import { inject } from '@angular/core';
import { CanActivateFn, Router, Routes } from '@angular/router';
import { AuthService } from './core/auth.service';
import { LoginComponent } from './features/login/login.component';

const requireAccess: CanActivateFn = (route, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);
  if (!auth.token()) return router.createUrlTree(['/acceso'], { queryParams: { volver: state.url } });
  if (auth.isGlobalAdmin() && !route.data['superAdmin']) return router.parseUrl('/plataforma');
  if (route.routeConfig?.path === 'produccion' && auth.isQualityUser()) return router.parseUrl('/mi-trabajo');
  if (route.data['quality'] && !auth.isQualityUser()) return router.parseUrl('/produccion');
  // Quality users operate the box; coordinators and company admins open it in read mode to approve DPI exceptions.
  if (route.data['qualityBox'] && !auth.canReadQualityBoxes()) return router.parseUrl('/produccion');
  if (route.data['admin'] && !auth.isAdmin()) return router.parseUrl('/produccion');
  if (route.data['superAdmin'] && !auth.isSuperAdmin()) return router.parseUrl('/produccion');
  if (route.data['assignments'] && !auth.isQualityCoordinator()) return router.parseUrl('/produccion');
  if (route.data['imports'] && !auth.canImport()) return router.parseUrl('/produccion');
  if (route.data['boxCoordination'] && !auth.canImport()) return router.parseUrl('/produccion');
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
  { path: 'plataforma', canActivate: [requireAccess], title: 'Empresas', data: { superAdmin: true, customHeading: true, focusLayout: true },
    loadComponent: () => import('./features/companies/companies.component').then(module => module.CompaniesComponent) },
  { path: 'plataforma/usuarios', canActivate: [requireAccess], title: 'Usuarios', data: { superAdmin: true },
    loadComponent: () => import('./features/admin/tenant-users.component').then(module => module.TenantUsersComponent) },
  { path: 'plataforma/empresas/:empresaId/usuarios', canActivate: [requireAccess], title: 'Usuarios del producto', data: { superAdmin: true },
    loadComponent: () => import('./features/admin/tenant-users.component').then(module => module.TenantUsersComponent) },
  { path: 'produccion', canActivate: [requireAccess], title: 'Producción', data: { customHeading: true },
    loadComponent: () => import('./features/dashboard/dashboard.component').then(module => module.DashboardComponent) },
  { path: 'mi-trabajo', canActivate: [requireAccess], data: { quality: true, customHeading: true }, title: 'Mi trabajo',
    loadComponent: () => import('./features/quality-work/quality-work.component').then(module => module.QualityWorkComponent) },
  { path: 'calidad/cajas/:boxCode', canActivate: [requireAccess], data: { qualityBox: true, customHeading: true }, title: 'Detalle de caja',
    loadComponent: () => import('./features/quality-work/box-detail/quality-box-detail.component').then(module => module.QualityBoxDetailComponent) },
  { path: 'inventario', canActivate: [requireAccess], title: 'Inventario',
    loadComponent: () => import('./features/records/record-search.component').then(module => module.RecordSearchComponent) },
  { path: 'importaciones', canActivate: [requireAccess], title: 'Importaciones', data: { imports: true },
    loadComponent: () => import('./features/imports/import-center.component').then(module => module.ImportCenterComponent) },
  { path: 'planimetria', canActivate: [requireAccess], title: 'Planimetría', data: { imports: true, customHeading: true },
    loadComponent: () => import('./features/planimetria/planimetria.component').then(module => module.PlanimetriaComponent) },
  { path: 'administracion', canActivate: [requireAccess], title: 'Administración', data: { admin: true },
    loadComponent: () => import('./features/admin/admin-panel.component').then(module => module.AdminPanelComponent) },
  { path: 'asignaciones', canActivate: [requireAccess], title: 'Asignaciones', data: { assignments: true },
    loadComponent: () => import('./features/assignments/assignments.component').then(module => module.AssignmentsComponent) },
  { path: 'coordinacion', canActivate: [requireAccess], title: 'Líderes operativos', data: { boxCoordination: true },
    loadComponent: () => import('./features/box-coordination/box-coordination.component').then(module => module.BoxCoordinationComponent) },
  { path: '**', redirectTo: 'produccion' },
];
