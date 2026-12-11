# Reconstruir la base de pruebas de auditoría

> **Camino corto:** con la API en la arquitectura DBML basta **un solo archivo**, [`15_migracion_completa.sql`](15_migracion_completa.sql), sobre un clon de `Desd_app`. Reemplaza los pasos 2 a 16c y `14_arquitectura_dbml.sql` (ya no se necesitan 05, 06, 07, 10, 12, 13 ni `crear_enlace_resultado_produccion.sql`). Cambia el `USE`, pon `confirmo_copia = 1` en `#cfg` y ejecútalo completo: es una sola transacción.

Ejecuta cada archivo completo en SSMS y revisa su resultado antes de abrir el siguiente. Los pasos siguientes parten de `Desd_app` de producción sin empresas. Los cambios de esquema y los poblados se ejecutan sobre `Desd_app_Pruebas`.

1. [`clonar_desd_app.sql`](clonar_desd_app.sql) · En la misma instancia, usa `COPIAR`. Entre instancias, usa `RESPALDAR` en origen y `RESTAURAR` en pruebas con el `.bak` generado. El destino se llama `Desd_app_Pruebas` y debe estar libre. Conserva un respaldo de las pruebas actuales si necesitas sus Excel importados, asignaciones, historial o enlaces manuales.
2. [`Schema.sql`](../src/SeguimientoProduccion.Infrastructure/Persistence/Schema.sql) · Selecciona `Desd_app_Pruebas` en SSMS y ejecútalo si faltan tablas de Producción.
3. [`preparar_esquema_auditoria.sql`](preparar_esquema_auditoria.sql) · Completa los objetos que requiere el esquema por página. Si encuentra predicciones o duplicados en el formato antiguo, conserva las tablas como `result_prediction_legacy` y `result_duplicate_legacy`. Si la columna `result_file_id` es nueva, vincula los ítems con un archivo inequívoco. Los demás quedan disponibles para diagnóstico.
4. [`00_prevalidacion.sql`](tenant/00_prevalidacion.sql) · Revisa los conteos, posibles duplicados y referencias huérfanas.
5. [`01_expansion.sql`](tenant/01_expansion.sql) · Crea las empresas, membresías y columnas `empresa_id`.
6. [`02_migracion_historica.sql`](tenant/02_migracion_historica.sql) · Configura `@Codigo`, `@Nombre` y `@SuperAdminUsername`. La cuenta debe existir y estar activa. Asocia los registros históricos al proyecto inicial.
7. [`03_validacion_y_corte.sql`](tenant/03_validacion_y_corte.sql) · Confirma que todas las tablas reporten `pending_rows = 0`.
8. [`04_endurecer_empresa.sql`](tenant/04_endurecer_empresa.sql) · Hace obligatorio `empresa_id` y aplica las restricciones. Los procesos externos que escriban en la copia deben enviar `empresa_id` y usar el esquema vigente.
9. [`05_claves_compuestas_empresa.sql`](tenant/05_claves_compuestas_empresa.sql) · Prepara las claves de negocio por empresa. En una copia nueva, va antes de crear las referencias a esas claves en los pasos 11 y 15.
10. [`06_renombrar_empresa_inicial.sql`](tenant/06_renombrar_empresa_inicial.sql) · Solo si quedó el código `EMPRESA-INICIAL` y quieres cambiarlo conservando el ID. Omítelo si configuraste el código definitivo en el paso 6.
11. [`crear_enlace_resultado_produccion.sql`](crear_enlace_resultado_produccion.sql) · Crea la tabla de vínculos persistidos entre resultados e inventario.
12. [`07_seguimiento_cargas.sql`](tenant/07_seguimiento_cargas.sql) · Selecciona `Desd_app_Pruebas`. Crea los vínculos por archivo, la fecha de asignación y las vistas de evidencia.
13. [`08_configuracion_empresas.sql`](tenant/08_configuracion_empresas.sql) · Selecciona `Desd_app_Pruebas`. Aplica la configuración de los proyectos y el nivel de confianza.
14. [`09_unificar_rol_encargado.sql`](tenant/09_unificar_rol_encargado.sql) · Normaliza los roles históricos de Coordinador.
15. [`10_historial_asignaciones.sql`](tenant/10_historial_asignaciones.sql) · Crea la traza de la asignación individual y por lote sin reescribir las asignaciones existentes.
16. [`11_calidad_dpi_trazabilidad.sql`](11_calidad_dpi_trazabilidad.sql) · Agrega el umbral DPI por empresa, aprobación de excepciones en archivos, apertura del expediente, referencias de auditoría de caja y observación del historial de asignaciones. Es idempotente y se limita a las tablas existentes.
16b. [`12_optimizar_vista_evidencia.sql`](12_optimizar_vista_evidencia.sql) · Reescribe la vista de evidencia para interpretar un solo item por archivo. Es idempotente.
16c. [`13_asignacion_coordinador.sql`](13_asignacion_coordinador.sql) · Agrega a `production_record` el coordinador asignado a cada caja (3 columnas NULL, 2 claves foráneas y 1 índice). No crea tablas ni cambia datos y es idempotente.
17. **Verificación** · Ejecuta el bloque de abajo y toma el ID del proyecto de interés. Comprueba que ambos IDs de objeto sean distintos de `NULL`.
18. [`poblar_resultados_auditoria.sql`](poblar_resultados_auditoria.sql) · Si faltan predicciones o duplicados, indica `@EmpresaId` y un `@ResultId` concreto con ambas fechas en `NULL`, o un intervalo UTC de hasta siete días. Revisa con `@Aplicar = 0` y repite con `@Aplicar = 1` solo si hay filas por insertar.
19. **Abrir la copia para la aplicación** · La restauración usa `RESTRICTED_USER`. Si el login de la aplicación requiere acceso normal, revisa los permisos de la copia y ejecuta `ALTER DATABASE [Desd_app_Pruebas] SET MULTI_USER;`. Apunta Docker a esta base con `DATABASE_INITIALIZE_SCHEMA=false`. Si falta el inventario, entra como Administrador al proyecto y carga el Excel desde **Producción**.
20. [`consultar_resultados_produccion.sql`](consultar_resultados_produccion.sql) · Selecciona la copia, indica el ID del proyecto y revisa las coincidencias con el inventario.
21. [`poblar_enlace_resultado_produccion.sql`](poblar_enlace_resultado_produccion.sql) · Si necesitas persistir enlaces históricos, revisa primero con `@Aplicar = 0`. Si hay candidatos válidos, aplica el mismo alcance con `@Aplicar = 1`. Si devuelve cero, verifica que el inventario esté cargado y revisa la evidencia del resultado en el paso 20. La aplicación permite vincular los archivos uno a uno cuando corresponda.

