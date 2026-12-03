import { Injectable, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, tap } from 'rxjs';
import { LoginResponse, SafeUser } from './models';

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly sessionState = signal<LoginResponse | null>(null);
  readonly session = this.sessionState.asReadonly();
  readonly user = () => this.sessionState()?.user ?? null;

  constructor(private readonly http: HttpClient) {}

  login(username: string, password: string): Observable<LoginResponse> {
    return this.http.post<LoginResponse>('/api/auth/login', { username, password }).pipe(tap(result => this.sessionState.set(result)));
  }

  bootstrapAdmin(username: string, password: string): Observable<LoginResponse> {
    return this.http.post<LoginResponse>('/api/auth/bootstrap', { username, password }).pipe(tap(result => this.sessionState.set(result)));
  }

  token(): string | null {
    return this.sessionState()?.accessToken ?? null;
  }

  setUser(user: SafeUser): void {
    const session = this.sessionState();
    if (session) this.sessionState.set({ ...session, user });
  }

  logout(): void {
    this.sessionState.set(null);
  }
}
