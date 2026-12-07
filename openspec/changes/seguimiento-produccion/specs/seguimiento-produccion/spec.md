# Especificación: seguimiento de producción

## Requisitos

### Requisito: conservar el esquema existente de Desd_app

La aplicación DEBE conectarse a SQL Server y reutilizar las cuentas de `dbo.[user]`. DEBE leer `id`, `username`, `role`, `is_admin` e `is_active` para autenticar y autorizar usuarios. DEBE usar `dbo.encargado_users` como fuente de relaciones encargado/usuario. NO DEBE crear una tabla de usuarios paralela, modificar ni eliminar objetos de otros módulos ni cambiar las columnas o restricciones del esquema existente. Las tablas y vistas `result*`, `desd_result_*`, `activity_event`, `allowed_ips` y `desd_schema_migrations` deben permanecer intactas. Las tablas nuevas del seguimiento deben tener nombres propios, claves y restricciones explícitas y su instalación debe ser idempotente.

#### Escenario: inicializar la funcionalidad en la base existente

- DADO que `Desd_app` contiene las tablas existentes del aplicativo
- CUANDO se inicializa el seguimiento de producción
- ENTONCES se crean únicamente los objetos nuevos requeridos por seguimiento y se conservan datos, columnas, vistas y restricciones preexistentes

#### Escenario: usuario existente inactivo

- DADO que una cuenta de `dbo.[user]` tiene `is_active = 0`
- CUANDO intenta autenticarse o usar una sesión existente
- ENTONCES el backend rechaza el acceso y no expone datos

### Requisito: importar inventario desde Excel

El sistema DEBE permitir a administradores y encargados importar un libro `.xlsx` de hasta 10 MiB y 10.000 filas de datos. El libro DEBE contener exactamente una hoja procesable con los once encabezados, sin distinguir mayúsculas, minúsculas ni espacios exteriores: `RECEPCION PYS`, `CAJA PYS`, `CAJA PROC`, `ID`, `SERIE O SUBSERIE`, `IDENTIFICACION DE LA UNIDAD DE ALMACENAMIENTO (EXPEDIENTE, CARPETA, LIBRO)`, `TIPO`, `NUMERO`, `OBSERVACIONES`, `ADICIONALES` y `LIDER`. Cada encabezado es obligatorio. Los valores se conservan como texto; se mantienen ceros iniciales y celdas vacías. `ID` es obligatorio, se recorta en sus extremos y no puede exceder 250 caracteres; los demás campos no pueden exceder 4.000 caracteres. Se rechazan fórmulas, IDs repetidos dentro del archivo, IDs que ya existan y filas con ID vacío. La importación es atómica: cualquier error invalida el archivo completo y no se inserta ninguna fila. El valor original de `RECEPCION PYS` siempre se conserva; solo se interpreta como fecha cuando contiene día, mes y año inequívocos. Una fecha parcial como `26-nov` no recibe un año inferido y no participa en filtros o métricas de fecha.

#### Escenario: importar un archivo válido

- DADO que un administrador o encargado carga un `.xlsx` dentro de los límites y con los once encabezados requeridos
- Y todos los IDs son válidos, únicos en el archivo y no existen previamente
- CUANDO confirma la importación
- ENTONCES el sistema registra todas las filas con sus once campos asociados a cada ID y muestra el resultado de la carga

#### Escenario: rechazar importación con errores

- DADO que el libro excede los límites, contiene encabezados ausentes, fórmulas, IDs vacíos, repetidos o ya existentes, o una fila no procesable
- CUANDO el usuario intenta importar el libro
- ENTONCES el sistema informa los errores identificando fila y campo cuando sea posible y no guarda ninguna fila del lote

### Requisito: consultar inventario por ID

El sistema DEBE permitir consultar por `ID` los once campos originales, incluidos valores vacíos. Un registro importado se asocia al usuario de la cuenta que corresponda al texto `LIDER` mediante un mapeo administrado por un administrador. La comparación del nombre de líder ignora diferencias de mayúsculas y espacios al inicio o al final, conserva el texto original y no asigna automáticamente nombres sin mapeo.

#### Escenario: consultar identificador existente

- DADO que el ID está en el inventario y pertenece al alcance visible del usuario
- CUANDO el usuario lo consulta
- ENTONCES el sistema presenta todos los campos almacenados, incluidos los valores vacíos, y el estado de trabajo si existe

#### Escenario: consultar un ID fuera de alcance

- DADO que el ID pertenece a un usuario fuera del alcance autorizado
- CUANDO se consulta ese ID
- ENTONCES el backend deniega la consulta sin revelar los campos del registro

#### Escenario: consultar identificador inexistente

- DADO que el ID no existe en el inventario
- CUANDO un usuario autorizado lo consulta
- ENTONCES el sistema permite crear un caso faltante o añadir una observación, sujeto al alcance del rol

### Requisito: registrar casos faltantes y observaciones

El sistema DEBE permitir crear manualmente un caso faltante asociado a un ID de hasta 250 caracteres, con observación opcional, usuario creador y fecha de creación. También DEBE permitir agregar observaciones al inventario existente. Las observaciones no deben sobrescribir los campos importados ni ser visibles fuera del alcance de autorización.

#### Escenario: crear un caso faltante

- DADO que el ID no existe en el inventario
- CUANDO el usuario autorizado registra el caso con o sin observación
- ENTONCES el sistema guarda el ID como caso faltante y conserva el autor y la fecha

