# Base de datos

Scripts vigentes (arquitectura DBML):

1. [`clonar_desd_app.sql`](clonar_desd_app.sql) · Clona `Desd_app` (misma instancia: `COPIAR`; entre instancias: `RESPALDAR` + `RESTAURAR`). Nunca migres la base real: trabaja sobre la copia.
2. [`15_migracion_completa.sql`](15_migracion_completa.sql) · **Único script de migración.** Lleva el clon a la arquitectura actual en una sola transacción (empresas/tenant, calidad y DBML: `production_import`, `production_box`, `production_record` con `id bigint` + `codigo`, `production_file_link`, `production_event`, `empresa_usuario.leader_key`). Cambia el `USE`, pon `confirmo_copia = 1` en `#cfg` y ejecútalo completo. Se niega en `Desd_app`/`Desd_app_Pruebas` y en bases ya convertidas; las tablas anteriores quedan como `*_old`.
3. [`16_indices_rendimiento.sql`](16_indices_rendimiento.sql) · Índices adicionales; idempotente. Córrelo después del 15.
3b. [`17_sp_reporte_cajas.sql`](17_sp_reporte_cajas.sql) · Procedimiento `dbo.sp_reporte_cajas` (cajas procesadas y faltantes, una fila por caja); lo usa el botón «Reporte de cajas». Idempotente; córrelo después del 15.
3c. [`18_planimetria.sql`](18_planimetria.sql) · Tabla `dbo.planimetria` (fuente de verdad de las cajas, PYS ↔ ARCHIVO CENTRAL) y procedimiento `dbo.production_associate_extra_records` (crea en su caja los expedientes que llegan de más en una carga). Idempotente; córrelo después del 15.
3d. [`19_expediente_por_caja.sql`](19_expediente_por_caja.sql) · El expediente se identifica por (caja, ID) = `production_record.id`: ID único por caja, evidencia por expediente, `dbo.production_sync_evidence` vincula cada archivo al expediente de la caja de su carpeta (las carpetas que no son caja ni ARCHIVO CENTRAL se vinculan por nombre si el ID es único), y repara los vínculos automáticos a otra caja (nunca los manuales ni los que tienen excepción de DPI). Guarda copias `*_bak19`, corre en una transacción e imprime los conteos. Idempotente; córrelo después del 18 y despliega la API nueva a la vez.
3e. [`20_cajas_con_lider.sql`](20_cajas_con_lider.sql) · Cajas sin anexos: `production_box` guarda líder, líder operativo y digitalizador, y un disparador hace que los expedientes nuevos de la caja los hereden. Idempotente; córrelo después del 19 y **antes** de desplegar la API nueva. Repetir 17, 18 o 19 no lo deshace.
3f. [`21_reporte_cajas_planimetria.sql`](21_reporte_cajas_planimetria.sql) · El reporte de cajas del administrador incluye las cajas de la planimetría que no están en el inventario (columna `Origen`). Córrelo después del 19 y 20 y **antes** de desplegar la API nueva; si repites 17 o 19, repite el 21.
3h. [`23_reporte_cajas_lider.sql`](23_reporte_cajas_lider.sql) · El líder operativo recibe en el reporte sus cajas sin expedientes. Córrelo después del 21.
3i. [`24_vincular_cajas_lider.sql`](24_vincular_cajas_lider.sql) · Asigna al líder las cajas que solo tienen su nombre en los expedientes. Córrelo después de cargar la planimetría; por defecto solo simula.
3g. [`22_sp_lideres_operativos.sql`](22_sp_lideres_operativos.sql) · Procedimiento `dbo.sp_resumen_lideres_operativos` (tabla «Líderes operativos» del administrador). La lista de usuarios está dentro del script. Idempotente; córrelo después del 19 y 20 y **antes** de desplegar la API nueva.
4. [`poblar_resultados_auditoria.sql`](poblar_resultados_auditoria.sql) · Opcional: si faltan predicciones o duplicados, indica `@EmpresaId` y un `@ResultId` (o un intervalo UTC de hasta siete días); revisa con `@Aplicar = 0` y repite con `@Aplicar = 1`.

Notas:

- La vista `production_load_evidence` se apoya en `production_file_link`: **la otra aplicación debe insertar el vínculo** de cada archivo nuevo. Los vínculos automáticos por nombre solo se crean durante la conversión.
- Se pierde por diseño: `previous_assigned_*` del historial de asignación y la relación nota ↔ importación.
- [`tenant/07_seguimiento_cargas.sql`](tenant/07_seguimiento_cargas.sql) **no es un paso de migración**: se incrusta en la API (`Tracking.sql`) y lo usan las pruebas de evidencia. La API omite `Schema.sql`/`Tracking.sql` cuando la base ya está convertida (`production_record.codigo` existe).
- Apunta Docker a la base convertida con `DATABASE_INITIALIZE_SCHEMA=false`.
