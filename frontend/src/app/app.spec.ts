import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { App } from './app';
import { routes } from './app.routes';
import { AuthService } from './core/auth.service';

describe('Navegación por sección', () => {
  beforeEach(() => {
    sessionStorage.removeItem('desd.session.v2');
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter(routes), provideHttpClient(), provideHttpClientTesting()],
    });
  });
  afterEach(() => TestBed.inject(AuthService).logout());

  function signIn(role: string) {
    TestBed.inject(AuthService).selectCompany('test', 1).subscribe();
    TestBed.inject(HttpTestingController).expectOne('/api/auth/select-company').flush({
      user: { id: 1, username: 'persona', role, isSuperAdmin: false, isActive: true, isAdmin: role === 'admin' },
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

  for (const role of ['user', 'encargado', 'admin']) {
    it(`muestra las rutas y enlaces permitidos para ${role}`, async () => {
      signIn(role);
      const fixture = TestBed.createComponent(App);
      fixture.detectChanges();
      const router = TestBed.inject(Router);
      await router.navigateByUrl('/administracion');
      fixture.detectChanges();
      for (const request of TestBed.inject(HttpTestingController).match(() => true)) {
        request.flush(request.request.url === '/api/dashboard'
          ? { total: 0, pending: 0, inProgress: 0, completed: 0, loads: 0, timeline: [], byPerson: [] }
          : request.request.url === '/api/dashboard/results' ? { recent: [] } : []);
      }
      await fixture.whenStable();
      const nav = fixture.nativeElement.querySelector('.sidebar nav') as HTMLElement;
      expect(router.url).toBe(role === 'admin' ? '/administracion' : '/produccion');
      expect(!!nav.querySelector('a[href="/administracion"]')).toBe(role === 'admin');
      expect(!!nav.querySelector('a[href="/importaciones"]')).toBe(role !== 'user');
      expect(nav.querySelector('[aria-current="page"]')?.getAttribute('href')).toBe(router.url);
      (fixture.nativeElement.querySelector('.sidebar-toggle') as HTMLButtonElement).click();
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('.app-body.sidebar-collapsed')).not.toBeNull();
      await router.navigateByUrl('/importaciones');
      expect(router.url).toBe(role === 'user' ? '/produccion' : '/importaciones');
    });
  }
});
