import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { AuthService } from '../../core/auth.service';
import { TenantOption } from '../../core/models';
import { LoginComponent } from './login.component';

describe('Selección de producto al iniciar sesión', () => {
  const user = { id: 3, username: 'operario', role: 'user', isAdmin: false, isActive: true, isSuperAdmin: false };
  const first = { id: 10, codigo: 'EMP:10', nombre: 'Cliente A', nombreProducto: 'Digitalización', role: 'user' };
  const second = { id: 11, codigo: 'EMP:11', nombre: 'Cliente B', role: 'user' };

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [LoginComponent],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    TestBed.inject(AuthService).logout();
    vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
  });

  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
    TestBed.inject(AuthService).logout();
  });

  function signIn(empresas: TenantOption[]) {
    const fixture = TestBed.createComponent(LoginComponent);
    const requests = TestBed.inject(HttpTestingController);
    fixture.componentInstance.submit();
    requests.expectOne('/api/auth/login').flush({ selectionToken: 'selection', empresas, user });
    fixture.detectChanges();
    return { fixture, requests };
  }

  function enterProject(requests: HttpTestingController, empresa: TenantOption): void {
    const request = requests.expectOne('/api/auth/select-company');
    expect(request.request.body).toEqual({ selectionToken: 'selection', empresaId: empresa.id });
    request.flush({ accessToken: 'session', expiresAt: new Date(Date.now() + 60_000).toISOString(), user, empresa });
    expect(TestBed.inject(AuthService).empresa()).toEqual(empresa);
    expect(TestBed.inject(Router).navigateByUrl).toHaveBeenCalledWith('/produccion', { replaceUrl: true });
  }

  it('entra directamente al único producto activo', () => {
    const { fixture, requests } = signIn([first]);
    expect(fixture.nativeElement.querySelector('select')).toBeNull();
    expect(fixture.componentInstance.submitting()).toBe(true);
    enterProject(requests, first);
  });

  it('espera la selección cuando hay dos productos y muestra el producto disponible', () => {
    const { fixture, requests } = signIn([first, second]);
    const picker = fixture.nativeElement.querySelector('select') as HTMLSelectElement;
    expect(Array.from(picker.options, option => option.text.trim())).toEqual([
      'Selecciona un producto', 'Digitalización · Cliente A', 'Cliente B',
    ]);
    requests.expectNone('/api/auth/select-company');
    fixture.componentInstance.selectedEmpresaId = String(second.id);
    fixture.componentInstance.submit();
    enterProject(requests, second);
  });
});
