import { computed, Injectable, OnDestroy, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, tap } from 'rxjs';
import { AuthenticationResponse, LoginResponse, SafeUser, TenantSelectionResponse } from './models';

const storageKey = 'desd.session.v2';

function validSession(value: LoginResponse | null): value is LoginResponse {
  const user = value?.user;
  return typeof value?.accessToken === 'string' && value.accessToken.trim().length > 0
    && typeof value.expiresAt === 'string' && Date.parse(value.expiresAt) > Date.now()
    && !!user && Number.isInteger(user.id) && typeof user.username === 'string'
    && typeof user.role === 'string' && typeof user.isAdmin === 'boolean' && user.isActive === true
    && typeof user.isSuperAdmin === 'boolean'
    && (value.empresa === null
      ? user.isSuperAdmin
      : Number.isInteger(value.empresa?.id) && typeof value.empresa?.nombre === 'string');
}

@Injectable({ providedIn: 'root' })
export class AuthService implements OnDestroy {
  private readonly sessionState = signal<LoginResponse | null>(null);
  private expiryTimer?: ReturnType<typeof setTimeout>;
  readonly session = this.sessionState.asReadonly();
  readonly user = computed(() => this.session()?.user ?? null);
  readonly empresa = computed(() => this.session()?.empresa ?? null);
  readonly companyAdministration = computed(() => this.empresa()?.id === 0);
  readonly isAdmin = computed(() => this.user()?.isAdmin === true || ['admin', 'encargado', 'manager'].includes(this.user()?.role.toLowerCase() ?? ''));
  readonly isSuperAdmin = computed(() => this.user()?.isSuperAdmin === true);
  readonly isGlobalAdmin = computed(() => this.isSuperAdmin() && this.empresa() === null);
  readonly canImport = computed(() => this.isSuperAdmin() && (this.empresa()?.id ?? 0) > 0);
  readonly isQualityCoordinator = computed(() => this.isAdmin() && !this.isSuperAdmin() && (this.empresa()?.id ?? 0) > 0);
  readonly isQualityUser = computed(() => this.user()?.role === 'user' && !this.isAdmin() && (this.empresa()?.id ?? 0) > 0);
  readonly expired = signal(false);

  constructor(private readonly http: HttpClient) {
    try {
      const raw = sessionStorage.getItem(storageKey);
      if (raw === null) return;
      const saved = JSON.parse(raw);
      if (validSession(saved)) {
        this.sessionState.set(saved);
        this.scheduleExpiry();
      } else {
        this.logout(true);
      }
    } catch {
      this.logout();
    }
  }

  login(username: string, password: string): Observable<AuthenticationResponse> {
    return this.http.post<AuthenticationResponse>('/api/auth/login', { username, password });
  }

  bootstrapAdmin(username: string, password: string): Observable<AuthenticationResponse> {
    return this.http.post<AuthenticationResponse>('/api/auth/bootstrap', { username, password });
  }

  selectCompany(selectionToken: string, empresaId: number): Observable<LoginResponse> {
    return this.http.post<LoginResponse>('/api/auth/select-company', { selectionToken, empresaId })
      .pipe(tap(result => this.save(result)));
  }

  enterCompany(empresaId: number): Observable<LoginResponse> {
    return this.selectCompany('global-admin', empresaId);
  }

  saveLoginResponse(session: LoginResponse): void { this.save(session); }

  token(): string | null {
    const session = this.session();
    if (session && Date.parse(session.expiresAt) <= Date.now()) this.logout(true);
    return this.session()?.accessToken ?? null;
  }

  setUser(user: SafeUser): void {
    const session = this.session();
    if (session) this.save({ ...session, user });
  }

  private save(session: LoginResponse): void {
    if (!validSession(session)) throw new Error('La sesión recibida no es válida.');
    try {
      sessionStorage.setItem(storageKey, JSON.stringify(session));
    } catch {
      // Storage may be unavailable in private or restricted browsing.
      this.removeStoredSession();
    }
    this.expired.set(false);
    this.sessionState.set(session);
    this.scheduleExpiry();
  }

  private scheduleExpiry(): void {
    clearTimeout(this.expiryTimer);
    const session = this.session();
    if (!session) return;
    const remaining = Date.parse(session.expiresAt) - Date.now();
    if (remaining <= 0) {
      this.logout(true);
      return;
    }
    this.expiryTimer = setTimeout(() => this.scheduleExpiry(), Math.min(remaining, 2_147_483_647));
  }

  private removeStoredSession(): void {
    try { sessionStorage.removeItem(storageKey); } catch { /* Storage is disabled. */ }
  }

  logout(expired = false): void {
    clearTimeout(this.expiryTimer);
    this.removeStoredSession();
    this.expired.set(expired);
    this.sessionState.set(null);
  }

  ngOnDestroy(): void { clearTimeout(this.expiryTimer); }
}
