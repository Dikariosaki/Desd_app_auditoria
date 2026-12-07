import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { tap } from 'rxjs';
import { AuthService } from './auth.service';

export const authInterceptor: HttpInterceptorFn = (request, next) => {
  if (!request.url.startsWith('/api/') || ['/api/auth/login', '/api/auth/bootstrap'].includes(request.url)) {
    return next(request);
  }
  const auth = inject(AuthService);
  const token = auth.token();
  if (!token) return next(request);
  return next(request.clone({ setHeaders: { Authorization: `Bearer ${token}` } })).pipe(
    tap({ error: (error: HttpErrorResponse) => {
      if (error.status === 401 && auth.token() === token) auth.logout(true);
    } }),
  );
};