#### Escenario: agregar una observación a un registro

- DADO que el ID existe y el usuario puede verlo
- CUANDO agrega una observación
- ENTONCES se registra como una anotación independiente con autor y fecha sin alterar la fila importada

### Requisito: registrar casos y observaciones desde un Excel masivo

El segundo formato Excel DEBE contener los encabezados `ID` y `OBSERVACION`; el archivo debe ser `.xlsx`, menor o igual a 10 MiB y contener hasta 10.000 filas. Una fila con un ID existente requiere una observación no vacía y agrega una anotación. Una fila con un ID inexistente crea un caso faltante con observación opcional. Las filas inválidas o duplicadas dentro del mismo archivo se informan individualmente y no se guardan; las filas válidas sí se procesan. El usuario autorizado recibe conteos y errores por fila. Las fórmulas se rechazan.

#### Escenario: procesar archivo masivo válido

- DADO que el libro contiene `ID` y `OBSERVACION` y filas procesables
- CUANDO un administrador o encargado confirma la carga
- ENTONCES las filas válidas se registran según exista o no el ID y se informa el resultado por fila

#### Escenario: informar filas inválidas

- DADO que el libro masivo contiene filas con ID vacío, repetido, observación faltante para un registro existente o fórmula
- CUANDO el sistema lo procesa
- ENTONCES esas filas se marcan con su error y no se reportan como guardadas, mientras se conservan las filas válidas procesadas

### Requisito: iniciar y finalizar el procesamiento

El sistema DEBE permitir que el usuario asignado inicie y finalice el trabajo de un registro visible. El inicio se registra una sola vez; la finalización requiere un inicio previo y un instante no anterior. Los instantes se almacenan en UTC y se presentan en la zona `America/Bogota`. El sistema calcula el tiempo transcurrido entre ambos instantes.

#### Escenario: completar trabajo

- DADO que un usuario tiene asignado un registro aún no iniciado
- CUANDO inicia el trabajo y posteriormente lo completa
- ENTONCES el sistema conserva ambos instantes y calcula la duración transcurrida

#### Escenario: completar sin inicio o con hora inválida

- DADO que el registro no tiene inicio o la hora de finalización precede al inicio
- CUANDO el usuario intenta finalizarlo
- ENTONCES el backend rechaza la operación y no marca el registro como completado

### Requisito: filtrar producción por persona

El sistema DEBE permitir filtrar y consultar Produccion por persona, aplicando en el backend el alcance del usuario autenticado. Administradores pueden consultar todas las personas; encargados, su cuenta y usuarios vinculados en `dbo.encargado_users`; usuarios, únicamente los Produccion asignados a su propia cuenta. El frontend no constituye un control de acceso.

#### Escenario: usuario consulta una persona permitida

- DADO que la persona seleccionada está dentro del alcance autorizado
- CUANDO aplica el filtro
- ENTONCES el sistema devuelve solo los Produccion de esa persona

#### Escenario: usuario solicita una persona no permitida

- DADO que la persona seleccionada está fuera del alcance del rol
- CUANDO filtra o solicita sus Produccion directamente a la API
- ENTONCES el backend deniega la solicitud sin devolver datos de esa persona

### Requisito: consultar dashboard de producción

El dashboard DEBE ofrecer el volumen de Produccion completados, una serie diaria por fecha de finalización y el tiempo promedio transcurrido de los Produccion completados. Se permiten filtros por persona y un rango inclusivo de fechas aplicado sobre la fecha de finalización. Los Produccion sin inicio y finalización no cuentan en las métricas de tiempo ni de producción completada. Las fechas de recepción incompletas o ambiguas no se usan como fechas analíticas. Los días se calculan en `America/Bogota`. Si no hay filas que cumplan los filtros, el dashboard informa que no hay datos.

#### Escenario: ver métricas dentro del filtro

- DADO que existen Produccion completados dentro del rango y alcance permitidos
- CUANDO el usuario abre el dashboard o aplica filtros
- ENTONCES ve el volumen, la serie diaria y el tiempo promedio calculados con esos Produccion

#### Escenario: no hay resultados

- DADO que ningún registro completado coincide con los filtros
- CUANDO consulta el dashboard
- ENTONCES el sistema comunica que no hay datos para el período o persona seleccionados

### Requisito: controlar acceso según los roles existentes

El backend DEBE validar en cada solicitud que la cuenta siga activa y calcular el alcance a partir del estado actual de `dbo.[user]` y `dbo.encargado_users`. `is_admin = 1` o `role = 'admin'` otorga acceso administrador; `role = 'encargado'` o `role = 'manager'` otorga el alcance de encargado; las demás cuentas activas tienen alcance de usuario. Los administradores pueden gestionar cuentas, relaciones y mapeos de líderes. Administradores y encargados pueden importar inventario y Excel masivo. Los usuarios pueden consultar e iniciar/finalizar únicamente su trabajo asignado y registrar observaciones dentro de ese alcance.

#### Escenario: cuenta desactivada durante una sesión

- DADO que una cuenta autenticada pasa a `is_active = 0`
- CUANDO reutiliza su token
- ENTONCES el backend rechaza la solicitud

#### Escenario: impedir acceso a acciones administrativas

- DADO que el usuario no es administrador
- CUANDO intenta administrar usuarios, relaciones, mapeos o métricas globales
- ENTONCES el backend responde con denegación y no modifica datos
