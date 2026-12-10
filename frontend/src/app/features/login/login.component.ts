import { ActivatedRoute, Router } from '@angular/router';
import { CommonModule } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { Observable, of, switchMap } from 'rxjs';
import { AuthService } from '../../core/auth.service';
import { AuthenticationResponse, TenantSelectionResponse } from '../../core/models';

@Component({
  selector: 'app-login',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './login.component.html',
  styleUrl: './login.component.scss',
})
export class LoginComponent {
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly route = inject(ActivatedRoute);
  readonly expired = this.auth.expired;
  readonly bootstrapMode = signal(false);
  readonly submitting = signal(false);
  readonly error = signal('');
  readonly tenantSelection = signal<TenantSelectionResponse | null>(null);
  selectedEmpresaId = '';
  username = '';
  password = '';

  submit(): void {
    const selection = this.tenantSelection();
    if (this.submitting() || (selection && !this.selectedEmpresaId)) return;
    this.submitting.set(true);
    this.error.set('');
    const request: Observable<AuthenticationResponse> = selection
      ? this.auth.selectCompany(selection.selectionToken, Number(this.selectedEmpresaId))
      : this.bootstrapMode()
        ? this.auth.bootstrapAdmin(this.username, this.password)
        : this.auth.login(this.username, this.password);

    request.pipe(
      switchMap(result => {
        if ('empresas' in result && result.empresas.length === 1) {
          return this.auth.selectCompany(result.selectionToken, result.empresas[0].id);
        }
        return of(result);
      }),
    ).subscribe({
      next: result => {
        this.submitting.set(false);
        if ('accessToken' in result) {
          this.auth.saveLoginResponse(result);
          const requested = this.route.snapshot.queryParamMap.get('volver') ?? '';
          const target = result.empresa === null
            ? '/plataforma'
            : /^\/(produccion|mi-trabajo|inventario|importaciones|administracion|asignaciones)(?:[?#]|$)/.test(requested)
              || /^\/calidad\/cajas\/[^/?#]+(?:[?#]|$)/.test(requested) ? requested : '/produccion';
          void this.router.navigateByUrl(target, { replaceUrl: true });
          return;
        }
        if (result.empresas.length === 0) {
          this.error.set('Tu cuenta no tiene empresas activas asignadas. Contacta al administrador.');
          return;
        }
        this.tenantSelection.set(result);
      },
      error: (error: HttpErrorResponse) => {
        this.submitting.set(false);
        this.error.set(error.error?.error ?? 'No fue posible iniciar sesión. Revisa los datos o la conexión.');
      },
    });
  }

  backToCredentials(): void {
    this.tenantSelection.set(null);
    this.selectedEmpresaId = '';
    this.error.set('');
  }

  toggleBootstrap(): void {
    this.bootstrapMode.update(value => !value);
    this.error.set('');
  }
}
