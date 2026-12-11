# Tareas

## 1. Migración SQL

- [x] 1.1 Revisar las tablas existentes de `Desd_app_Pruebas` y las referencias disponibles en `activity_event`.
- [x] 1.2 Crear un script idempotente en `backend/database/` con columnas, constraints, FKs e índices necesarios, y registro en `dbo.desd_schema_migrations`.
- [x] 1.3 Aplicar el script en `Desd_app_Pruebas`, repetirlo y comprobar que datos y esquema se conservan.

## 2. Backend

- [x] 2.1 Extender entidad, DTOs, persistencia y endpoints de empresa con `minDpi` y sus permisos.
- [x] 2.2 Resolver liderazgo por empresa al importar inventario y exponer bandejas, resumen y dashboard de coordinación.
- [x] 2.3 Implementar `AssignmentSpreadsheetReader`, plantilla e importación Excel con validaciones, lote, historial y control de concurrencia.
- [x] 2.4 Implementar `QualityValidationService`, comprobaciones PDF/DPI, detalle de bloqueos, aprobación y revocación auditadas.
- [x] 2.5 Implementar lista y detalle de cajas de Calidad, apertura, inicio y cierre transaccionales, y cierre individual compatible.
- [x] 2.6 Implementar los cinco indicadores de «Mi Trabajo», filtros por fecha y resumen de actividad.

## 3. Frontend

- [x] 3.1 Añadir «DPI mínimo permitido» al formulario de empresas y la ayuda sobre cero o vacío.
- [x] 3.2 Añadir al menú de coordinación siete tarjetas, las tres bandejas de cajas, descarga y carga Excel con resultados por fila y refresco, y aprobación de DPI con motivo.
- [x] 3.3 Mostrar cajas asignadas con conteos, hora de asignación, estado y alertas. Abrir el detalle en otra pestaña con sesión y empresa activa.
- [x] 3.4 Mostrar línea de tiempo, expedientes, notas, archivos, predicciones y alertas. Conectar apertura automática e inicio y cierre.
- [x] 3.5 Añadir «Mi Trabajo» con selector de fechas, cinco tarjetas y tabla de cajas en curso y procesadas.

## 4. Verificación y entrega

- [x] 4.1 Ejecutar `dotnet build` y `dotnet test`. Cubrir PDF/no PDF, DPI bajo y excepción, Excel con historial, apertura/inicio/cierre y exactitud de KPI.
- [x] 4.2 Ejecutar `npm run build` en `frontend/` y verificar la ruta de nueva pestaña, recuperación de sesión y componentes.
- [ ] 4.3 Comprobar endpoints y escenarios de aislamiento, permisos, concurrencia y trazabilidad contra `Desd_app_Pruebas`. Pendiente de repetir: en la auditoría del 2026-12-10 SQL Server (`localhost:11431`) no estaba disponible, por lo que la migración 11 y las consultas SQL nuevas solo se compilaron.
- [x] 4.4 Entregar un resumen de archivos, migración aplicada y resultados de compilación, pruebas y verificación.

## 5. Auditoría y cierre de brechas

- [x] 5.1 Corregir «Mi Trabajo»: cajas y archivos asignados se limitan al usuario actual y a su empresa.
- [x] 5.2 Persistir `minDpi` al actualizar empresas y permitir que el Admin de la empresa activa lo edite con `GET/PUT api/admin/company/settings`.
- [x] 5.3 Unificar «páginas procesadas» (suma de `result_file.pages` por archivo distinto en registros cerrados) y añadir `GET api/production/coordinator/analysts` con carga y avance por analista.
- [x] 5.4 Eliminar el N+1 de la bandeja de Calidad y cubrir con pruebas KPI, Mi Trabajo, Excel, trazabilidad, PDF/DPI y excepciones.
- [x] 5.5 Mantener la sesión en `localStorage` con sincronización entre pestañas y permitir al coordinador abrir el detalle de caja en lectura con aprobación de DPI.
- [x] 5.6 Rediseñar la interfaz: toasts, insignias de estado/alerta, esqueletos, modal de Excel en dos pasos, modal de excepción DPI, línea de tiempo y bandejas filtrables.
- [x] 5.7 Optimizar consultas: la vista `production_load_evidence` interpreta un item de `result_item` por archivo (migración 12) en vez de 284 mil con OPENJSON, y el dashboard del coordinador materializa la evidencia una vez. Vista de ~3,8 s a ~0,45 s con resultado idéntico; Mi Trabajo ~0,5 s por consulta y dashboard ~0,6 s.
- [x] 5.8 Dividir `EfProductionRepository` (2.157 líneas) en clases parciales por área en `Persistence/Repository/` (Users, Empresas, Entries, Quality, Coordinator, Inventory, Imports, Audit, Sql); sin cambios de comportamiento.
- [x] 5.9 Separar `IProductionRepository`/`EfProductionRepository` en 9 interfaces y clases por área (User, Empresa, Entry, Quality, Coordinator, Inventory, Import, Assignment, Audit) con helpers compartidos en `Persistence/Repositories/Shared`; servicios, DI y pruebas adaptados sin cambios de comportamiento.

## 6. Cascada Administrador → Coordinador → Usuario de calidad

- [x] 6.1 Migración 13: columnas `coordinator_user_id`, `coordinator_assigned_at`, `coordinator_assigned_by_user_id` en `production_record` con 2 FK e índice por empresa y coordinador (sin tablas nuevas).
- [x] 6.2 El Administrador asigna cajas completas a un coordinador por pantalla (`coordinacion`) y Excel; cada cambio queda en `activity_event` (`COORDINATOR_ASSIGNED`/`COORDINATOR_UNASSIGNED`).
- [x] 6.3 El coordinador solo ve, mide y reparte a calidad las cajas que le asignaron; el resto responde `forbidden`.
- [ ] 6.4 Ejecutar `dotnet test` en un equipo sin bloqueo de Windows Application Control y la verificación manual de punta a punta.
