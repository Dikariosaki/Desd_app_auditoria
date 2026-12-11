import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AuthService } from './auth.service';

const key = 'desd.session.v2';
const session = () => ({
  accessToken: 'token', expiresAt: new Date(Date.now() + 60_000).toISOString(),
  user: { id: 7, username: 'calidad', role: 'user', isAdmin: false, isActive: true, isSuperAdmin: false },
  empresa: { id: 3, codigo: 'emp', nombre: 'Empresa', role: 'user' },
});

describe('AuthService persistence', () => {
  beforeEach(() => {
    localStorage.removeItem(key);
    sessionStorage.removeItem(key);
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  });
  afterEach(() => { localStorage.removeItem(key); sessionStorage.removeItem(key); });

  it('migrates the legacy sessionStorage session to localStorage and keeps the company', () => {
    sessionStorage.setItem(key, JSON.stringify(session()));
    const auth = TestBed.inject(AuthService);
    expect(auth.empresa()?.id).toBe(3);
    expect(sessionStorage.getItem(key)).toBeNull();
    expect(JSON.parse(localStorage.getItem(key)!).empresa.id).toBe(3);
  });

  it('follows logout and login performed in another tab', () => {
    localStorage.setItem(key, JSON.stringify(session()));
    const auth = TestBed.inject(AuthService);
    expect(auth.token()).toBe('token');
    window.dispatchEvent(new StorageEvent('storage', { key, newValue: null, storageArea: localStorage }));
    expect(auth.user()).toBeNull();
    const next = { ...session(), accessToken: 'other' };
    window.dispatchEvent(new StorageEvent('storage', { key, newValue: JSON.stringify(next), storageArea: localStorage }));
    expect(auth.token()).toBe('other');
  });
});
