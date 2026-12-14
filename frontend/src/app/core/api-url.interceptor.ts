import { HttpInterceptorFn } from '@angular/common/http';
import { environment } from '../../environments/environment';

/** Las llamadas se escriben como /api/...; aquí se apuntan a la URL de la API del entorno. Debe ir después del de auth. */
export const apiUrlInterceptor: HttpInterceptorFn = (request, next) =>
  request.url.startsWith('/api/')
    ? next(request.clone({ url: environment.apiUrl + request.url.slice('/api'.length) }))
    : next(request);
