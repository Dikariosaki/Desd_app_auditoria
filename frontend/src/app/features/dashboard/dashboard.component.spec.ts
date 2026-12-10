import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import { DashboardComponent } from './dashboard.component';

const unlinkedUrl = '/api/dashboard/results/unlinked-files';
const emptyUnlinked = { items: [], page: 1, pageSize: 25, total: 0 };
const overviewUrl = '/api/dashboard/production';
const inventoryUrl = '/api/production/inventory';
const overview = {
  collections: 0, activeCollections: 0, failedCollections: 0, files: 0, filesProcessed: 0,
  items: 0, itemsProcessed: 0, predictedPages: 0, duplicateItems: 0, peopleTotal: 0, people: [], recent: [],
};
const inventory = {
  page: 1, pageSize: 25, total: 100, totalFiles: 100, processedFiles: 20, completedBoxes: 20, unassignedFiles: 0,
  pendingFiles: 2, pendingPages: 3, unknownPageFiles: 0, items: [],
};

describe('Consulta del dashboard de producción', () => {
  beforeEach(() => TestBed.configureTestingModule({
    imports: [DashboardComponent], providers: [provideHttpClient(), provideHttpClientTesting()],
  }));

  it('cancela ambas consultas y aplica el mismo filtro tras la espera de búsqueda', async () => {
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(DashboardComponent);
    fixture.detectChanges();
    http.expectOne(req => req.url === unlinkedUrl).flush(emptyUnlinked);
    const initial = http.match(request => [overviewUrl, inventoryUrl].includes(request.url));
    expect(initial).toHaveLength(2);
    vi.useFakeTimers();
    try {
      const dashboard = fixture.componentInstance;
      dashboard.query = 'CA';
      dashboard.load(true);
      expect(initial.every(request => request.cancelled)).toBe(true);
      await vi.advanceTimersByTimeAsync(200);
      dashboard.query = 'CAJA';
      dashboard.loadStatus = 'NOT_COMPLETED';
      dashboard.boxState = 'pending';
      dashboard.load(true);
      await vi.advanceTimersByTimeAsync(349);
      http.expectNone(request => [overviewUrl, inventoryUrl].includes(request.url));
      await vi.advanceTimersByTimeAsync(1);
      http.expectOne(req => req.url === unlinkedUrl).flush(emptyUnlinked);
      const queries = http.match(request => [overviewUrl, inventoryUrl].includes(request.url));
      expect(queries).toHaveLength(2);
      for (const request of queries) {
        expect(request.request.params.get('query')).toBe('CAJA');
        expect(request.request.params.get('loadStatus')).toBe('NOT_COMPLETED');
        expect(request.request.params.get('boxState')).toBe('pending');
        request.flush(request.request.url === overviewUrl ? overview : inventory);
      }
      fixture.detectChanges();
      expect(fixture.nativeElement.textContent).toContain('No hay colecciones vinculadas');
      http.verify();
    } finally { vi.useRealTimers(); }
  });

  it('pide el siguiente lote al llegar al final y reemplaza las cajas anteriores', () => {
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(DashboardComponent);
    const dashboard = fixture.componentInstance;
    fixture.detectChanges();
    http.expectOne(request => request.url === unlinkedUrl).flush(emptyUnlinked);
    http.expectOne(request => request.url === overviewUrl).flush(overview);
    http.expectOne(request => request.url === inventoryUrl).flush(inventory);
    fixture.detectChanges();
    const list = fixture.nativeElement.querySelector('.box-list') as HTMLElement;
    Object.defineProperties(list, {
      scrollHeight: { value: 900 }, clientHeight: { value: 400 }, scrollTop: { value: 500, writable: true },
    });
    list.dispatchEvent(new Event('scroll'));
    http.expectOne(request => request.url === inventoryUrl && request.params.get('page') === '2')
      .flush({ ...inventory, page: 2, items: [{ processingBox: 'C26', fileCount: 2, pendingFiles: 1 }] });
    expect(dashboard.inventory()?.items.map(box => box.processingBox)).toEqual(['C26']);
    http.expectNone(request => request.url === overviewUrl);
    http.verify();
  });
});
