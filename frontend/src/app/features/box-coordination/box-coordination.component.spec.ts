import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { BoxCoordinationComponent } from './box-coordination.component';

const box = (code: string, coordinator: number | null, quality = 0) => ({
  boxCode: code, recordCount: 4, leaders: ['Lider A'], coordinatorUserId: coordinator,
  coordinatorUsername: coordinator ? 'coord' : null, coordinatorAssignedAt: null,
  qualityAssignedRecords: quality, startedRecords: 0, mixedCoordinators: false,
});

describe('Asignación de cajas a líderes operativos', () => {
  function setup() {
    TestBed.configureTestingModule({ imports: [BoxCoordinationComponent], providers: [provideHttpClient(), provideHttpClientTesting()] });
    const fixture = TestBed.createComponent(BoxCoordinationComponent);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(req => req.url.endsWith('/coordinators')).flush([{ userId: 10, username: 'coord' }]);
    http.expectOne(req => req.url.endsWith('/boxes')).flush([box('BOX-A', null), box('BOX-B', 10, 3)]);
    fixture.detectChanges();
    return { fixture, http, component: fixture.componentInstance };
  }

  it('resume cajas con y sin líder operativo', () => {
    const { component } = setup();
    expect(component.summary()).toEqual({ total: 2, assigned: 1, unassigned: 1 });
  });

  it('asigna la selección al líder operativo elegido y recarga', () => {
    const { component, http } = setup();
    component.toggle('BOX-A');
    expect(component.canAssign()).toBe(false);
    component.target = '10';
    expect(component.canAssign()).toBe(true);
    component.assign();
    const put = http.expectOne(req => req.method === 'PUT' && req.url.endsWith('/coordinator-assignments'));
    expect(put.request.body).toEqual({ boxCodes: ['BOX-A'], coordinatorUserId: 10 });
    put.flush({ results: [{ boxCode: 'BOX-A', status: 'assigned' }] });
    http.expectOne(req => req.url.endsWith('/boxes')).flush([box('BOX-A', 10), box('BOX-B', 10)]);
    expect(component.selected().size).toBe(0);
    expect(component.summary().unassigned).toBe(0);
  });

  it('muestra las cajas que no se pudieron asignar', () => {
    const { component, http } = setup();
    component.toggle('BOX-A');
    component.target = '10';
    component.assign();
    http.expectOne(req => req.method === 'PUT').flush({ results: [{ boxCode: 'BOX-A', status: 'conflict' }] });
    http.expectOne(req => req.url.endsWith('/boxes')).flush([box('BOX-A', null)]);
    expect(component.outcomes()).toEqual([{ boxCode: 'BOX-A', status: 'conflict' }]);
  });

  it('quita el líder operativo enviando null', () => {
    const { component, http } = setup();
    component.toggle('BOX-A');
    component.unassign();
    const put = http.expectOne(req => req.method === 'PUT');
    expect(put.request.body).toEqual({ boxCodes: ['BOX-A'], coordinatorUserId: null });
    put.flush({ results: [{ boxCode: 'BOX-A', status: 'assigned' }] });
    http.expectOne(req => req.url.endsWith('/boxes')).flush([box('BOX-A', null)]);
  });

  it('advierte cuando hay expedientes asignados a calidad y envía el modo elegido', () => {
    const { component, http } = setup();
    component.toggle('BOX-B');
    component.unassign();
    expect(component.qualityWarning()).toBe(true);
    http.expectNone(req => req.method === 'PUT');
    component.confirmUnassign('remove');
    const put = http.expectOne(req => req.method === 'PUT');
    expect(put.request.body).toEqual({ boxCodes: ['BOX-B'], coordinatorUserId: null, qualityMode: 'remove' });
    put.flush({ results: [{ boxCode: 'BOX-B', status: 'assigned' }] });
    http.expectOne(req => req.url.endsWith('/boxes')).flush([box('BOX-B', null)]);
  });
});
