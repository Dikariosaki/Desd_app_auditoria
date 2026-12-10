# Coordinación de cajas

## ADDED Requirements

### Requirement: Alcance y bandejas del coordinador

El sistema SHALL resolver el líder del inventario Excel por `empresa_id` y `leader_key` normalizado mediante `production_leader_user`, conservando el vínculo con `leader_name` y el importador existente.

#### Scenario: Condiciones de alcance y bandejas del coordinador

- **WHEN** se ejecuta esta operaci?n en la empresa activa
- **THEN** Los endpoints `GET /api/production/coordinator/boxes` y `GET /api/production/coordinator/summary` SHALL usar la empresa activa y el ámbito del coordinador.
- **AND** La interfaz SHALL mostrar **Mis Cajas como Líder** (mapeos del líder o equipos de `encargado_users`), **Cajas a mi Nombre** (expedientes pendientes asignados al coordinador) y **Asignadas por Usuario** (analistas dentro de su ámbito).
- **AND** SHALL distinguir cajas pendientes de redistribuir y mostrar y filtrar por responsable, fecha y hora de asignación, avance, trazabilidad y alertas.

#### Scenario: Consultar las tres bandejas

- **WHEN** un coordinador con cajas propias, cajas a su nombre y cajas distribuidas abre su menú
- **THEN** cada bandeja muestra las cajas elegibles de su ámbito sin incluir datos de otra empresa ni de equipos no autorizados

### Requirement: Indicadores de coordinación

`GET /api/production/coordinator/dashboard` SHALL aceptar filtros opcionales de líder, responsable y fechas.

#### Scenario: Condiciones de indicadores de coordinación

- **WHEN** se ejecuta esta operaci?n en la empresa activa
- **THEN** SHALL devolver `totalBoxes`, `completedBoxes`, `pendingBoxes`, `totalFiles`, `processedFiles`, `pendingFiles`, `processedPages` y `totalPages`.
- **AND** Una caja está realizada cuando todos sus expedientes están cerrados en Calidad.
- **AND** Archivos procesados son los vinculados a expedientes cerrados, con desglose separado de estado externo `COMPLETED` si aplica.
- **AND** Los pendientes se obtienen restando los realizados al total.
- **AND** Las páginas se suman a partir de los archivos efectivos.
- **AND** La interfaz SHALL mostrar siete tarjetas compactas en grupos de cajas y archivos/páginas, con conteos y porcentaje de páginas procesadas.

#### Scenario: Caja parcialmente cerrada

- **WHEN** una caja contiene dos expedientes, uno cerrado y otro pendiente
- **THEN** la caja cuenta como pendiente y el archivo del expediente cerrado, si existe, aporta al total procesado de archivos y páginas

### Requirement: Distribución por Excel

La API SHALL exponer `GET /api/production/assignments/template` y `POST /api/production/assignments/import-excel`.

#### Scenario: Condiciones de distribución por excel

- **WHEN** se ejecuta esta operaci?n en la empresa activa
- **THEN** SHALL aceptar un `.xlsx` de una hoja, hasta 10 000 filas y 10 MB, sin fórmulas.
- **AND** Los encabezados se comparan sin tildes ni distinción de mayúsculas: `CAJA PROC` o `CAJA`, `ID` opcional, `USUARIO` (username o ID de usuario) y `OBSERVACION` opcional.
- **AND** Un ID vacío aplica a toda la caja y un ID informado solo al expediente de esa caja.
- **AND** El sistema SHALL verificar caja e ID en la empresa activa, cuenta y membresía activas con rol operativo, y ámbito de caja y destinatario para el coordinador.
- **AND** SHALL proteger el trabajo iniciado o finalizado, usar `concurrency_token` y guardar `assigned_user_id`, `assigned_at` en UTC, historial por expediente en `production_assignment_history`, auditoría de acciones críticas y lote `production_import.kind = 'assignment'` en la misma transacción.
- **AND** SHALL retornar `acceptedRows`, `rejectedRows` y errores por fila.
- **AND** La interfaz SHALL permitir descargar la plantilla, cargar el archivo, revisar el resultado con motivos y refrescar las bandejas y métricas.

#### Scenario: Importar filas válidas y rechazadas

- **WHEN** se sube una fila válida para toda una caja y otra con usuario inactivo, caja desconocida o fuera del ámbito
- **THEN** la primera actualiza los expedientes elegibles de la caja con historial y la segunda informa su error sin modificar asignaciones

#### Scenario: Detectar conflicto concurrente

- **WHEN** un expediente comienza a revisarse entre la lectura y la escritura de la asignación
- **THEN** el responsable vigente se conserva y la fila informa el conflicto

### Requirement: Asignación de cajas a coordinadores por el Administrador

El Administrador (super-admin con empresa activa) SHALL poder asignar cajas completas a un coordinador de calidad activo de la empresa, por pantalla o Excel, y el coordinador SHALL ver y repartir a usuarios de calidad únicamente las cajas que le asignaron.

#### Scenario: Asignar y aislar por coordinador

- **WHEN** el Administrador asigna una caja a un coordinador
- **THEN** solo ese coordinador la ve en su tablero, bandejas y asignaciones, y otro coordinador no

#### Scenario: Caja ajena

- **WHEN** un coordinador intenta asignar a calidad un expediente de una caja que no le pertenece
- **THEN** la operación responde `forbidden` y no cambia la asignación

#### Scenario: Reasignar o quitar coordinador

- **WHEN** el Administrador reasigna o quita el coordinador de una caja
- **THEN** se conserva la asignación a calidad ya hecha y el cambio queda registrado en el historial

#### Scenario: Solo el Administrador asigna coordinadores

- **WHEN** un coordinador o usuario de calidad intenta asignar una caja a un coordinador
- **THEN** recibe 403

#### Scenario: Excel de coordinadores

- **WHEN** se sube un archivo con cajas desconocidas, coordinadores inexistentes o cajas repetidas
- **THEN** esas filas se rechazan con su motivo y las válidas se aplican
