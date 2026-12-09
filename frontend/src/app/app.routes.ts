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

const requireAccess: CanActivateFn = (route, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);
  if (!auth.token()) return router.createUrlTree(['/acceso'], { queryParams: { volver: state.url } });
  if (auth.companyAdministration() && !route.data['superAdmin']) return router.parseUrl('/empresas');
  if (route.data['admin'] && !auth.isAdmin()) return router.parseUrl('/produccion');
  if (route.data['superAdmin'] && !auth.isSuperAdmin()) return router.parseUrl('/produccion');
  if (route.data['imports'] && !auth.canImport()) return router.parseUrl('/produccion');
  return true;
};

export const routes: Routes = [
  {
    path: 'acceso', component: LoginComponent, title: 'Iniciar sesión',
    canActivate: [() => {
      const auth = inject(AuthService);
      return auth.token() ? inject(Router).parseUrl(auth.companyAdministration() ? '/empresas' : '/produccion') : true;
    }],
  },
  { path: '', pathMatch: 'full', redirectTo: 'produccion' },
  { path: 'produccion', canActivate: [requireAccess], component: DashboardComponent, title: 'Producción' },
  { path: 'inventario', canActivate: [requireAccess], component: RecordSearchComponent, title: 'Inventario' },
  { path: 'importaciones', canActivate: [requireAccess], component: ImportCenterComponent, title: 'Importaciones', data: { imports: true } },
  { path: 'administracion', canActivate: [requireAccess], component: AdminPanelComponent, title: 'Administración', data: { admin: true } },
  { path: 'asignaciones', canActivate: [requireAccess], component: AssignmentsComponent, title: 'Asignaciones', data: { admin: true } },
  { path: 'empresas', canActivate: [requireAccess], component: CompaniesComponent, title: 'Empresas', data: { superAdmin: true } },
  { path: '**', redirectTo: 'produccion' },
];
