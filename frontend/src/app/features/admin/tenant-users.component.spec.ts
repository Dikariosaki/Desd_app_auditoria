import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { TenantUsersComponent } from './tenant-users.component';

describe('Directorio de usuarios de Plataforma', () => {
  const projects = [
    { id: 11, codigo: 'EMP:11', nombre: 'Cliente A', nombreProducto: 'Inventario', isActive: true },
    { id: 12, codigo: 'EMP:12', nombre: 'Cliente B', nombreProducto: 'Digitalización', isActive: true },
  ];
  const user = { id: 3, username: 'calidad', isActive: true, isAdmin: false, role: 'user' };

  beforeEach(() => TestBed.configureTestingModule({
    imports: [TenantUsersComponent],
    providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
  }));

  afterEach(() => TestBed.inject(HttpTestingController).verify());

  function mount() {
    const fixture = TestBed.createComponent(TenantUsersComponent);
    const requests = TestBed.inject(HttpTestingController);
    requests.expectOne('/api/admin/companies').flush(projects);
    requests.expectOne('/api/admin/platform/users').flush([
      { ...user, empresaId: 11 },
      { ...user, empresaId: 12, role: 'admin' },
    ]);
    fixture.detectChanges();
    return { fixture, requests, root: fixture.nativeElement as HTMLElement };
  }

  it('muestra en el mismo directorio cada proyecto y su rol', () => {
    const { fixture, root } = mount();
    expect(root.querySelector('table')?.textContent).toContain('Inventario · Cliente A');
    expect(root.querySelector('table')?.textContent).toContain('Digitalización · Cliente B');
    expect(root.querySelectorAll('tbody > tr')).toHaveLength(2);
    fixture.componentInstance.projectFilter.set(12);
    fixture.detectChanges();
    expect(root.querySelectorAll('tbody > tr')).toHaveLength(1);
    expect(root.querySelector('tbody')?.textContent).toContain('Coordinador de calidad');
  });

  it('pagina de 20 en 20 y combina los filtros antes de paginar', async () => {
    const { fixture, root } = mount();
    const component = fixture.componentInstance;
    component.users.set([
      ...Array.from({ length: 22 }, (_, index) => ({
        ...user, id: index + 10, username: `operario-${index}`, empresaId: 11,
      })),
      { ...user, id: 40, username: 'responsable-a', empresaId: 11, role: 'manager' },
      { ...user, id: 41, username: 'responsable-b', empresaId: 12, role: 'encargado' },
    ]);
    fixture.detectChanges();
    expect(root.querySelectorAll('tbody > tr')).toHaveLength(20);
    expect(root.querySelector('.directory-pagination')?.textContent).toContain('Mostrando 1–20 de 24');

    const next = Array.from(root.querySelectorAll('button')).find(button => button.textContent?.trim() === 'Siguiente')!;
    next.click();
    fixture.detectChanges();
    expect(root.querySelectorAll('tbody > tr')).toHaveLength(4);
    expect(root.querySelector('.directory-pagination')?.textContent).toContain('Mostrando 21–24 de 24');

    await fixture.whenStable();
    const role = root.querySelectorAll<HTMLSelectElement>('.directory-filters select')[1];
    role.value = 'encargado';
    role.dispatchEvent(new Event('change'));
    expect(component.page()).toBe(1);
    component.projectFilter.set(11);
    component.query.set('RESPONSABLE');
    fixture.detectChanges();
    expect(root.querySelectorAll('tbody > tr')).toHaveLength(1);
    expect(root.querySelector('tbody')?.textContent).toContain('responsable-a');
  });

  it('mantiene el selector de proyectos disponible si falla el directorio', () => {
    const fixture = TestBed.createComponent(TenantUsersComponent);
    const requests = TestBed.inject(HttpTestingController);
    requests.expectOne('/api/admin/platform/users').flush({}, { status: 500, statusText: 'Internal Server Error' });
    requests.expectOne('/api/admin/companies').flush(projects);
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('#new-user-project')?.textContent).toContain('Digitalización · Cliente B');
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('No fue posible cargar el directorio');
    expect(root.querySelector('.empty-state')).toBeNull();
  });

  it('bloquea contraseñas cortas y usa el proyecto elegido para crear la cuenta', async () => {
    const { fixture, requests, root } = mount();
    const component = fixture.componentInstance;
    component.createEmpresaId = 12;
    component.username = 'nuevo';
    component.password = 'corta';
    fixture.detectChanges();
    await fixture.whenStable();
    expect(root.querySelector<HTMLButtonElement>('.create-user button')?.disabled).toBe(true);
    component.create();
    requests.expectNone('/api/admin/users');

    component.password = 'clave-de-prueba';
    component.create();
    const create = requests.expectOne({ method: 'POST', url: '/api/admin/users' });
    expect(create.request.body).toEqual({ username: 'nuevo', password: 'clave-de-prueba', role: 'user', empresaId: 12 });
    create.flush({ ...user, id: 4, username: 'nuevo' });
    expect(component.users().find(account => account.id === 4)?.empresaId).toBe(12);
  });
});
