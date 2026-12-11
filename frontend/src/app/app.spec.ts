import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { App } from './app';
import { routes } from './app.routes';
import { AuthService } from './core/auth.service';

describe('Navegación por sección', () => {
  beforeEach(() => {
    localStorage.removeItem('desd.session.v2');
    sessionStorage.removeItem('desd.session.v2');
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter(routes), provideHttpClient(), provideHttpClientTesting()],
    });
  });
  afterEach(() => TestBed.inject(AuthService).logout());

  function signIn(role: string, isSuperAdmin: boolean) {
    TestBed.inject(AuthService).selectCompany('test', 1).subscribe();
    TestBed.inject(HttpTestingController).expectOne('/api/auth/select-company').flush({
      user: { id: 1, username: 'persona', role, isSuperAdmin, isActive: true, isAdmin: role === 'admin' },
      empresa: { id: 1, nombre: 'Prueba', codigo: 'test', role },
      accessToken: 'test', expiresAt: new Date(Date.now() + 60000).toISOString(),
    });
  }

  it('recuerda la ruta protegida al pedir acceso', async () => {
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    const router = TestBed.inject(Router);
    await router.navigateByUrl('/inventario');
    fixture.detectChanges();
    expect(router.parseUrl(router.url).queryParams['volver']).toBe('/inventario');
    expect(fixture.nativeElement.querySelector('app-login')).not.toBeNull();
  });

  for (const [role, isSuperAdmin] of [['user', false], ['encargado', false], ['admin', false], ['admin', true]] as const) {
    it(`muestra las rutas y enlaces de ${role} con isSuperAdmin=${isSuperAdmin}`, async () => {
      signIn(role, isSuperAdmin);
      const fixture = TestBed.createComponent(App);
      fixture.detectChanges();
      const router = TestBed.inject(Router);
      await router.navigateByUrl('/administracion');
      fixture.detectChanges();
      for (const request of TestBed.inject(HttpTestingController).match(() => true)) {
        const url = request.request.url;
        request.flush(url === '/api/dashboard/production'
          ? { collections: 0, activeCollections: 0, failedCollections: 0, files: 0, filesProcessed: 0,
              items: 0, itemsProcessed: 0, predictedPages: 0, duplicateItems: 0, peopleTotal: 0, people: [], recent: [] }
          : url === '/api/production/inventory'
            ? { total: 0, totalFiles: 0, processedFiles: 0, completedBoxes: 0, unassignedFiles: 0, pendingFiles: 0, pendingPages: 0, items: [] }
            : url === '/api/dashboard/results/unlinked-files' ? { items: [], page: 1, pageSize: 25, total: 0 }
            : url === '/api/production/quality-work' ? { items: [], total: 0, boxes: 0, pending: 0, completed: 0, pendingPages: 0, unknownPages: 0, assignedBoxes: 0, assignedFiles: 0, processedBoxes: 0, processedFiles: 0, processedImages: 0 } : []);
      }
      await fixture.whenStable();
      const nav = fixture.nativeElement.querySelector('.sidebar nav') as HTMLElement;
      expect(router.url).toBe(role === 'user' ? '/mi-trabajo' : '/administracion');
      expect(!!nav.querySelector('a[href="/mi-trabajo"]')).toBe(role === 'user');
      expect(!!nav.querySelector('a[href="/administracion"]')).toBe(role !== 'user');
      expect(!!nav.querySelector('a[href="/importaciones"]')).toBe(isSuperAdmin);
      expect(nav.querySelector('[aria-current="page"]')?.getAttribute('href')).toBe(router.url);
      (fixture.nativeElement.querySelector('.sidebar-toggle') as HTMLButtonElement).click();
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('.app-body.sidebar-collapsed')).not.toBeNull();
      await router.navigateByUrl('/importaciones');
      expect(router.url).toBe(isSuperAdmin ? '/importaciones' : role === 'user' ? '/mi-trabajo' : '/produccion');
    });
  }
});
