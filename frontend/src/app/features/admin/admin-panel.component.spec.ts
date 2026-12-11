import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { UserAccount } from '../../core/models';
import { AdminPanelComponent } from './admin-panel.component';

describe('AdminPanelComponent user management', () => {
  const accounts: UserAccount[] = [
    { id: 1, username: 'administradora', role: 'admin', isAdmin: true, isActive: true },
    { id: 2, username: 'operador', role: 'user', isAdmin: false, isActive: true },
    { id: 3, username: 'inactivo', role: 'user', isAdmin: false, isActive: false },
  ];

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [AdminPanelComponent],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
  });

  function mount(): { fixture: ReturnType<typeof TestBed.createComponent<AdminPanelComponent>>; requests: HttpTestingController } {
    const fixture = TestBed.createComponent(AdminPanelComponent);
    fixture.detectChanges();
    const requests = TestBed.inject(HttpTestingController);
    requests.expectOne('/api/admin/users').flush(accounts.map(account => ({ ...account })));
    requests.expectOne('/api/admin/leader-mappings').flush([]);
    fixture.detectChanges();
    return { fixture, requests };
  }

  function openUser(fixture: ReturnType<typeof TestBed.createComponent<AdminPanelComponent>>, username: string): HTMLDialogElement {
    const root = fixture.nativeElement as HTMLElement;
    const dialog = root.querySelector('dialog.user-dialog:not(.create-user-dialog)') as HTMLDialogElement;
    Object.defineProperty(dialog, 'showModal', { configurable: true, value: () => dialog.setAttribute('open', '') });
    Object.defineProperty(dialog, 'close', { configurable: true, value: () => { dialog.removeAttribute('open'); dialog.dispatchEvent(new Event('close')); } });
    (root.querySelector(`[aria-label="Gestionar cuenta de ${username}"]`) as HTMLButtonElement).click();
    fixture.detectChanges();
    return dialog;
  }

  it('shows only user cards and opens the selected account for editing', () => {
    const { fixture, requests } = mount();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelectorAll('.user-card').length).toBe(3);
    expect(root.textContent).not.toContain('Iniciar sesión');
    const dialog = openUser(fixture, 'operador');
    expect(dialog.open).toBe(true);
    expect(dialog.textContent).toContain('operador');
    expect(dialog.textContent).toContain('Gestión de cuenta');
    expect(root.querySelector('#access-password')).toBeNull();
    requests.verify();
  });

  it('creates a user from the directory and refreshes the list', async () => {
    const { fixture, requests } = mount();
    const root = fixture.nativeElement as HTMLElement;
    const dialog = root.querySelector<HTMLDialogElement>('.create-user-dialog')!;
    Object.defineProperty(dialog, 'showModal', { configurable: true, value: () => dialog.setAttribute('open', '') });
    Object.defineProperty(dialog, 'close', { configurable: true, value: () => dialog.removeAttribute('open') });
    const toggle = root.querySelector<HTMLButtonElement>('.create-user-button')!;
    const form = dialog.querySelector<HTMLFormElement>('form')!;
    expect(toggle.textContent).toContain('Crear usuario');
    expect(dialog.open).toBe(false);

    toggle.click();
    fixture.detectChanges();
    await fixture.whenStable();
    expect(dialog.open).toBe(true);
    const save = form.querySelector<HTMLButtonElement>('button[type="submit"]')!;
    expect(save.disabled).toBe(true);

    const username = form.querySelector<HTMLInputElement>('#new-username')!;
    const password = form.querySelector<HTMLInputElement>('#new-password')!;
    username.value = ' operario-nuevo ';
    username.dispatchEvent(new Event('input'));
    password.value = 'clave-de-prueba';
    password.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(save.disabled).toBe(false);
    form.dispatchEvent(new Event('submit', { cancelable: true }));

    const create = requests.expectOne({ method: 'POST', url: '/api/admin/users' });
    expect(create.request.body).toEqual({ username: 'operario-nuevo', password: 'clave-de-prueba', role: 'user' });
    const account = { id: 4, username: 'operario-nuevo', role: 'user', isAdmin: false, isActive: true };
    create.flush(account);
    requests.expectOne({ method: 'GET', url: '/api/admin/users' }).flush([...accounts, account]);
    requests.expectOne('/api/admin/leader-mappings').flush([]);
    fixture.detectChanges();
    expect(dialog.open).toBe(false);
    expect(root.querySelector('[aria-label="Gestionar cuenta de operario-nuevo"]')).not.toBeNull();
    requests.verify();
  });

  it('saves the selected role and deactivation through the admin endpoint', () => {
    const { fixture, requests } = mount();
    const component = fixture.componentInstance;
    openUser(fixture, 'operador');
    const draft = component.editUser()!;
    draft.role = 'encargado';
    draft.isActive = false;
    component.saveUser(draft);

    const update = requests.expectOne('/api/admin/users/2');
    expect(update.request.method).toBe('PUT');
    expect(update.request.body).toEqual({ username: 'operador', role: 'encargado', isActive: false, password: undefined });
    update.flush({ ...draft, isAdmin: false });
    fixture.detectChanges();

    expect(component.users().find(account => account.id === 2)?.isActive).toBe(false);
    expect(component.users().find(account => account.id === 2)?.role).toBe('encargado');
    expect(component.editMessage()).toBe('Cuenta actualizada.');
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Inactiva');
    requests.verify();
  });

  it('allows opening an inactive account to reactivate it', () => {
    const { fixture, requests } = mount();
    const dialog = openUser(fixture, 'inactivo');
    expect(dialog.open).toBe(true);
    expect(dialog.textContent).toContain('Cuenta inactiva');
    requests.verify();
  });

  it('filters the directory and paginates square-card results', () => {
    const { fixture, requests } = mount();
    const component = fixture.componentInstance;
    component.users.set(Array.from({ length: 25 }, (_, index) => ({
      id: index + 1,
      username: `usuario-${index + 1}`,
      role: index % 5 === 0 ? 'admin' : 'user',
      isAdmin: index % 5 === 0,
      isActive: index % 4 !== 0,
    })));
    fixture.detectChanges();

    expect(component.visibleUsers().length).toBe(12);
    expect(component.userPageCount()).toBe(3);
    component.setPage(3);
    expect(component.visibleUsers().length).toBe(1);
    expect(component.userRangeStart()).toBe(25);

    component.userQuery.set('usuario-2');
    component.filterUsers();
    fixture.detectChanges();
    expect(component.userPage()).toBe(1);
    expect(component.filteredUsers().map(account => account.username)).toEqual(['usuario-2', 'usuario-20', 'usuario-21', 'usuario-22', 'usuario-23', 'usuario-24', 'usuario-25']);
    component.statusFilter.set('inactive');
    component.filterUsers();
    expect(component.filteredUsers().every(account => !account.isActive)).toBe(true);
    requests.verify();
  });
});
