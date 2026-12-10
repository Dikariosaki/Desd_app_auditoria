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
- [x] 4.3 Comprobar endpoints y escenarios de aislamiento, permisos, concurrencia y trazabilidad contra `Desd_app_Pruebas`.
- [x] 4.4 Entregar un resumen de archivos, migración aplicada y resultados de compilación, pruebas y verificación.
