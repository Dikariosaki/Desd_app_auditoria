import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { AuthService } from '../../core/auth.service';
import { ProductionRecord } from '../../core/models';
import { RecordSearchComponent } from './record-search.component';

describe('Consulta de inventario por ID', () => {
  const record: ProductionRecord = {
    id: '206706', receptionDateRaw: '26-nov', receptionDate: null, pysBox: 'PYS-001', processingBox: 'C2835',
    seriesOrSubseries: 'Procesos disciplinarios', storageUnit: 'EXP-234', type: 'Carpeta',
    number: '4', observations: 'Observación original', additional: 'Anexo', leaderName: 'Líder de prueba',
    assignedUserId: null, status: 'Pendiente', evidence: null,
    workStartedAt: null, workCompletedAt: null, processingMinutes: null,
  };
  const statusesUrl = '/api/production/inventory/records/statuses';
  const canCreate = signal(true);

  beforeEach(() => {
    canCreate.set(true);
    TestBed.configureTestingModule({
      imports: [RecordSearchComponent],
      providers: [
        provideHttpClient(), provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: signal(null), isAdmin: () => false, canImport: canCreate } },
      ],
    });
  });

  afterEach(() => TestBed.inject(HttpTestingController).verify());

  function mount() {
    const fixture = TestBed.createComponent(RecordSearchComponent);
    fixture.detectChanges();
    const requests = TestBed.inject(HttpTestingController);
    const page = requests.expectOne(request => request.url === '/api/production/inventory/records');
    expect(page.request.params.get('page')).toBe('1');
    page.flush({ items: [record, { ...record, id: '99963' }], total: 30, page: 1, pageSize: 10 });
    fixture.detectChanges();
    return { fixture, requests, root: fixture.nativeElement as HTMLElement };
  }

  it('muestra una fila por ID y carga los estados de la página en una petición', () => {
    const { fixture, requests, root } = mount();
    const rows = () => Array.from(root.querySelectorAll('tbody tr'));
    expect(rows()).toHaveLength(2);
    const row = rows()[0];
    for (const value of [record.id, record.pysBox, record.processingBox, record.seriesOrSubseries, record.storageUnit,
      record.type, record.number, record.observations, record.additional, record.leaderName]) {
      expect(row.textContent).toContain(value);
    }
    const statuses = requests.expectOne(statusesUrl);
    expect(statuses.request.body).toEqual({ ids: ['206706', '99963'] });
    statuses.flush([{ id: record.id, status: 'Pendiente', auditStatus: null, totalPages: null }]);
    fixture.detectChanges();
    expect(rows()[0].textContent).toMatch(/Sin asignar.*Pendiente.*Pendiente de auditoría.*Sin dato/s);
    expect(root.textContent).toContain('Página 1 de 3');
  });

  it('permite desplazar la tabla y leer la observación completa', () => {
    const { fixture, requests, root } = mount();
    requests.expectOne(statusesUrl).flush([]);
    const viewport = root.querySelector<HTMLElement>('#inventory-scroll')!;
    root.querySelector<HTMLButtonElement>('[aria-label="Desplazar a la derecha"]')!.click();
    expect(viewport.scrollLeft).toBeGreaterThan(0);
    root.querySelector<HTMLButtonElement>('[aria-label="Desplazar a la izquierda"]')!.click();
    expect(viewport.scrollLeft).toBe(0);

    const dialog = root.querySelector<HTMLDialogElement>('.cell-dialog')!;
    dialog.showModal = vi.fn();
    root.querySelector<HTMLButtonElement>('[title="Observaciones del ID 206706"]')!.click();
    fixture.detectChanges();
    expect(dialog.showModal).toHaveBeenCalled();
    expect(dialog.textContent).toContain(record.observations);
  });

  it('combina los filtros para todo el inventario y los mantiene al cambiar de página', () => {
    const { fixture, requests, root } = mount();
    requests.expectOne(statusesUrl).flush([]);
    const component = fixture.componentInstance;
    component.filterDraft = { reception: ' 26-nov ', type: 'Cuaderno', leader: 'Aide', responsible: 7 };
    component.applyFilters();
    const first = requests.expectOne(request => request.url.endsWith('/inventory/records'));
    expect(first.request.params.toString()).toBe('page=1&reception=26-nov&type=Cuaderno&leader=Aide&responsibleId=7');
    first.flush({ items: [record], total: 13, page: 1, pageSize: 10 });
    requests.expectOne(statusesUrl).flush([]);
    fixture.detectChanges();
    root.querySelectorAll<HTMLButtonElement>('.inventory-pagination button')[1].click();
    const second = requests.expectOne(request => request.url.endsWith('/inventory/records'));
    expect(second.request.params.toString()).toBe('page=2&reception=26-nov&type=Cuaderno&leader=Aide&responsibleId=7');
    second.flush({ items: [], total: 13, page: 2, pageSize: 10 });
    component.clearFilters();
    const reset = requests.expectOne(request => request.url.endsWith('/inventory/records'));
    expect(reset.request.params.toString()).toBe('page=1');
    reset.flush({ items: [], total: 0, page: 1, pageSize: 10 });
  });

  it('busca el ID exacto y muestra solo ese registro', () => {
    const { fixture, requests, root } = mount();
    requests.expectOne(statusesUrl).flush([]);
    fixture.componentInstance.lookupId = ' 206706 ';
    fixture.componentInstance.findById();
    const lookup = requests.expectOne(request => request.url.endsWith('/by-id'));
    expect(lookup.request.params.get('id')).toBe(record.id);
    lookup.flush({ exists: true, record, notes: [], audit: null });
    const statuses = requests.expectOne(statusesUrl);
    expect(statuses.request.body).toEqual({ ids: [record.id] });
    statuses.flush([]);
    fixture.detectChanges();
    expect(root.querySelectorAll('tbody tr')).toHaveLength(1);
    expect(root.querySelector('tbody')?.textContent).not.toContain('99963');
  });

  it('ofrece crear un ID inexistente y consulta el registro guardado', () => {
    const { fixture, requests, root } = mount();
    requests.expectOne(statusesUrl).flush([]);
    const component = fixture.componentInstance;
    component.lookupId = 'nuevo-id';
    component.findById();
    requests.expectOne(request => request.url.endsWith('/by-id')).flush({ exists: false, record: null, notes: [], audit: null });
    fixture.detectChanges();
    const create = root.querySelector<HTMLButtonElement>('.missing-record > button')!;
    expect(create.textContent).toContain('Crear registro');
    create.click();
    component.draft!.processingBox = 'C2835';
    component.createRecord();
    const save = requests.expectOne({ method: 'POST', url: '/api/production/inventory/records' });
    expect(save.request.body).toMatchObject({ id: 'nuevo-id', processingBox: 'C2835' });
    save.flush({ id: 'nuevo-id' }, { status: 201, statusText: 'Created' });
    requests.expectOne(request => request.url.endsWith('/by-id')).flush({ exists: true, record: { ...record, id: 'nuevo-id' }, notes: [], audit: null });
    requests.expectOne(statusesUrl).flush([]);
    fixture.detectChanges();
    expect(root.querySelector('.missing-record')).toBeNull();
    expect(root.querySelector('tbody')?.textContent).toContain('nuevo-id');
  });

  it('omite la creación para usuarios sin permiso', () => {
    canCreate.set(false);
    const { fixture, requests, root } = mount();
    requests.expectOne(statusesUrl).flush([]);
    fixture.componentInstance.lookupId = 'faltante';
    fixture.componentInstance.findById();
    requests.expectOne(request => request.url.endsWith('/by-id')).flush({ exists: false, record: null, notes: [], audit: null });
    fixture.detectChanges();
    expect(root.querySelector('.missing-record > button')).toBeNull();
  });
});
