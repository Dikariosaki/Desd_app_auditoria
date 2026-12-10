# Modelo de datos de Producción y Auditoría

El proyecto se identifica con `empresa_id`. El inventario representa los expedientes de trabajo y los agrupa en cajas por `processing_box`. Auditoría conserva las colecciones, sus archivos y las predicciones por página. Las tablas de integración conectan ambos módulos y guardan el historial de asignación.

Los diagramas reflejan las restricciones verificadas en `Desd_app_Pruebas`. Se muestran las columnas relevantes para la integración. `APP_USER` representa `dbo.[user]`. `PK` indica clave primaria, `FK` indica clave foránea de SQL Server y `UQ` indica unicidad. Las etiquetas **APP** identifican relaciones que se validan en el código y en sus consultas.

## 1. Empresas, inventario y trazabilidad

```mermaid
erDiagram
    EMPRESA ||--o{ EMPRESA_USUARIO : "membresías"
    APP_USER ||--o{ EMPRESA_USUARIO : "cuenta del proyecto"
    EMPRESA ||..o{ PRODUCTION_IMPORT : "lotes de Excel"
    APP_USER ||..o{ PRODUCTION_IMPORT : "importado por"
    PRODUCTION_IMPORT ||..o{ PRODUCTION_RECORD : "contiene expedientes"
    EMPRESA ||..o{ PRODUCTION_RECORD : "inventario del proyecto"
    APP_USER ||..o{ PRODUCTION_RECORD : "creado por importación"
    APP_USER |o..o{ PRODUCTION_RECORD : "responsable vigente"
    APP_USER |o..o{ PRODUCTION_RECORD : "revisión completada por"
    PRODUCTION_RECORD ||..o{ PRODUCTION_ASSIGNMENT_HISTORY : "cambios por proyecto e ID"
    APP_USER ||..o{ PRODUCTION_ASSIGNMENT_HISTORY : "coordinador que asigna"
    APP_USER |o..o{ PRODUCTION_ASSIGNMENT_HISTORY : "responsable anterior"
    APP_USER ||..o{ PRODUCTION_ASSIGNMENT_HISTORY : "nuevo responsable"
    EMPRESA ||..o{ PRODUCTION_NOTE : "notas del proyecto"
    APP_USER ||..o{ PRODUCTION_NOTE : "autor de la nota"
    PRODUCTION_IMPORT |o..o{ PRODUCTION_NOTE : "lote de observaciones"

    EMPRESA {
        int id PK
        nvarchar codigo_visible UK
        nvarchar nombre
        bit is_active
        int nivel_confianza
    }
    APP_USER {
        int id PK
        nvarchar username UK
        bit is_active
        bit is_super_admin
    }
    EMPRESA_USUARIO {
        int empresa_id PK, FK
        int user_id PK, FK
        varchar role
        bit is_active
    }
    PRODUCTION_IMPORT {
        int id PK
        int empresa_id FK
        int imported_by_user_id FK
        nvarchar kind
        nvarchar file_name
        datetimeoffset imported_at
        int accepted_rows
        int rejected_rows
    }
    PRODUCTION_RECORD {
        nvarchar id PK "UQ compuesta con empresa_id"
        int empresa_id FK "UQ compuesta con id"
        int import_batch_id FK
        int imported_by_user_id FK
        datetimeoffset imported_at
        nvarchar processing_box
        date reception_date
        int assigned_user_id FK "Opcional"
        datetimeoffset assigned_at "Opcional"
        datetimeoffset work_started_at "Opcional"
        datetimeoffset work_completed_at "Opcional"
        int work_completed_by_user_id FK "Opcional"
        rowversion concurrency_token
    }
    PRODUCTION_ASSIGNMENT_HISTORY {
        bigint id PK
        int empresa_id FK "FK compuesta al expediente"
        nvarchar production_record_id FK "FK compuesta al expediente"
        int changed_by_user_id FK
        int previous_assigned_user_id FK "Opcional"
        datetimeoffset previous_assigned_at "Opcional"
        int new_assigned_user_id FK
        datetimeoffset changed_at_utc
    }
    PRODUCTION_NOTE {
        bigint id PK
        int empresa_id FK
        nvarchar reference_id "ID consultado dentro de la empresa"
        int created_by_user_id FK
        int import_batch_id FK "Opcional"
        datetimeoffset created_at
    }
```

### Por qué existe `production_assignment_history`

