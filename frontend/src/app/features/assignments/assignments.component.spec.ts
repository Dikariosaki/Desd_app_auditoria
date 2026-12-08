import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import { AssignmentsComponent } from './assignments.component';

describe('Seguimiento de asignaciones', () => {
  it('actualiza la carga y su autor cada minuto y detiene la consulta al salir', () => {
    vi.useFakeTimers();
    try {
      TestBed.configureTestingModule({
        imports: [AssignmentsComponent], providers: [provideHttpClient(), provideHttpClientTesting()],
      });
      const fixture = TestBed.createComponent(AssignmentsComponent);
      const http = TestBed.inject(HttpTestingController);
      const row = { id: '001', processingBox: 'C1', assignedUserId: 10, assignedUsername: 'Ana', status: 'Pendiente' };
      const page = { items: [row], totalCount: 1, page: 1, pageSize: 50 };
      const initial = http.match(() => true);
      expect(initial).toHaveLength(2);
      for (const req of initial) req.flush(req.request.url.endsWith('/assignments') ? page : []);
      fixture.componentInstance.toggle('001');
      vi.advanceTimersByTime(60_000);
      http.expectOne(req => req.url.endsWith('/assignments')).flush({
        ...page, items: [{ ...row, status: 'Cargada', evidence: { resultId: 7, username: 'Luis',
          recordedAt: '2026-12-02T10:00:00Z', status: 'COMPLETED', matchType: 'Caja PROC' } }],
      });
      fixture.detectChanges();
      const text = fixture.nativeElement.querySelector('tbody').textContent;
      expect(text).toContain('Cargada');
      expect(text).toContain('Ana');
      expect(text).toContain('Luis');
      expect(fixture.componentInstance.selected()).toEqual(['001']);
      fixture.destroy();
      vi.advanceTimersByTime(60_000);
      http.verify();
    } finally { vi.useRealTimers(); }
  });
});
