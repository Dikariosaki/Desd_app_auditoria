import { Component, DestroyRef, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { AssignmentImportSummary } from '../../core/models';
import { errorText, formatNumber } from '../../shared/format';
import { ModalComponent } from '../../shared/modal.component';
import { ToastService } from '../../shared/toast.service';

const maxBytes = 10 * 1024 * 1024;

/** Two-step Excel assignment: 1) download the template, 2) upload it and review accepted rows and per-row errors. */
@Component({
  selector: 'app-assignment-excel-dialog',
  standalone: true,
  imports: [ModalComponent],
  templateUrl: './assignment-excel-dialog.component.html',
})
export class AssignmentExcelDialogComponent {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  readonly open = input(false);
  /** 'quality' assigns boxes to quality users (coordinator); 'coordinator' assigns boxes to coordinators (administrator). */
  readonly kind = input<'quality' | 'coordinator' | 'loaded' | 'users' | 'names'>('quality');
  /** Solo para 'names' con administrador global: empresa cuyos usuarios se actualizan. */
  readonly empresaId = input<number | null>(null);
  readonly closed = output<void>();
  readonly imported = output<AssignmentImportSummary>();
  readonly step = signal<1 | 2>(1);
  readonly downloading = signal(false);
  readonly uploading = signal(false);
  readonly file = signal<File | null>(null);
  readonly fileError = signal('');
  readonly result = signal<AssignmentImportSummary | null>(null);
  readonly dragging = signal(false);
  readonly number = formatNumber;

  close(): void {
    if (this.uploading()) return;
    this.step.set(1);
    this.file.set(null);
    this.fileError.set('');
    this.result.set(null);
    this.closed.emit();
  }

  downloadTemplate(withRecords = false): void {
    if (this.downloading()) return;
    this.downloading.set(true);
    const coordinator = this.kind() === 'coordinator';
    const loaded = this.kind() === 'loaded';
    const users = this.kind() === 'users';
    const names = this.kind() === 'names';
    (names ? this.api.userNamesTemplate() : users ? this.api.usersTemplate() : loaded ? this.api.loadedBoxesTemplate() : coordinator ? this.api.coordinatorAssignmentTemplate() : withRecords ? this.api.coordinatorRecordsTemplate() : this.api.assignmentTemplate()).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.downloading.set(false))).subscribe({
      next: blob => {
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = names ? 'plantilla-nombres-usuarios.xlsx' : users ? 'plantilla-usuarios.xlsx' : loaded ? 'plantilla-cajas-cargadas.xlsx' : coordinator ? 'plantilla-lideres-operativos.xlsx' : withRecords ? 'cajas-asignadas.xlsx' : 'plantilla-asignaciones.xlsx';
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        this.toast.success('Plantilla descargada', 'Complétala y súbela en el paso 2.');
        this.step.set(2);
      },
      error: error => this.toast.error('No se pudo descargar la plantilla', errorText(error, 'Intenta de nuevo.')),
    });
  }

  pick(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.select(input.files?.[0] ?? null);
    input.value = '';
  }

  drop(event: DragEvent): void {
    event.preventDefault();
    this.dragging.set(false);
    if (!this.uploading()) this.select(event.dataTransfer?.files?.[0] ?? null);
  }

  select(file: File | null): void {
    this.result.set(null);
    this.fileError.set('');
    if (!file) { this.file.set(null); return; }
    if (!file.name.toLowerCase().endsWith('.xlsx')) {
      this.file.set(null);
      this.fileError.set('El archivo debe ser un libro de Excel .xlsx.');
      return;
    }
    if (file.size > maxBytes) {
      this.file.set(null);
      this.fileError.set('El archivo supera el límite de 10 MB.');
      return;
    }
    this.file.set(file);
  }

  upload(): void {
    const file = this.file();
    if (!file || this.uploading()) return;
    this.uploading.set(true);
    this.result.set(null);
    (this.kind() === 'names' ? this.api.uploadUserNames(file, this.empresaId()) : this.kind() === 'users' ? this.api.uploadUsers(file) : this.kind() === 'loaded' ? this.api.uploadLoadedBoxes(file) :this.kind() === 'coordinator' ? this.api.uploadCoordinatorAssignments(file) : this.api.uploadAssignments(file)).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.uploading.set(false))).subscribe({
      next: result => {
        this.result.set(result);
        this.imported.emit(result);
        if (result.rejectedRows) this.toast.warning(`${result.acceptedRows} filas aplicadas, ${result.rejectedRows} rechazadas`, 'Revisa la tabla de errores.');
        else if (result.warnings?.length) this.toast.warning('Asignaciones aplicadas con avisos', `${result.acceptedRows} filas aceptadas; revisa los avisos.`);
        else this.toast.success('Asignaciones aplicadas', `${result.acceptedRows} filas aceptadas.`);
      },
      error: error => {
        const summary = error?.error as AssignmentImportSummary | undefined;
        if (summary && Array.isArray(summary.errors)) {
          this.result.set(summary);
          this.toast.error('El archivo tiene errores', 'No se aplicó ninguna fila. Corrige y vuelve a subirlo.');
        } else {
          this.toast.error('No se pudo importar el archivo', errorText(error, 'Intenta de nuevo.'));
        }
      },
    });
  }

  /** CSV detallado (UTF-8 con BOM, «;» para Excel en español): una fila por fila del Excel, asignada o no. */
  downloadDetails(): void {
    const details = this.result()?.details;
    if (!details?.length) return;
    this.saveCsv('detalle-asignacion-cajas',
      ['Fila', 'Caja PROC', 'Caja PYS', 'Documento', 'Nombre', 'Líder', 'Estado', 'Expedientes asignados', 'Líder escrito en expedientes', 'Líder operativo asignado en expedientes', 'Detalle'],
      details.map(row => [row.rowNumber, row.box, row.pysBox, row.document, row.name, row.leader, row.status, row.assignedRecords, row.leaderWritten, row.coordinatorAssigned, row.detail]));
  }

  /** CSV de los documentos sin cuenta de digitalizador, para crearlas. */
  downloadMissing(): void {
    const missing = this.result()?.missingUsers;
    if (!missing?.length) return;
    this.saveCsv('usuarios-por-crear', ['Documento (usuario)', 'Nombre', 'Filas', 'Cajas'],
      missing.map(user => [user.document, user.name, user.rows, user.boxes.join(', ')]));
  }

  copyMissing(): void {
    const missing = this.result()?.missingUsers;
    if (!missing?.length) return;
    void navigator.clipboard.writeText(missing.map(user => user.document).join('\n'))
      .then(() => this.toast.success('Cédulas copiadas', `${missing.length} usuarios por crear.`));
  }

  private saveCsv(name: string, headers: string[], rows: unknown[][]): void {
    const cell = (value: unknown) => `"${String(value ?? '').replace(/"/g, '""')}"`;
    const lines = [headers.map(cell).join(';'), ...rows.map(row => row.map(cell).join(';'))];
    const url = URL.createObjectURL(new Blob(['﻿' + lines.join('\r\n')], { type: 'text/csv;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = `${name}-${new Date().toISOString().slice(0, 10)}.csv`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }

  fileSize(bytes: number): string {
    return bytes < 1024 * 1024 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`;
  }
}
