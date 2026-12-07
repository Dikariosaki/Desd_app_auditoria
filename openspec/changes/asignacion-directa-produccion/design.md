# Diseño: asignación directa de producción

## Objetivo

Dar a los administradores del tenant una sección para revisar la cola de trabajo y asignar registros a personas activas de la misma empresa, usando las relaciones existentes y sin modificar el esquema SQL.

## Decisiones

1. **La asignación vigente vive en `production_record.assigned_user_id`.** No se crea una entidad paralela. `production_record.empresa_id` limita el registro al tenant; `empresa_usuario` confirma que la cuenta destino pertenece activamente a ese tenant y `dbo.[user].is_active` confirma que la cuenta sigue habilitada.
2. **Las relaciones actuales tienen responsabilidades distintas.** `production_leader_user` (`empresa_id`, `leader_key`, `user_id`) mapea el nombre del líder importado a una cuenta para importaciones y acciones de mapeo. `encargado_users` (`empresa_id`, `encargado_id`, `user_id`) determina el alcance de un encargado, pero no asigna registros.
3. **La sección vive en Administración → Asignaciones.** Solo está disponible para administradores del tenant activo. La autorización y el tenant se verifican en el backend; el cliente nunca puede elegir o sustituir `empresa_id`.
4. **La lista prioriza trabajo pendiente.** Por defecto muestra registros sin asignar. Permite buscar sin distinguir mayúsculas por ID o líder, y filtrar por estado de asignación y responsable. Muestra ID, líder, responsable y estado de trabajo. Usa páginas de 50 filas, máximo 100, ordenadas por `imported_at` ascendente y luego por ID ascendente.
5. **Se admite asignación individual y por selección.** El administrador puede asignar o reasignar una fila, o hasta 100 filas a una misma cuenta activa. No se permite quitar una asignación en esta primera versión.
6. **El lote es parcial por fila.** Los cambios elegibles se guardan y cada ID recibe un resultado. Un registro iniciado, completado o modificado concurrentemente no bloquea los demás. Solicitudes vacías, con más de 100 IDs o IDs duplicados se rechazan completas antes de escribir.
7. **Un registro iniciado queda protegido.** La API comprueba `work_started_at IS NULL` y `work_completed_at IS NULL` al guardar. La concurrencia se controla con `rowversion`. Un inicio ocurrido después de cargar la lista conserva el responsable anterior y devuelve un conflicto para ese ID.
8. **Los mapeos automáticos por líder se conservan con protección.** Crear o cambiar un mapeo sigue permitiendo aplicarlo a registros existentes, pero primero presenta cuántos registros elegibles se actualizarían y cuántos están protegidos. Solo se actualizan filas sin inicio ni finalización. Las importaciones futuras siguen usando el mapeo guardado.
9. **No se revela información de otros tenants.** Los IDs inexistentes y los pertenecientes a otro tenant reciben el mismo resultado genérico en una respuesta de lote.
10. **No se guarda historial.** El esquema solo conserva el responsable actual. Historial de cambios queda fuera del alcance.

## Flujo

1. Un administrador abre **Administración → Asignaciones**.
2. El backend obtiene la página y las cuentas destino desde el tenant activo.
3. El administrador busca y filtra, selecciona una o varias filas elegibles y elige una cuenta activa.
4. El backend valida de nuevo rol, tenant, membresía, estado de trabajo y concurrencia antes de cada escritura.
5. La interfaz informa el resultado por registro y actualiza la página.

## Consecuencias

- No se necesita migración ni escritura manual SQL.
- El endpoint individual existente puede reutilizarse, reforzando su validación del tenant y estado al guardar.
- Hace falta una operación de backend por lote; no se implementa como llamadas independientes desde el navegador.
- La administración de mapeos de líder debe incorporar vista previa antes de aplicar cambios a registros ya importados.
