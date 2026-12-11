# Flujo coordinador, líder y calidad por cajas

## Why

Coordinación necesita distribuir y seguir cajas de producción, y Calidad necesita revisar sus expedientes con trazabilidad y validaciones de formato y resolución. Hoy el inventario, los vínculos de auditoría y el historial de asignación proporcionan los datos para ese flujo.

## What Changes

- Incorporar bandejas y métricas de coordinación, y asignación o reasignación desde Excel.
- Configurar el DPI mínimo por empresa y permitir excepciones justificadas.
- Organizar el trabajo de Calidad por Caja PROC, registrar apertura, inicio y cierre, y mantener el cierre individual.
- Exigir PDF para iniciar y finalizar y controlar el DPI al finalizar.
- Preparar una migración idempotente y verificar el flujo en `Desd_app_Pruebas`.

## Capabilities

### New Capabilities

- `coordinacion-cajas`: ámbito del coordinador, bandejas, métricas y asignación por Excel.
- `validacion-calidad-documental`: configuración, reglas PDF y DPI y excepciones.
- `trabajo-calidad-cajas`: bandeja, detalle, trazabilidad y métricas personales.

## Impact

API ASP.NET Core .NET 10, frontend Angular standalone y SQL Server. Se reutilizan el inventario, las cuentas y membresías existentes, y los vínculos con auditoría. La migración modifica tablas existentes y se registra en `dbo.desd_schema_migrations`.
