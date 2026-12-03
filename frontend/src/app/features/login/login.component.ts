import { CommonModule } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { AuthService } from '../../core/auth.service';

@Component({
  selector: 'app-login',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './login.component.html',
  styleUrl: './login.component.scss',
})
export class LoginComponent {
  private readonly auth = inject(AuthService);
  readonly bootstrapMode = signal(false);
  readonly submitting = signal(false);
  readonly error = signal('');
  username = '';
  password = '';

  submit(): void {
    this.submitting.set(true);
    this.error.set('');
    const request = this.bootstrapMode()
      ? this.auth.bootstrapAdmin(this.username, this.password)
      : this.auth.login(this.username, this.password);
    request.subscribe({
      next: () => { this.submitting.set(false); },
      error: (error: HttpErrorResponse) => {
        this.submitting.set(false);
        this.error.set(error.error?.error ?? 'No fue posible iniciar sesión. Revisa los datos o la conexión.');
      },
    });
  }

  toggleBootstrap(): void {
    this.bootstrapMode.update(value => !value);
    this.error.set('');
  }
}
