# Trabajo de calidad por cajas

## ADDED Requirements

### Requirement: Bandeja y detalle de Caja PROC

`GET /api/production/quality/my-boxes` SHALL agrupar por Caja PROC los expedientes a cargo del usuario de Calidad en la empresa activa.

#### Scenario: Condiciones de bandeja y detalle de caja proc

- **WHEN** se ejecuta esta operaci?n en la empresa activa
- **THEN** Cada caja SHALL incluir `boxCode`, `recordCount`, `fileCount`, `totalPages`, `assignedAt` (asignación más reciente visible), estado `PENDIENTE`, `ABIERTA`, `EN_PROCESO` o `FINALIZADA`, `tracking` con `firstOpenedAt`, `lastOpenedAt`, `processingStartedAt`, `completedAt` y `validationSummary` con `hasBlockingTiff` (incluye no PDF), `lowDpiCount`, `approvedDpiOverridesCount` y `canClose`.
- **AND** `GET /api/production/quality/boxes/{boxCode}` SHALL devolver cabecera, trazabilidad con fechas y nombres de usuarios, datos del inventario Excel, notas, archivos y metadatos de auditoría (formato, DPI, páginas, OCR y tamaño), predicciones por página para rotación, inclinación, corte, legibilidad y blanco, y validaciones por archivo.
- **AND** La resolución de vínculos SHALL priorizar el archivo manual frente a la evidencia automática.
- **AND** La interfaz SHALL mostrar conteos de expedientes y archivos, fecha y hora exactas de asignación, estado y alertas rojas para formato, ámbar para DPI bajo y verdes para excepción aprobada.
- **AND** SHALL abrir `/calidad/cajas/:boxCode` en una nueva pestaña y conservar la sesión y empresa activa mediante el mecanismo de persistencia de la aplicación.
- **AND** El detalle SHALL mostrar línea de tiempo, tabla de expedientes y archivos, banners con los archivos afectados y botones de inicio y cierre deshabilitados según las reglas.

#### Scenario: Abrir una caja en nueva pestaña

- **WHEN** un usuario selecciona una caja de su bandeja
- **THEN** la nueva pestaña conserva el contexto autenticado, carga el detalle y registra la apertura automáticamente

### Requirement: Registrar apertura, inicio y cierre de caja

`POST /api/production/quality/boxes/{boxCode}/open` SHALL preservar la primera apertura, actualizar la última y registrar `BOX_OPENED` de forma idempotente ante reintentos.

#### Scenario: Condiciones de registrar apertura, inicio y cierre de caja

- **WHEN** se ejecuta esta operaci?n en la empresa activa
- **THEN** `POST .../{boxCode}/start` SHALL aplicar validación PDF, fijar el inicio de expedientes pendientes y registrar `BOX_STARTED` en la misma transacción.
- **AND** `POST .../{boxCode}/complete` SHALL aplicar validaciones PDF y DPI, marcar fechas y responsables del cierre en los expedientes autorizados y registrar `BOX_COMPLETED` únicamente al completar el último expediente de la caja.
- **AND** Un rechazo SHALL detallar archivos bloqueados sin cambiar el estado.
- **AND** `POST /api/production/records/{id}/complete` SHALL conservar el cierre individual, aplicar las mismas reglas y actualizar la trazabilidad derivada cuando termine el último expediente.
- **AND** Ninguna acción SHALL modificar registros de otra persona o empresa.
- **AND** Las operaciones SHALL conservar fechas y autores de los hitos ya confirmados y controlar cambios concurrentes.

#### Scenario: Abrir, recargar e iniciar

- **WHEN** el usuario abre la caja, reintenta la misma apertura e inicia con archivos PDF
- **THEN** se conserva la primera apertura, se evita duplicar el evento del reintento y se registra el inicio con hora y actor

#### Scenario: Cerrar el último expediente por la ruta individual

- **WHEN** el último expediente pendiente supera las reglas y se cierra individualmente
- **THEN** la caja queda finalizada y el evento de cierre identifica al usuario que la completó

### Requirement: Indicadores personales de Mi Trabajo

`GET /api/production/quality/my-work` SHALL aceptar `fromDate` y `toDate` opcionales y devolver `assignedBoxes`, `assignedFiles`, `processedBoxes`, `processedFiles` y `processedImages` para el usuario autenticado y la empresa activa.

#### Scenario: Condiciones de indicadores personales de mi trabajo

- **WHEN** se ejecuta esta operaci?n en la empresa activa
- **THEN** SHALL contar cajas y archivos asignados actualmente, cajas finalizadas atribuidas al usuario y archivos vinculados a expedientes cuyo `work_completed_by_user_id` sea el usuario.
- **AND** Las imágenes procesadas SHALL sumar `result_file.pages` de los archivos procesados.
- **AND** La interfaz SHALL mostrar las cinco tarjetas, filtro por fechas y tabla con las últimas cajas en curso y procesadas y sus tiempos de trazabilidad.

#### Scenario: Consultar la producción de un usuario

- **WHEN** se consulta un rango que contiene cierres propios y ajenos
- **THEN** solo los cierres atribuidos al usuario aportan a sus métricas procesadas
