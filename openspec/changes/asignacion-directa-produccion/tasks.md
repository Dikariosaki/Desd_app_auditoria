# Tareas: asignación directa de producción

## Especificación y diseño

- [x] Definir la sección, usuarios autorizados, filtros, columnas, orden y paginación.
- [x] Definir asignación individual y en lote, máximo de 100 IDs y resultados parciales.
- [x] Definir validación de tenant, membresía, estado de trabajo y concurrencia.
- [x] Documentar las responsabilidades de `assigned_user_id`, `production_leader_user`, `empresa_usuario` y `encargado_users`.
- [x] Definir la vista previa y los límites para cambios de mapeo de líder.
- [x] Confirmar que la funcionalidad reutiliza el esquema existente y no requiere migración SQL.

## Backend

- [x] Exponer consulta paginada de 50 filas por defecto y 100 como máximo; ordenar por importación e ID y filtrar por ID, líder, responsable y estado de asignación.
- [x] Validar que solo administradores del tenant activo puedan consultar y modificar asignaciones.
- [x] Validar que la cuenta destino esté activa y tenga membresía activa en el tenant actual.
- [x] Permitir asignar o reasignar individualmente solo registros sin inicio ni finalización.
- [x] Implementar el lote para 1–100 IDs únicos con validación por fila, control de concurrencia y resultado por ID.
- [x] Rechazar antes de escribir lotes vacíos, con IDs repetidos o con más de 100 elementos.
- [x] Devolver el mismo resultado genérico para IDs inexistentes y IDs de otro tenant.
- [x] Añadir vista previa del efecto de un mapeo de líder y excluir registros iniciados o completados al aplicarlo.

## Frontend Angular

- [x] Añadir la sección **Asignaciones** dentro de Administración, visible solo para administradores.
- [x] Crear lista paginada con búsqueda, filtros, responsable actual y estado.
- [x] Permitir asignación individual y selección múltiple hasta 100 filas.
- [x] Mostrar resultados por ID para cambios aplicados y conflictos.
- [x] Deshabilitar filas iniciadas o completadas con una explicación accesible.
- [x] Añadir vista previa de impacto antes de aplicar un mapeo de líder existente a registros.
- [x] Conservar foco visible, uso por teclado, etiquetas de controles y anuncios accesibles de resultado.

## Verificación

- [ ] Verificar aislamiento entre tenants, roles y destinatarios sin membresía o inactivos.
- [ ] Verificar filtros, paginación y orden estable de resultados.
- [ ] Verificar asignación y reasignación individual, lote mixto, IDs repetidos y límites 0/1/100/101.
- [ ] Verificar que registros iniciados, completados o modificados concurrentemente no cambien.
- [ ] Verificar la vista previa de mapeos y que solo actualice registros elegibles.
- [x] Compilar API y frontend.
- [ ] Revisar el flujo con datos de una base de pruebas y verificar los casos anteriores. No se ejecutaron pruebas ni operaciones contra la base de datos de producción.
