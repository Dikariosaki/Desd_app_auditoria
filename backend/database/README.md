# Base de datos

Scripts vigentes (arquitectura DBML):

1. [`clonar_desd_app.sql`](clonar_desd_app.sql) · Clona `Desd_app` (misma instancia: `COPIAR`; entre instancias: `RESPALDAR` + `RESTAURAR`). Nunca migres la base real: trabaja sobre la copia.
2. [`15_migracion_completa.sql`](15_migracion_completa.sql) · **Único script de migración.** Lleva el clon a la arquitectura actual en una sola transacción (empresas/tenant, calidad y DBML: `production_import`, `production_box`, `production_record` con `id bigint` + `codigo`, `production_file_link`, `production_event`, `empresa_usuario.leader_key`). Cambia el `USE`, pon `confirmo_copia = 1` en `#cfg` y ejecútalo completo. Se niega en `Desd_app`/`Desd_app_Pruebas` y en bases ya convertidas; las tablas anteriores quedan como `*_old`.
3. [`16_indices_rendimiento.sql`](16_indices_rendimiento.sql) · Índices adicionales; idempotente. Córrelo después del 15.
3b. [`17_sp_reporte_cajas.sql`](17_sp_reporte_cajas.sql) · Procedimiento `dbo.sp_reporte_cajas` (cajas procesadas y faltantes, una fila por caja); lo usa el botón «Reporte de cajas». Idempotente; córrelo después del 15.
3c. [`18_planimetria.sql`](18_planimetria.sql) · Tabla `dbo.planimetria` (fuente de verdad de las cajas, PYS ↔ ARCHIVO CENTRAL) y procedimiento `dbo.production_associate_extra_records` (crea en su caja los expedientes que llegan de más en una carga). Idempotente; córrelo después del 15.
4. [`poblar_resultados_auditoria.sql`](poblar_resultados_auditoria.sql) · Opcional: si faltan predicciones o duplicados, indica `@EmpresaId` y un `@ResultId` (o un intervalo UTC de hasta siete días); revisa con `@Aplicar = 0` y repite con `@Aplicar = 1`.

Notas:

- La vista `production_load_evidence` se apoya en `production_file_link`: **la otra aplicación debe insertar el vínculo** de cada archivo nuevo. Los vínculos automáticos por nombre solo se crean durante la conversión.
- Se pierde por diseño: `previous_assigned_*` del historial de asignación y la relación nota ↔ importación.
- [`tenant/07_seguimiento_cargas.sql`](tenant/07_seguimiento_cargas.sql) **no es un paso de migración**: se incrusta en la API (`Tracking.sql`) y lo usan las pruebas de evidencia. La API omite `Schema.sql`/`Tracking.sql` cuando la base ya está convertida (`production_record.codigo` existe).
- Apunta Docker a la base convertida con `DATABASE_INITIALIZE_SCHEMA=false`.
