# Validación de calidad documental

## ADDED Requirements

### Requirement: Configuración del DPI por empresa

El sistema SHALL incluir `minDpi` nullable en entidad, DTOs, repositorio y `GET/POST/PUT /api/empresas`, preservando el acceso por la ruta existente de empresas. Solo SuperAdmin o Administrador autorizado SHALL poder modificarlo. SHALL admitir enteros desde cero o nulo. El formulario SHALL mostrar **DPI mínimo permitido** y explicar que cero o vacío desactiva la validación.

#### Scenario: Configurar un umbral

- **WHEN** un administrador autorizado guarda 300 para la empresa activa
- **THEN** el valor queda disponible para Calidad en esa empresa y se mantiene el umbral de las demás empresas

### Requirement: Admisión exclusiva de PDF

`QualityValidationService` SHALL evaluar todos los archivos efectivos del expediente o conjunto de expedientes de la caja que se está operando.

#### Scenario: Condiciones de admisión exclusiva de pdf

- **WHEN** se ejecuta esta operaci?n en la empresa activa
- **THEN** SHALL usar `UPPER(TRIM(file_format))` y la extensión de `filename` como respaldo si el formato no está informado.
- **AND** Si un archivo resulta TIFF, TIF o de cualquier otro formato distinto de PDF, el detalle SHALL exponer `hasInvalidFormat` y `ONLY_PDF_ALLOWED` e identificar archivos afectados.
- **AND** Inicio y cierre SHALL responder HTTP 422 con el mensaje «No se puede continuar con el proceso ni cerrar el archivo porque está en formato TIFF/no-PDF. Únicamente se admite formato PDF.».
- **AND** El bloqueo SHALL aplicarse incluso si hay una excepción de DPI.

#### Scenario: Bloquear un TIFF en la caja

- **WHEN** una caja tiene un TIFF efectivo y se solicita iniciar o finalizar su revisión
- **THEN** responde 422, identifica el archivo bloqueado y conserva el estado

### Requirement: DPI mínimo y excepción auditada

Con `minDpi > 0`, el servicio SHALL evaluar ambos ejes `dpi_x` y `dpi_y`, exponer `hasLowDpiAlert`, `detectedDpiX`, `detectedDpiY` y `requiredMinDpi` cuando un eje conocido quede por debajo y mostrar alerta de DPI no detectado para ejes nulos.

#### Scenario: Condiciones de dpi mínimo y excepción auditada

- **WHEN** se ejecuta esta operaci?n en la empresa activa
- **THEN** Un DPI bajo sin excepción activa SHALL bloquear el cierre individual o por caja con HTTP 422, código `LOW_DPI` y archivos afectados.
- **AND** `POST /api/production/dpi-overrides` SHALL exigir coordinador autorizado (`admin` de la empresa o su rol equivalente) o `super_admin`, `productionRecordId`, `resultFileId` y un motivo de 5 a 500 caracteres después de recortarlo.
- **AND** SHALL validar ámbito y asociación efectiva, guardar autor, fecha UTC y motivo en `result_file` y auditar resultado, archivo, expediente, empresa y actor en `activity_event`.
- **AND** La revocación autorizada SHALL retirar el permiso de cierre y quedar auditada.
- **AND** La UI SHALL ofrecer aprobación con motivo en detalle o bandeja y mostrar los DPI detectados frente al mínimo.

#### Scenario: Cerrar después de una excepción

- **WHEN** se intenta cerrar un PDF por debajo del mínimo y el coordinador aprueba posteriormente la excepción para ese archivo y expediente
- **THEN** el primer intento responde 422 y un nuevo intento puede cerrar si se cumplen las demás reglas

#### Scenario: DPI desconocido

- **WHEN** falta un eje y ningún eje conocido está por debajo del umbral
- **THEN** el sistema advierte que no se detectó el DPI y permite el cierre si pasan las demás reglas