```sql
USE [Desd_app_Pruebas];
GO

SELECT DB_NAME() AS base_actual,
       OBJECT_ID(N'dbo.production_assignment_history', N'U') AS tabla_historial,
       OBJECT_ID(N'dbo.production_load_evidence', N'V') AS vista_evidencia;

SELECT id AS empresa_id, codigo_visible, nombre, is_active
FROM dbo.empresa
ORDER BY id;

SELECT empresa_id, COUNT_BIG(*) AS registros,
       COUNT_BIG(assigned_user_id) AS asignados,
       COUNT_BIG(*) - COUNT_BIG(assigned_user_id) AS sin_asignar
FROM dbo.production_record
GROUP BY empresa_id;
```

Si restauras un respaldo que **ya tiene tenants**, conserva sus empresas, asignaciones y vínculos. Verifica el esquema y aplica solo los pasos pendientes. Si ya funcionan Producción, Configuración de empresas y los roles actuales, aplica el paso 15 y verifica con el paso 16. La primera reasignación conserva la fecha y el responsable anteriores cuando esos datos existan. La pantalla muestra **Autor no registrado** para una asignación histórica sin autor.

## Arquitectura DBML (`14_arquitectura_dbml.sql`)

Rama `feat/arquitectura-tablas-dbml`. Convierte una **copia** de la base a `production_import`, `production_box`, `production_record` (`id bigint`, el ID del Excel en `codigo`), `production_file_link` (con la aprobación DPI) y `production_event` (asignaciones y notas), más `empresa_usuario.leader_key`. Las tablas anteriores quedan como `*_old`.

- Ejecutar solo sobre una copia (el script se niega en `Desd_app` y `Desd_app_Pruebas`). Una transacción: si algo falla se revierte todo.
- La vista `production_load_evidence` se recrea sobre `production_file_link`. **La otra aplicación debe insertar el vínculo** (`production_file_link`) de cada archivo nuevo; los nombres de archivo solo se vinculan automáticamente durante la conversión.
- La API omite `Schema.sql`/`Tracking.sql` cuando la base ya está convertida (`production_record.codigo` existe).
- Se pierde: `previous_assigned_*` del historial de asignación y la relación nota ↔ importación.
