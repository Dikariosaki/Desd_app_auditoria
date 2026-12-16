import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { CompaniesComponent } from './companies.component';

describe('Vista de empresas', () => {
  it('muestra las tarjetas con sus acciones y abre el formulario al editar', async () => {
    TestBed.configureTestingModule({
      imports: [CompaniesComponent],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(CompaniesComponent);
    const requests = TestBed.inject(HttpTestingController);
    requests.expectOne('/api/admin/users').flush([]);
    requests.expectOne('/api/admin/companies').flush([
      { id: 1, codigo: 'EMP:1', nombre: 'Cliente A', nivelConfianza: 60, minDpi: null, isActive: true },
    ]);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('Confianza 60% · DPI sin validar');
    expect(page.querySelectorAll('.company-actions > *').length).toBe(4);
    (page.querySelector('[aria-label="Editar Cliente A"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect((page.querySelector('#company-name') as HTMLInputElement).value).toBe('Cliente A');
    expect(page.querySelector('#company-form-title')?.textContent).toBe('Actualizar datos');
  });
});
