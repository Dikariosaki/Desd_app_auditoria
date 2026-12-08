import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { DashboardComponent } from './dashboard.component';

describe('Filtros de las tarjetas del dashboard', () => {
  it('consulta los pendientes con los filtros aplicados y permite borrar la selección', () => {
    TestBed.configureTestingModule({
      imports: [DashboardComponent], providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(DashboardComponent);
    const http = TestBed.inject(HttpTestingController);
    const metrics = { total: 3, completed: 1, pending: 2, inProgress: 1, loads: 1, timeline: [], byPerson: [] };
    fixture.componentInstance.from = '2026-12-01';
    fixture.detectChanges();
    http.expectOne('/api/dashboard/results').flush({ recent: [] });
    http.expectOne(req => req.url === '/api/dashboard').flush(metrics);
    fixture.detectChanges();

    const pending = fixture.nativeElement.querySelectorAll('.production-summary button')[3] as HTMLButtonElement;
    pending.click();
    const filtered = http.expectOne(req => req.url === '/api/dashboard' && req.params.get('status') === 'pending');
    expect(filtered.request.params.get('from')).toBe('2026-12-01');
    filtered.flush({ ...metrics, records: { total: 2, page: 1, pageSize: 25, items: [
      { reference: '0001', processingBox: 'C1', status: 'Intento fallido', uploadedBy: 'Luis',
        progress: { filesProcessed: 3, totalFiles: 7, pagesProcessed: 50, totalPages: 100, pagesSucceeded: 40 } },
    ] } });
    fixture.detectChanges();
    expect(pending.getAttribute('aria-pressed')).toBe('true');
    expect(fixture.nativeElement.textContent).toContain('Intento fallido');
    expect(fixture.nativeElement.textContent).toContain('3 / 7');
    expect(fixture.nativeElement.textContent).toContain('50 / 100');
    expect(fixture.nativeElement.textContent).toContain('40 / 100');

    pending.click();
    http.expectOne(req => req.url === '/api/dashboard' && !req.params.has('status')).flush(metrics);
    fixture.detectChanges();
    expect(pending.getAttribute('aria-pressed')).toBe('false');
    expect(fixture.nativeElement.querySelector('#dashboard-records-title')).toBeNull();
    http.verify();
  });
});
