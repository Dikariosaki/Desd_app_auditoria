# Diseño

## Context

El inventario se importa desde Excel y usa `(empresa_id, id)` como clave lógica del expediente. Una caja se identifica por `(empresa_id, TRIM(processing_box))`. Los archivos se resuelven con prioridad de `production_file_link` sobre `production_load_evidence`. El estado externo de auditoría y el cierre humano son independientes.

## Goals / Non-Goals

Entregar el flujo Administrador → Coordinador/Líder → Usuario de Calidad, con trazabilidad, reglas configurables y métricas comprobables. Se conserva el esquema existente sin crear, recrear ni eliminar tablas.

## Decisions

**Persistencia.** El documento de origen menciona `production_box_tracking` y `production_file_dpi_override`, que contradicen la restricción de no crear tablas. Esta propuesta usa `production_record`, `result_file` y `activity_event`. Las verificaciones de esquema se ajustan a las columnas de esas tablas. Una sola migración idempotente en `backend/database/` agrega:

- `dbo.empresa.min_dpi INT NULL` con `CK_empresa_min_dpi CHECK (min_dpi IS NULL OR min_dpi >= 0)`.
- `dbo.result_file.dpi_approved_by_user_id INT NULL` con FK a `dbo.[user](id)`, `dpi_approved_at_utc DATETIMEOFFSET(7) NULL` y `dpi_approval_reason NVARCHAR(500) NULL`.
- `dbo.production_record.work_opened_at DATETIMEOFFSET(7) NULL` y `work_opened_by_user_id INT NULL` con FK a `dbo.[user](id)`. Se conservan `work_started_at`, `work_completed_at`, `work_completed_by_user_id` y `concurrency_token`.
- En `activity_event`, usar las referencias disponibles para registrar empresa, actor y objetivo. Si el esquema de pruebas carece de campos para filtrar por empresa o identificar inequívocamente expediente, resultado y archivo, agregar las columnas requeridas en la misma migración, sin inferir referencias para datos históricos.

**Alcance y roles.** Obtener el tenant de la sesión. Consultas, comandos y vistas se limitan por empresa y los índices nuevos incorporan el tenant en las claves de negocio. Verificar además el ámbito del líder o equipo. El administrador autorizado importa inventario, y `production_leader_user` relaciona el nombre normalizado con la cuenta del líder en la misma empresa. Conservar esa relación explícita sin sobrescribir asignaciones. La configuración conserva `/api/admin/companies`, ruta existente, y añade la ruta solicitada `/api/empresas` con el mismo contrato y controles de acceso.

**Asignación por Excel.** Reutilizar las reglas de asignación existentes y proteger expedientes iniciados o cerrados, incluso si cambian durante la importación. Validar cada fila con su caja y su ID, rechazar el solapamiento entre filas que pretenden asignar un mismo expediente y devolver errores por fila. Una fila de caja solo se acepta si todos sus expedientes superan las validaciones. Guardar cambios aceptados, lote e historial de forma atómica, usando UTC y control de concurrencia. Conservar la observación opcional en la trazabilidad.

**Excepciones DPI.** La aprobación vigente se guarda en el archivo y se valida contra el expediente y archivo efectivos de la empresa. Como la fila de archivo admite una aprobación vigente, su alcance por expediente se comprueba con el evento de aprobación correspondiente y se exige aprobar nuevamente si cambia el vínculo. La revocación limpia las columnas y registra `DPI_OVERRIDE_REVOKED`, conservando `DPI_OVERRIDE_APPROVED` para las aprobaciones. El código HTTP de formato bloqueado se normaliza a `ONLY_PDF_ALLOWED`. DPI desconocido genera alerta. Un eje conocido por debajo del mínimo bloquea el cierre si falta aprobación.

**Trazabilidad de caja.** La primera apertura de cada expediente se conserva en `production_record`. La primera apertura de caja es el mínimo de esas fechas y la última proviene del último `BOX_OPENED` de la empresa y caja. Reintentos de la misma apertura no duplican el evento y una apertura posterior actualiza la última fecha. El inicio es el mínimo de `work_started_at`. La finalización es el máximo de `work_completed_at` únicamente cuando todos los expedientes están completos. Para atribuir el cierre de caja, registrar el actor que completa el último expediente, también cuando lo hace por el cierre individual. El actor de inicio y cierre se recupera de la auditoría o los campos existentes según corresponda. Si una referencia histórica carece de actor, indicar que no está registrado.

**Cajas con varios responsables.** Calidad ve y cambia sus expedientes asignados. El detalle global y las cifras de coordinación respetan su ámbito autorizado. Una acción de Calidad nunca cambia expedientes ajenos y una caja completa solo se reconoce al cerrar el último expediente de toda la caja.

**Importación Excel.** Las filas inválidas (usuario o caja desconocidos, expediente iniciado o cerrado, solapamientos) se rechazan por fila con número y motivo y el resto se aplica. Un conflicto de `concurrency_token` revierte todo el lote y conserva al responsable actual.

**Métricas.** Contar cajas no vacías por código normalizado y archivos efectivos distintos por `result_file.id`. Cuando hay filtros, la selección de cajas respeta su ámbito y el estado de caja completa se calcula con todos sus expedientes. Para cierres de «Mi Trabajo» aplicar filtros de fecha a las fechas de cierre, y para asignaciones actuales a la fecha de asignación. Las páginas procesadas suman `result_file.pages` una vez por archivo cuando algún expediente vinculado está cerrado. Guardar fechas en UTC y mostrar la hora local en la interfaz.

## Migration Plan

Aplicar la migración dos veces en `Desd_app_Pruebas` para verificar idempotencia, comprobar restricciones, FKs, índices y registro en `dbo.desd_schema_migrations`, y desplegar primero API y luego frontend compatibles. La migración conserva los datos históricos y deja nulos los datos nuevos desconocidos.
