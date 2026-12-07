# Especificación delta: seguimiento de producción

## ADDED Requirements

### Requisito: consultar y filtrar asignaciones

El sistema DEBE ofrecer **Administración → Asignaciones**, exclusiva para administradores del tenant activo. La lista DEBE mostrar ID, líder importado, cuenta asignada y estado de trabajo; iniciar en registros sin asignar; permitir buscar sin distinguir mayúsculas por ID o líder; y filtrar por asignación actual o responsable. DEBE paginar con 50 filas por defecto, 100 como máximo, ordenando por `imported_at` ascendente y luego por ID ascendente. El tenant se determina en el backend a partir de la sesión autenticada; el cliente no puede elegir ni cambiar `empresa_id`.

#### Escenario: buscar y filtrar registros

- DADO que un administrador del tenant activo abre Asignaciones
- CUANDO busca por ID o líder o cambia los filtros de asignación y responsable
- ENTONCES la lista paginada contiene solo los registros coincidentes de ese tenant y conserva el orden entre páginas

#### Escenario: priorizar la cola más antigua

- DADO que existen más registros elegibles que caben en una página
- CUANDO el administrador abre la lista sin elegir otro orden
- ENTONCES se muestran primero los registros importados más antiguos, desempates por ID

#### Escenario: aislar los tenants

- DADO que existen registros de varias empresas
- CUANDO el cliente intenta enviar un `empresa_id` distinto al tenant de su sesión
- ENTONCES el backend ignora ese valor y devuelve únicamente registros del tenant activo

### Requisito: asignar registros individualmente o en lote

El sistema DEBE permitir a un administrador asignar o reasignar un registro y seleccionar hasta 100 registros para asignarlos en una sola operación a una cuenta destino. La cuenta DEBE estar activa en `dbo.[user]` y tener membresía activa en `empresa_usuario` para el tenant actual. El backend DEBE validar en cada operación el rol, tenant, cuenta destino y estado de trabajo. La asignación vigente se guarda en `production_record.assigned_user_id`; no se crea una identidad ni una tabla de asignaciones paralela. En este alcance no se permite quitar una asignación.

#### Escenario: asignar un registro pendiente

- DADO que un registro del tenant activo no tiene responsable y tiene `work_started_at` y `work_completed_at` nulos
- Y el administrador elige una cuenta activa con membresía en ese tenant
- CUANDO confirma la asignación
- ENTONCES `assigned_user_id` queda con el ID de esa cuenta

#### Escenario: reasignar antes de iniciar

- DADO que un registro del tenant activo tiene responsable y no tiene inicio ni finalización de trabajo
- CUANDO el administrador elige otra cuenta activa del mismo tenant
- ENTONCES el sistema reemplaza `assigned_user_id` por el ID de la cuenta seleccionada

#### Escenario: rechazar una cuenta inactiva o de otro tenant

- DADO que la cuenta destino está inactiva o no tiene membresía activa en el tenant actual
- CUANDO el administrador intenta asignarle registros
- ENTONCES el backend rechaza la operación y conserva todas las asignaciones existentes

#### Escenario: denegar la operación a un rol no administrador

- DADO que una cuenta no tiene rol administrador en el tenant activo
- CUANDO intenta abrir la sección o llama directamente a la API
- ENTONCES el backend deniega la solicitud sin modificar registros

#### Escenario: aplicar un lote mixto

- DADO que el administrador envía hasta 100 IDs únicos del tenant actual y algunos registros ya no son elegibles
- CUANDO confirma el lote
- ENTONCES el backend asigna los registros elegibles y devuelve un resultado individual por ID sin modificar los bloqueados

#### Escenario: rechazar una solicitud de lote mal formada

- DADO que la solicitud no contiene IDs, repite un ID o contiene más de 100
- CUANDO se envía al backend
- ENTONCES el backend rechaza la solicitud completa antes de modificar registros

#### Escenario: no revelar IDs de otro tenant

- DADO que la operación de lote incluye un ID que no existe o pertenece a otro tenant
- CUANDO el backend procesa la solicitud
- ENTONCES no modifica el registro y comunica el mismo resultado genérico para ambos casos

### Requisito: proteger trabajo iniciado y cambios concurrentes

El sistema NO DEBE asignar ni reasignar un registro cuando `work_started_at` o `work_completed_at` tenga valor. El backend DEBE comprobar esta condición al guardar, no solo al cargar la lista, y controlar escrituras concurrentes usando el `rowversion` de `production_record`. Si una fila pierde elegibilidad, se conserva su responsable actual y se informa su conflicto sin cancelar el resto del lote.

#### Escenario: bloquear un registro iniciado o completado

- DADO que un registro tiene `work_started_at` o `work_completed_at` informado
- CUANDO se intenta asignar o reasignar individualmente o en lote
- ENTONCES el responsable actual se conserva y la interfaz informa que la fila está protegida

#### Escenario: proteger un inicio ocurrido durante la edición

- DADO que la lista mostró un registro elegible
- Y otra operación inicia su trabajo antes de confirmar la asignación
- CUANDO el administrador confirma
- ENTONCES el backend detecta el cambio concurrente, conserva `assigned_user_id` e informa el conflicto de ese ID

### Requisito: conservar los mapeos automáticos por líder sin alterar trabajo iniciado

`production_leader_user` DEBE seguir vinculando el nombre del líder a una cuenta para las importaciones futuras. Al aplicar un mapeo nuevo o modificado a registros existentes, el sistema DEBE mostrar primero la cantidad de filas sin iniciar que actualizará y la cantidad de filas iniciadas o completadas que protegerá. Solo puede cambiar `assigned_user_id` de filas sin inicio ni finalización.

#### Escenario: previsualizar un mapeo de líder

- DADO que un administrador crea o cambia un mapeo de líder
- CUANDO solicita aplicarlo a los registros ya importados
- ENTONCES el sistema muestra cuántos registros actualizaría y cuántos conservarían su asignación por estar iniciados o completados

#### Escenario: aplicar mapeo sin cambiar registros protegidos

- DADO que el administrador confirma un mapeo con registros coincidentes elegibles y protegidos
- CUANDO el sistema lo aplica
- ENTONCES actualiza solo los elegibles, mantiene intactos los protegidos y conserva el mapeo para futuras importaciones
