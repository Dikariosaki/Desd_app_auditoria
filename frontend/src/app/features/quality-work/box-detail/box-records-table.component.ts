import { Component, input, signal } from '@angular/core';
import { AuditResultPage, ProductionInventoryFileDetail, ProductionRecord, QualityFileValidation, QualityRecordValidation } from '../../../core/models';
import { blockedFormatLabel, formatNumber, isTiff, normalizedFormat } from '../../../shared/format';
import { SkeletonComponent } from '../../../shared/skeleton.component';
import { StatusBadgeComponent } from '../../../shared/status-badge.component';

export interface BoxRecordRow {
  /** Expediente (caja + ID); `id` es el ID visible. */
  key: number;
  id: string;
  record: ProductionRecord | null;
  validation: QualityRecordValidation | null;
  pages: ProductionInventoryFileDetail | null;
  loading: boolean;
  predictionsLoading: boolean;
  error: string;
}

type Finding = 'rotation' | 'inclination' | 'crop' | 'legibility' | 'blank';

/** Detailed records of a box: inventory data, file format/DPI/pages/OCR and AI predictions per category. */
@Component({
  selector: 'app-box-records-table',
  standalone: true,
  imports: [SkeletonComponent, StatusBadgeComponent],
  templateUrl: './box-records-table.component.html',
})
export class BoxRecordsTableComponent {
  readonly rows = input.required<BoxRecordRow[]>();
  readonly expanded = signal<number | null>(null);
  readonly n = formatNumber;
  readonly isTiff = isTiff;
  readonly blockedLabel = blockedFormatLabel;
  readonly findings: { key: Finding; label: string }[] = [
    { key: 'rotation', label: 'Rotación' }, { key: 'inclination', label: 'Inclinación' }, { key: 'crop', label: 'Corte' },
    { key: 'legibility', label: 'Legibilidad' }, { key: 'blank', label: 'Blanco' },
  ];

  toggle(key: number): void { this.expanded.set(this.expanded() === key ? null : key); }

  files(row: BoxRecordRow): QualityFileValidation[] { return row.validation?.files ?? []; }

  format(file: QualityFileValidation): string { return normalizedFormat(file.normalizedFormat) || 'Sin dato'; }

  dpi(file: QualityFileValidation): string {
    if (file.dpiX === null && file.dpiY === null) return 'No detectado';
    return `${file.dpiX === null ? '—' : this.n(Math.round(file.dpiX))} × ${file.dpiY === null ? '—' : this.n(Math.round(file.dpiY))}`;
  }

  pages(row: BoxRecordRow): string {
    const files = this.files(row);
    if (!files.length) return row.pages?.totalPages === null || row.pages?.totalPages === undefined ? '—' : this.n(row.pages.totalPages);
    const known = files.filter(file => file.pages !== null);
    return known.length ? this.n(known.reduce((sum, file) => sum + (file.pages ?? 0), 0)) : '—';
  }

  ocr(row: BoxRecordRow): string {
    const values = this.files(row).map(file => file.hasOcr);
    if (!values.length || values.every(value => value === null)) return 'Sin dato';
    if (values.every(value => value === true)) return 'Sí';
    if (values.every(value => value === false)) return 'No';
    return 'Parcial';
  }

  predicted(row: BoxRecordRow): AuditResultPage[] {
    return (row.pages?.pages ?? []).map(page => page.prediction).filter((prediction): prediction is AuditResultPage => !!prediction);
  }

  count(row: BoxRecordRow, key: Finding): number | null {
    const predictions = this.predicted(row);
    return predictions.length ? predictions.filter(prediction => prediction[key]).length : null;
  }

  coverage(row: BoxRecordRow): string {
    const analyzed = this.predicted(row).length;
    const total = row.pages?.totalPages ?? row.pages?.pages.length ?? 0;
    const partial = (row.pages?.pageSize ?? Infinity) < (row.pages?.totalPages ?? 0);
    return `${this.n(analyzed)} de ${this.n(total)} páginas con predicción${partial ? ' (primer grupo de páginas)' : ''}`;
  }

  pageFindings(prediction: AuditResultPage | null | undefined): string {
    if (!prediction) return 'Sin predicción';
    const found = this.findings.filter(finding => prediction[finding.key]).map(finding => finding.label);
    return found.length ? found.join(', ') : 'Sin hallazgos';
  }

  confidence(prediction: AuditResultPage | null | undefined): string {
    if (!prediction) return '—';
    const scores = [prediction.rotationConfidence, prediction.inclinationConfidence, prediction.cropConfidence,
      prediction.legibilityConfidence, prediction.blankConfidence].filter((score): score is number => score != null);
    return scores.length ? `${this.n(Math.round(Math.min(...scores) * 10) / 10)} %` : '—';
  }
}
