# Tareas: seguimiento de producción

## Definición y diseño

- [x] Fijar los once encabezados, el tratamiento textual de columnas y las reglas de ID/duplicados para la importación de inventario.
- [x] Definir el límite y el comportamiento transaccional de la importación de inventario.
- [x] Definir el formato masivo (`ID`, `OBSERVACION`), reglas por fila y manejo de duplicados y fórmulas.
- [x] Definir casos faltantes, observaciones independientes y sus metadatos de auditoría.
- [x] Definir el tratamiento de fechas parciales, métricas de volumen, serie diaria y duración.
- [x] Definir alcance de roles a partir de `dbo.[user]` y `dbo.encargado_users`.
- [x] Documentar las tablas existentes de `Desd_app` que deben conservarse sin cambios.

## Persistencia e integración SQL Server

- [x] Mapear las cuentas existentes de `dbo.[user]` sin crear una identidad paralela ni exponer contraseñas.
- [x] Leer y mantener relaciones encargado/usuario en `dbo.encargado_users`.
- [x] Crear de forma idempotente las tablas propias de inventario, lotes, faltantes, observaciones, mapeos y marcas de trabajo.
- [x] Revisar el inicializador para limitar los cambios SQL a tablas propias del seguimiento.
- [x] Documentar la configuración SQL Server y la cadena de conexión por ambiente.
- [ ] Probar la inicialización contra una copia/esquema compatible de `Desd_app` y confirmar que no modifica objetos preexistentes.

## Backend C# — Clean Architecture

- [x] Implementar entidades, contratos y casos de uso para inventario, importaciones, observaciones, faltantes, asignaciones y tiempos.
- [x] Implementar validación del Excel de inventario: extensión, tamaño, filas, encabezados, valores, IDs, fórmulas y atomicidad.
- [x] Implementar consulta por ID y registro individual de faltantes u observaciones.
- [x] Implementar Excel masivo con resultado independiente por fila y validación de alcance.
- [x] Implementar inicio/finalización del trabajo y duración transcurrida con almacenamiento UTC.
- [x] Implementar autenticación y autorización de cada petición según el estado actual de la cuenta y las relaciones existentes.
- [x] Implementar filtros de personas y dashboard conforme al alcance de rol, rango inclusivo y zona `America/Bogota`.
- [x] Añadir pruebas de unidad para importación, métricas, autorización y autenticación.

## Frontend Angular — arquitectura por funcionalidades

- [x] Implementar inicio de sesión y navegación condicionada por permisos.
- [x] Implementar búsqueda por ID, filtros por persona y vista de los once campos originales.
- [x] Implementar alta de caso faltante y registro de observaciones.
- [x] Implementar carga de inventario y presentación de errores que bloquean el lote.
- [x] Implementar carga masiva y resumen de filas procesadas y rechazadas.
- [x] Implementar gestión administrativa de usuarios, relaciones y mapeos de líderes.
- [x] Implementar acciones de inicio/finalización y estado de trabajo.
- [x] Implementar dashboard con volumen, serie diaria y promedio de duración.
- [x] Aplicar etiquetas, mensajes de estado, foco visible y alternativas tabulares accesibles a las visualizaciones.

## Integración y verificación

- [x] Integrar frontend y API para autenticación, consulta, importación, anotaciones, trabajo y dashboard.
- [ ] Ejecutar los casos de prueba del Excel con fixtures válidos e inválidos, ceros iniciales y fechas parciales.
- [ ] Ejecutar las pruebas de alcance de usuario, encargado y administrador, incluidas llamadas directas a la API.
- [x] Compilar la solución .NET y construir la aplicación Angular sin errores.
- [ ] Ejecutar xUnit: el ensamblado se compila, pero Windows Application Control bloquea su carga durante la ejecución.
- [ ] Probar la inicialización de base de datos y los flujos API con SQL Server disponible.
