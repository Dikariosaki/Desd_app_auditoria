import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AssignmentsComponent } from './assignments.component';

const box = (code: string, unassigned: number, users: number[] = []) => ({
  boxCode: code, recordCount: 5, completedRecords: 0, pendingRecords: 5, unassignedRecords: unassigned,
  assignedUserIds: users, leaders: ['Lider A'], assignedAt: null, firstOpenedAt: null,
  processingStartedAt: null, completedAt: null, state: 'pending',
});
const user = (id: number, name: string) => ({ id, username: name, role: 'user', isActive: true, isSuperAdmin: false, isAdmin: false });

describe('Asignación de cajas del líder operativo', () => {
  function setup() {
    TestBed.configureTestingModule({ imports: [AssignmentsComponent], providers: [provideHttpClient(), provideHttpClientTesting()] });
    const fixture = TestBed.createComponent(AssignmentsComponent);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(req => req.url.endsWith('/admin/users')).flush([user(20, 'ana'), user(30, 'luis')]);
    http.expectOne(req => req.url.endsWith('/coordinator/boxes')).flush([box('BOX-A', 5), box('BOX-B', 0, [20])]);
    fixture.detectChanges();
    return { fixture, http, component: fixture.componentInstance };
  }

  it('lista las cajas del líder operativo y cuenta las pendientes de asignar', () => {
    const { component } = setup();
    expect(component.summary()).toEqual({ total: 2, pending: 1, done: 1 });
    expect(component.responsibles(component.boxes()![1])).toBe('ana');
  });

  it('asigna cajas completas, no expedientes sueltos', () => {
    const { component, http } = setup();
    component.toggle('BOX-A');
    component.target.set('30');
    component.assign();
    const put = http.expectOne(req => req.method === 'PUT' && req.url.endsWith('/assignments/boxes'));
    expect(put.request.body).toEqual({ boxCodes: ['BOX-A'], userId: 30 });
    put.flush({ results: [{ boxCode: 'BOX-A', status: 'assigned', changed: 5, locked: 0 }] });
    http.expectOne(req => req.url.endsWith('/coordinator/boxes')).flush([box('BOX-A', 0, [30]), box('BOX-B', 0, [20])]);
    expect(component.selected().size).toBe(0);
    expect(component.summary().pending).toBe(0);
  });

  it('informa las cajas que ya no se pudieron asignar', () => {
    const { component, http } = setup();
    component.toggle('BOX-A');
    component.target.set('20');
    component.assign();
    http.expectOne(req => req.method === 'PUT').flush({ results: [{ boxCode: 'BOX-A', status: 'forbidden', changed: 0, locked: 0 }] });
    http.expectOne(req => req.url.endsWith('/coordinator/boxes')).flush([]);
    expect(component.problem(component.problems()[0])).toContain('ya no está asignada');
  });

  it('filtra por responsable y estado de asignación', () => {
    const { component } = setup();
    component.state.set('unassigned');
    expect(component.visible().map(item => item.boxCode)).toEqual(['BOX-A']);
    component.state.set('all');
    component.responsible.set('20');
    expect(component.visible().map(item => item.boxCode)).toEqual(['BOX-B']);
    component.responsible.set('');
    component.query.set('box-a');
    expect(component.visible().map(item => item.boxCode)).toEqual(['BOX-A']);
  });

  it('selecciona de una vez las cajas que faltan por asignar', () => {
    const { component } = setup();
    component.selectUnassigned();
    expect([...component.selected()]).toEqual(['BOX-A']);
    expect(component.selectedRecords()).toBe(5);
    expect(component.progress(component.boxes()![0])).toBe(0);
    expect(component.progress(component.boxes()![1])).toBe(100);
  });
});
