import { HttpErrorResponse } from '@angular/common/http';

const numbers = new Intl.NumberFormat('es-CO');
const dateTimes = new Intl.DateTimeFormat('es-CO', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'America/Bogota' });
const dates = new Intl.DateTimeFormat('es-CO', { dateStyle: 'medium', timeZone: 'America/Bogota' });
const times = new Intl.DateTimeFormat('es-CO', { timeStyle: 'short', timeZone: 'America/Bogota' });

/** API timestamps without an offset are UTC. */
export function parseApiDate(value: string | Date | null | undefined): Date | null {
  if (!value) return null;
  if (value instanceof Date) return value;
  const date = new Date(/(?:Z|[+-]\d{2}:\d{2})$/i.test(value) || /^\d{4}-\d{2}-\d{2}$/.test(value) ? value : `${value}Z`);
  return Number.isNaN(date.getTime()) ? null : date;
}

export function formatNumber(value: number | null | undefined): string {
  return value === null || value === undefined ? '—' : numbers.format(value);
}

export function formatDateTime(value: string | Date | null | undefined, empty = '—'): string {
  const date = parseApiDate(value);
  return date ? dateTimes.format(date) : empty;
}

export function formatDate(value: string | Date | null | undefined, empty = '—'): string {
  const date = parseApiDate(value);
  return date ? dates.format(date) : empty;
}

export function formatTime(value: string | Date | null | undefined, empty = ''): string {
  const date = parseApiDate(value);
  return date ? times.format(date) : empty;
}

/** Human duration between two timestamps, e.g. "2 h 15 min" or "3 d 4 h". */
export function formatDuration(from: string | Date | null | undefined, to: string | Date | null | undefined): string {
  const start = parseApiDate(from);
  const end = parseApiDate(to);
  if (!start || !end) return '—';
  const minutes = Math.max(0, Math.round((end.getTime() - start.getTime()) / 60_000));
  if (minutes < 60) return `${minutes} min`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours} h ${minutes % 60} min`;
  return `${Math.floor(hours / 24)} d ${hours % 24} h`;
}

export function percent(part: number | null | undefined, total: number | null | undefined): number {
  if (!total || !part) return 0;
  return Math.max(0, Math.min(100, Math.round((part / total) * 100)));
}

/** Local ISO date (yyyy-MM-dd) for date inputs. */
export function isoDate(date: Date): string {
  const pad = (value: number) => String(value).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

export function errorText(error: unknown, fallback: string): string {
  const response = error as HttpErrorResponse | undefined;
  if (typeof response?.error?.error === 'string') return response.error.error;
  const validation = response?.error?.errors as Record<string, string[]> | undefined;
  if (validation && typeof validation === 'object') {
    const detail = Object.values(validation).flat().filter(Boolean).join(' ');
    if (detail) return detail;
  }
  if (response?.status === 0) return 'No se pudo conectar con la API. Revisa que Docker esté activo.';
  if (response?.status === 403) return 'No tienes permiso para realizar esta acción.';
  if (response?.status === 404) return `${fallback} El recurso no existe o no está disponible.`;
  const title = typeof response?.error?.title === 'string' ? `: ${response.error.title}` : '';
  return response?.status ? `${fallback} (HTTP ${response.status}${title})` : fallback;
}

/** File format helpers: anything other than PDF blocks starting/closing a box in Quality. */
export function normalizedFormat(format: string | null | undefined): string {
  return (format ?? '').trim().replace(/^\./, '').toUpperCase();
}

export function isTiff(format: string | null | undefined): boolean {
  return ['TIF', 'TIFF', 'IMAGE/TIFF'].includes(normalizedFormat(format));
}

export function blockedFormatLabel(format: string | null | undefined): string {
  const value = normalizedFormat(format);
  if (isTiff(value)) return 'TIFF bloqueado';
  return value ? `${value} bloqueado` : 'Formato bloqueado';
}
