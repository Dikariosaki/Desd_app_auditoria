# Propuesta: seguimiento de producción

## Por qué

Se necesita un aplicativo para estandarizar y dar seguimiento a la producción documental, consultar el trabajo por persona y ofrecer métricas de volumen y tiempo. La base existente `Desd_app` ya contiene cuentas y relaciones entre encargados y usuarios, además de tablas de otros módulos; la nueva funcionalidad debe integrarse sin alterar esos datos ni su estructura.

## Qué cambia

- Incorporar un inventario de unidades identificadas por `ID`, conservando los once campos del Excel de recepción como texto y sin perder ceros iniciales.
- Permitir importar el inventario, consultar una fila por `ID` y registrar manualmente IDs ausentes con una observación opcional.
- Permitir la carga de un segundo Excel con `ID` y `OBSERVACION`, reportando por fila los resultados y errores.
- Registrar inicio y finalización del trabajo para derivar duración y producción completada; el Excel de origen no contiene marcas de tiempo de procesamiento.
- Ofrecer búsqueda por usuario y un dashboard con volumen completado, evolución temporal y duración promedio, filtrados por rango de fechas y persona.
- Aplicar autorización en el servidor según `dbo.[user]`, `is_admin`, `role` y las relaciones `dbo.encargado_users` existentes.
- Añadir tablas propias del seguimiento mediante cambios compatibles e idempotentes, sin recrear, borrar ni modificar las tablas ajenas ya presentes en `Desd_app`.
- Implementar el backend en C# con Clean Architecture y el frontend en Angular con arquitectura por funcionalidades/ramas.

## Capacidades

### Nueva capacidad

- `seguimiento-produccion`: importación y consulta de producción, casos faltantes, observaciones, medición del trabajo, métricas y autorización por rol.

## Impacto

- Backend C#, frontend Angular y SQL Server `Desd_app`.
- Integración con `dbo.[user]` (`id`, `username`, `password`, `role`, `is_admin`, `is_active`, `created_at`, `updated_at`) y `dbo.encargado_users` (`encargado_id`, `user_id`, `created_at`). La app no debe crear una segunda identidad ni guardar contraseñas en claro.
- El esquema incluye además `result`, `result_item`, `result_file`, `result_status`, `result_prediction`, `result_duplicate`, vistas de resultados, `activity_event`, `allowed_ips` y `desd_schema_migrations`; el seguimiento no debe apropiarse de esos objetos ni cambiar su semántica.
- El seguimiento necesita persistencia propia para Produccion importados, lotes, observaciones/casos faltantes, asignación del líder a una cuenta y marcas de inicio/finalización.
- Los campos de Excel se guardan como texto; `ID` es obligatorio y único dentro del inventario. `RECEPCION PYS` conserva el valor original; una fecha sin año como `26-nov` no se completa por inferencia.
- La carga de inventario es atómica: si el archivo tiene errores, IDs repetidos o IDs ya existentes, no se inserta ninguna fila.
- Las métricas de duración solo usan Produccion con inicio y finalización; se usa tiempo transcurrido, no horas hábiles. La serie temporal usa la fecha de finalización.
- El acceso se limita por rol: administrador ve todo; encargado ve sus datos y los de usuarios relacionados en `dbo.encargado_users`; usuario ve su propio trabajo asignado. La autorización se valida en cada petición del backend.
