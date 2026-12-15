import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { PlanimetriaComponent } from './planimetria.component';

describe('PlanimetriaComponent', () => {
  function create() {
    TestBed.configureTestingModule({ imports: [PlanimetriaComponent], providers: [provideHttpClient(), provideHttpClientTesting()] });
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(PlanimetriaComponent);
    fixture.detectChanges();
    http.expectOne(request => request.url === '/api/planimetria/pending-boxes').flush([
      { code: 'C2850', pysBox: '000020', inPlanimetria: true, files: 7 },
      { code: 'CAJA183', pysBox: null, inPlanimetria: false, files: 19 },
    ]);
    http.expectOne(request => request.url === '/api/planimetria').flush({ items: [], page: 1, pageSize: 50, total: 3, inInventory: 1 });
    http.expectOne('/api/planimetria/completed-boxes').flush([
      { processingBox: 'C2836', pysBox: '000001', status: 'Procesada', folders: 7, pendingFolders: 0, totalImages: 35, closedOn: '2026-12-14', supervisor: 'ELKIN', officials: '' },
    ]);
    fixture.detectChanges();
    return { fixture, http };
  }

  it('solo permite asociar las cajas que están en la planimetría', () => {
    const { fixture } = create();
    const buttons: HTMLButtonElement[] = Array.from(fixture.nativeElement.querySelectorAll('tbody button'));
    expect(buttons.map(button => button.disabled)).toEqual([false, true]);
    expect(fixture.nativeElement.textContent).toContain('1 se pueden asociar');
  });

  it('filtra las cajas por estar o no en la planimetría', () => {
    const { fixture } = create();
    const component = fixture.componentInstance;
    expect([component.count('all'), component.count('in'), component.count('out')]).toEqual([2, 1, 1]);
    component.setFilter('out');
    fixture.detectChanges();
    expect(component.filteredPending().map(box => box.code)).toEqual(['CAJA183']);
    expect(fixture.nativeElement.querySelectorAll('tbody tr').length).toBe(1);
  });

  it('asociar abre el formulario manual con los ID de los archivos y envía los expedientes', () => {
    const { fixture, http } = create();
    const component = fixture.componentInstance;
    component.openBox({ code: 'C2850', pysBox: '000020', inPlanimetria: true, files: 2 });
    http.expectOne('/api/planimetria/pending-boxes/C2850').flush({ code: 'C2850', pysBox: '000020', ids: ['00000001', '00000002'] });
    fixture.detectChanges();
    expect(component.records().map(row => row.id)).toEqual(['00000001', '00000002']);
    expect(component.canSaveBox()).toBe(true);

    component.addRecord();
    expect(component.canSaveBox()).toBe(false); // renglón nuevo sin ID
    component.records()[2].id = '00000001';
    expect(component.canSaveBox()).toBe(false); // ID repetido
    component.removeRecord(2);
    component.common = { receptionDate: '26-nov', seriesOrSubseries: 'Serie A', storageUnit: 'Carpeta', type: 'EXP', observations: 'Caja completa' };

    component.saveBox();
    const request = http.expectOne('/api/planimetria/pending-boxes/C2850/records');
    expect(request.request.body.records).toEqual([
      { id: '00000001', receptionDate: '26-nov', seriesOrSubseries: 'Serie A', storageUnit: 'Carpeta', type: 'EXP', observations: 'Caja completa', number: '1' },
      { id: '00000002', receptionDate: '26-nov', seriesOrSubseries: 'Serie A', storageUnit: 'Carpeta', type: 'EXP', observations: 'Caja completa', number: '2' },
    ]);
    request.flush({ succeeded: true, kind: 'Inventario', totalRows: 2, acceptedRows: 2, rejectedRows: 0, errors: [] });
    http.match(() => true).forEach(item => item.flush([]));
    expect(component.box()).toBeNull();
  });

  it('descarga en Excel lo que se está viendo', () => {
    const { fixture, http } = create();
    URL.createObjectURL = () => 'blob:prueba';
    URL.revokeObjectURL = () => undefined;
    fixture.componentInstance.downloadExcel();
    const request = http.expectOne(item => item.url === '/api/planimetria/export');
    expect(request.request.params.get('view')).toBe('pending');
    request.flush(new Blob(['x']));
    expect(fixture.componentInstance.exporting()).toBe(false);
    fixture.componentInstance.setTab('list');
    fixture.componentInstance.downloadExcel();
    expect(http.expectOne(item => item.url === '/api/planimetria/export').request.params.get('view')).toBe('planimetria');
  });

  it('lista las cajas completadas aunque no tengan usuario asignado', () => {
    const { fixture } = create();
    fixture.componentInstance.setTab('completed');
    fixture.detectChanges();
    const text = fixture.nativeElement.textContent;
    expect(text).toContain('C2836');
    expect(text).toContain('Sin asignar');
  });

  it('rechaza archivos que no son .xlsx', () => {
    const { fixture } = create();
    const component = fixture.componentInstance;
    component.select(new File(['x'], 'datos.csv'));
    expect(component.file()).toBeNull();
    expect(component.fileError()).toContain('.xlsx');
  });
});
