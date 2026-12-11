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

/** Storage access can throw (private browsing, blocked cookies); every access is guarded. */
function storageArea(kind: 'localStorage' | 'sessionStorage'): Storage | null {
  try { return typeof window === 'undefined' ? null : window[kind]; } catch { return null; }
}

function readStored(storage: Storage | null): string | null {
  try { return storage?.getItem(storageKey) ?? null; } catch { return null; }
}

function writeStored(storage: Storage | null, value: string): boolean {
  try {
    if (!storage) return false;
    storage.setItem(storageKey, value);
    return true;
  } catch {
    return false;
  }
}

function removeStored(storage: Storage | null): void {
  try { storage?.removeItem(storageKey); } catch { /* Storage is disabled. */ }
}

function parseSession(raw: string | null): LoginResponse | null | 'invalid' {
  if (raw === null) return null;
  try {
    const saved = JSON.parse(raw);
    return validSession(saved) ? saved : 'invalid';
  } catch {
    return 'invalid';
  }
}

@Injectable({ providedIn: 'root' })
export class AuthService implements OnDestroy {
  private readonly sessionState = signal<LoginResponse | null>(null);
  private expiryTimer?: ReturnType<typeof setTimeout>;
  private readonly storageListener = (event: StorageEvent) => this.syncFromOtherTab(event);
  readonly session = this.sessionState.asReadonly();
  readonly user = computed(() => this.session()?.user ?? null);
  readonly empresa = computed(() => this.session()?.empresa ?? null);
  readonly companyAdministration = computed(() => this.empresa()?.id === 0);
  readonly isAdmin = computed(() => this.user()?.isAdmin === true || ['admin', 'encargado', 'manager', 'coordinador de calidad', 'coordinator'].includes(this.user()?.role.toLowerCase() ?? ''));
  readonly isSuperAdmin = computed(() => this.user()?.isSuperAdmin === true);
  readonly isGlobalAdmin = computed(() => this.isSuperAdmin() && this.empresa() === null);
  readonly canImport = computed(() => this.isSuperAdmin() && (this.empresa()?.id ?? 0) > 0);
  readonly isQualityCoordinator = computed(() => this.isAdmin() && !this.isSuperAdmin() && !['encargado', 'manager'].includes(this.user()?.role.toLowerCase() ?? '') && (this.empresa()?.id ?? 0) > 0);
  readonly canViewCoordinatorDashboard = computed(() => this.isQualityCoordinator() || this.canImport());
  readonly isQualityUser = computed(() => this.user()?.role === 'user' && !this.isAdmin() && (this.empresa()?.id ?? 0) > 0);
  /** Coordinators and company admins can open a quality box in read mode (and approve DPI exceptions). */
  readonly canReadQualityBoxes = computed(() => this.isQualityUser() || ((this.isQualityCoordinator() || this.isAdmin()) && (this.empresa()?.id ?? 0) > 0));
  readonly expired = signal(false);

  constructor(private readonly http: HttpClient) {
    this.restore();
    try { window.addEventListener('storage', this.storageListener); } catch { /* No window available. */ }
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

  /**
   * Restores the session from localStorage so new tabs (window.open) and reloads keep the user and the
   * selected company. Older builds stored it in sessionStorage: that copy is migrated once and removed.
   */
  private restore(): void {
    const local = storageArea('localStorage');
    const legacy = storageArea('sessionStorage');
    let raw = readStored(local);
    const legacyRaw = readStored(legacy);
    if (legacyRaw !== null) {
      removeStored(legacy);
      if (raw === null) {
        raw = legacyRaw;
        writeStored(local, legacyRaw);
      }
    }
    const saved = parseSession(raw);
    if (saved === null) return;
    if (saved === 'invalid') {
      this.logout(true);
      return;
    }
    this.sessionState.set(saved);
    this.scheduleExpiry();
  }

  /** Mirrors login, company switch and logout performed in another tab. */
  private syncFromOtherTab(event: StorageEvent): void {
    if (event.key !== null && event.key !== storageKey) return;
    const local = storageArea('localStorage');
    if (event.storageArea && local && event.storageArea !== local) return;
    const next = parseSession(event.key === null ? null : event.newValue);
    if (next === null || next === 'invalid') {
      if (!this.sessionState()) return;
      clearTimeout(this.expiryTimer);
      this.expired.set(false);
      this.sessionState.set(null);
      return;
    }
    const current = this.sessionState();
    if (current && JSON.stringify(current) === JSON.stringify(next)) return;
    this.expired.set(false);
    this.sessionState.set(next);
    this.scheduleExpiry();
  }

  private save(session: LoginResponse): void {
    if (!validSession(session)) throw new Error('La sesión recibida no es válida.');
    // Storage may be unavailable in private or restricted browsing; the session then lives in memory only.
    if (!writeStored(storageArea('localStorage'), JSON.stringify(session))) this.removeStoredSession();
    removeStored(storageArea('sessionStorage'));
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
    removeStored(storageArea('localStorage'));
    removeStored(storageArea('sessionStorage'));
  }

  logout(expired = false): void {
    clearTimeout(this.expiryTimer);
    this.removeStoredSession();
    this.expired.set(expired);
    this.sessionState.set(null);
  }

  ngOnDestroy(): void {
    clearTimeout(this.expiryTimer);
    try { window.removeEventListener('storage', this.storageListener); } catch { /* No window available. */ }
  }
}