El registro de inventario conserva el responsable y la fecha **vigentes** para consultar la bandeja y los indicadores. El historial agrega un evento por cada cambio confirmado, con el coordinador que actuó, el responsable anterior, el nuevo y la hora UTC. Si se reasigna un registro histórico, el primer evento conserva el responsable y la fecha anteriores cuando están disponibles. La interfaz muestra **Autor no registrado** para asignaciones anteriores sin autor conocido.

| Restricción | Referencia | Función |
| --- | --- | --- |
| `FK_assignment_history_record` | `(empresa_id, production_record_id) → production_record(empresa_id, id)` | Identifica el expediente en su propio proyecto. |
| `FK_assignment_history_actor` | `changed_by_user_id → user.id` | Identifica al coordinador que realizó el cambio. |
| `FK_assignment_history_previous` | `previous_assigned_user_id → user.id` | Conserva el responsable anterior cuando existe. |
| `FK_assignment_history_destination` | `new_assigned_user_id → user.id` | Identifica al nuevo responsable. |

El cambio del responsable y su evento se guardan en la misma transacción. El `rowversion` del expediente detecta cambios concurrentes. La API comprueba que el actor sea Coordinador de calidad y que el destinatario sea Usuario de calidad activo del proyecto. El inicio de la revisión bloquea la reasignación.

En la copia verificada, `production_record.id` es la PK física y `(empresa_id, id)` es una clave única adicional. El paso [05 de la reconstrucción](backend/database/tenant/05_claves_compuestas_empresa.sql) puede establecer ese par como PK en una base nueva. Las relaciones compuestas usan el mismo par en ambos casos.

## 2. Vínculos entre el inventario y la auditoría

```mermaid
erDiagram
    EMPRESA ||..o{ RESULT : "colecciones del proyecto"
    APP_USER ||..o{ RESULT : "autor del resultado"
    EMPRESA ||..o{ RESULT_FILE : "archivos del proyecto"
    EMPRESA ||..o{ RESULT_STATUS : "estados del proyecto"
    EMPRESA ||..o{ RESULT_ITEM : "ítems del proyecto"
    EMPRESA ||..o{ RESULT_PREDICTION : "predicciones del proyecto"
    EMPRESA ||..o{ RESULT_DUPLICATE : "duplicados del proyecto"
    RESULT ||..o| RESULT_STATUS : "estado de procesamiento"
    RESULT ||..o{ RESULT_FILE : "archivos de la colección"
    RESULT |o..o{ RESULT_ITEM : "ítems del resultado"
    RESULT_FILE |o..o{ RESULT_ITEM : "ítems del archivo"
    RESULT ||..o{ RESULT_PREDICTION : "predicciones del resultado"
    RESULT_FILE ||..o{ RESULT_PREDICTION : "predicciones por página"
    RESULT_ITEM ||..o| RESULT_DUPLICATE : "duplicado detectado"
    PRODUCTION_RECORD ||--o{ PRODUCTION_RECORD_RESULT : "FK por proyecto y expediente"
    RESULT ||--o{ PRODUCTION_RECORD_RESULT : "FK por proyecto y resultado"
    PRODUCTION_RECORD ||..o| PRODUCTION_FILE_LINK : "APP: expediente destino"
    RESULT_FILE ||--o| PRODUCTION_FILE_LINK : "APP: archivo vinculado"
    APP_USER ||..o{ PRODUCTION_FILE_LINK : "APP: actor del vínculo"

    EMPRESA {
        int id PK
    }
    APP_USER {
        int id PK
    }
    PRODUCTION_RECORD {
        nvarchar id PK "UQ compuesta con empresa_id"
        int empresa_id FK "UQ compuesta con id"
    }
    RESULT {
        int id PK "UQ compuesta con empresa_id"
        int empresa_id FK "UQ compuesta con id"
        int user_id FK
        nvarchar collection_id UK
        datetime2 deleted_at "Opcional"
    }
    RESULT_STATUS {
        int id PK
        int empresa_id FK
        int result_id FK, UK
        varchar status
        datetime2 last_updated
    }
    RESULT_FILE {
        int id PK "UQ compuesta con result_id"
        int empresa_id FK
        int result_id FK "UQ compuesta con id"
        nvarchar filename
        nvarchar file_path
        int pages
        bigint size_bytes
        varchar file_format
    }
    RESULT_ITEM {
        int id PK
        int empresa_id FK
        int result_id FK "Opcional, parte de la FK al archivo"
        int result_file_id FK "Opcional, FK compuesta con result_id"
        nvarchar data "JSON de origen"
    }
    RESULT_PREDICTION {
        bigint id PK
        int empresa_id FK
        int result_id FK "Parte de la FK al archivo"
        int result_file_id FK "FK compuesta con result_id"
        int pagina "UQ con result_id y result_file_id"
    }
    RESULT_DUPLICATE {
        bigint id PK
        int empresa_id FK
        int result_item_id FK, UK
        int pagina1
        int pagina2
    }
    PRODUCTION_RECORD_RESULT {
        int empresa_id PK, FK "Parte de ambas FKs"
        nvarchar production_record_id PK, FK "FK compuesta al expediente"
        int result_id PK, FK "FK compuesta a la colección"
        varchar link_source "manual o carga"
        datetime2 created_at_utc
    }
    PRODUCTION_FILE_LINK {
        int empresa_id PK "UQ compuesta con production_record_id"
        int result_file_id PK "Referencia APP a result_file"
        nvarchar production_record_id "UQ con empresa_id, referencia APP"
        int linked_by_user_id "Referencia APP a user.id"
        datetime2 linked_at_utc
    }
```

