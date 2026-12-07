# Propuesta: asignación directa de producción

## Por qué

La aplicación ya admite asignar registros automáticamente según el nombre de líder del Excel y cuenta con un endpoint para asignar un registro individual, pero no ofrece una pantalla para revisar y administrar esas asignaciones directamente. Se necesita una vista para que el administrador del tenant encuentre registros pendientes y los asigne o reasigne a una cuenta de su empresa.

## Qué cambia

- Añadir una sección **Asignaciones** dentro de Administración, con búsqueda por ID o líder y filtros por asignación y responsable.
- Mostrar el responsable actual, el líder del inventario y el estado de trabajo de cada registro.
- Permitir asignar o reasignar registros sin iniciar, de forma individual o en lotes de hasta 100 registros.
- Limitar los destinatarios a cuentas activas con membresía activa en la empresa seleccionada.
- Bloquear asignaciones y reasignaciones cuando el trabajo ya comenzó; aplicar la misma regla en la API, incluidas las asignaciones derivadas de cambios en mapeos de líder.
- Previsualizar cuántos registros existentes cambiaría un mapeo de líder y proteger los registros iniciados o completados.
- Mantener `production_leader_user` como regla para asignaciones automáticas durante importaciones. La administración manual opera sobre `production_record.assigned_user_id`.
- Reutilizar el esquema existente; no se requieren tablas, columnas ni cambios destructivos en SQL Server.

## Fuera de alcance

- Cambiar la relación de visibilidad entre encargados y usuarios en `encargado_users`.
- Cambiar quién puede iniciar o completar el trabajo.
- Crear historial de cambios de asignación o administrar asignaciones fuera de la empresa activa.
- Quitar o dejar sin responsable a un registro desde este módulo.

## Impacto

- Frontend Angular: nueva sección de asignaciones dentro de Administración, accesible a administradores.
- Backend C#: consultas filtradas y operaciones individuales y por lote, siempre autorizadas por tenant y estado del registro.
- SQL Server: reutiliza `production_record.assigned_user_id`, `production_record.empresa_id`, `dbo.[user]` y `empresa_usuario`; no requiere cambios de esquema.