### Por qué existen dos vínculos

| Tabla | Qué identifica | Cómo se protege |
| --- | --- | --- |
| `production_record_result` | Que un expediente está relacionado con un **resultado o colección** de auditoría. Una colección puede cubrir varios expedientes y un expediente puede tener varios intentos. | Las FK `FK_production_record_result_production_record` y `FK_production_record_result_result` incluyen `empresa_id`. La PK evita repetir el mismo vínculo. |
| `production_file_link` | Qué **archivo exacto** se vinculó manualmente a un expediente, quién lo vinculó y cuándo. Sirve cuando la colección agrupa varios archivos o el nombre del archivo no permite encontrar su ID. | La PK `(empresa_id, result_file_id)` y la unicidad `(empresa_id, production_record_id)` limitan el vínculo manual a un archivo por expediente y un expediente por archivo. El repositorio exige que el archivo y el expediente existan en el mismo proyecto. El esquema actual define estas referencias en la aplicación. |

`production_load_evidence` reúne coincidencias automáticas por ID o caja, vínculos persistidos a resultados y vínculos manuales a archivos. Prioriza el vínculo manual y devuelve una evidencia por expediente. Los metadatos vienen de `result_file`. Las predicciones vienen de `result_prediction`, que tiene una restricción única sobre `(result_id, result_file_id, pagina)`. Las FK `fk_result_item_file` y `fk_result_prediction_file` usan `(result_id, result_file_id) → result_file(result_id, id)` para identificar el archivo dentro de su resultado.

## 3. Cómo usa la aplicación este modelo

1. El **Administrador** abre un proyecto y carga el Excel. Se registra un lote en `production_import` y se crean sus expedientes en `production_record`, con el responsable vacío.
2. El **Coordinador de calidad** asigna los expedientes. La API actualiza la asignación vigente y agrega el evento de historial.
3. El **Usuario de calidad** abre **Mi trabajo**. La consulta filtra por el proyecto y el responsable autenticado y entrega una página de expedientes. Al abrir un expediente, el detalle consulta los metadatos del archivo y carga sus predicciones por grupos de páginas.
4. El Usuario de calidad inicia y completa la revisión del **expediente**. La revisión humana se guarda en `work_started_at`, `work_completed_at` y `work_completed_by_user_id`. El procesamiento de auditoría conserva su estado en `result_status` y sus hallazgos en las tablas de resultados.

Los mapeos de `production_leader_user` sirven como referencia. Las notas usan el par lógico `(empresa_id, reference_id)` porque también pueden registrar un ID que todavía falta en el inventario. Las tablas operativas de acceso, actividad y control de versiones quedan fuera de los diagramas de integración.

**Scripts de referencia**

- [Flujo de evidencia y vínculos por archivo](backend/database/tenant/07_seguimiento_cargas.sql)
- [Vínculos persistidos entre inventario y resultados](backend/database/crear_enlace_resultado_produccion.sql)
- [Migración del historial de asignaciones](backend/database/tenant/10_historial_asignaciones.sql)
- [Orden de reconstrucción de la base de pruebas](backend/database/README.md)
