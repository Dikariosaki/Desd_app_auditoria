-- SQL Server. Selecciona la copia multitenant en SSMS antes de ejecutar.
-- Crea la estructura del vínculo; no carga coincidencias históricas.
SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @BaseEsperada sysname = N'Desd_app_Pruebas';

IF DB_NAME() <> @BaseEsperada
    THROW 51061, N'Selecciona la base configurada en @BaseEsperada antes de ejecutar el script.', 1;

IF OBJECT_ID(N'dbo.production_record_result', N'U') IS NOT NULL
BEGIN
    SELECT N'La tabla dbo.production_record_result ya existe.' AS mensaje;
    RETURN;
END;

IF OBJECT_ID(N'dbo.production_record', N'U') IS NULL
    OR COL_LENGTH(N'dbo.production_record', N'empresa_id') IS NULL
    OR OBJECT_ID(N'dbo.result', N'U') IS NULL
    OR COL_LENGTH(N'dbo.result', N'empresa_id') IS NULL
    THROW 51062, N'Falta el esquema multitenant de producción o resultados.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    -- Algunas instalaciones aún tienen la clave primaria histórica solo en id.
    IF NOT EXISTS
    (
        SELECT 1
        FROM sys.indexes AS i
        INNER JOIN sys.index_columns AS first_key
            ON first_key.object_id = i.object_id AND first_key.index_id = i.index_id AND first_key.key_ordinal = 1
        INNER JOIN sys.index_columns AS second_key
            ON second_key.object_id = i.object_id AND second_key.index_id = i.index_id AND second_key.key_ordinal = 2
        WHERE i.object_id = OBJECT_ID(N'dbo.production_record')
          AND i.is_unique = 1
          AND i.is_disabled = 0
          AND i.is_hypothetical = 0
          AND i.has_filter = 0
          AND first_key.column_id = COLUMNPROPERTY(i.object_id, N'empresa_id', 'ColumnId')
          AND second_key.column_id = COLUMNPROPERTY(i.object_id, N'id', 'ColumnId')
          AND NOT EXISTS
          (
              SELECT 1
              FROM sys.index_columns AS other_key
              WHERE other_key.object_id = i.object_id AND other_key.index_id = i.index_id
                AND other_key.key_ordinal > 2
          )
    )
        CREATE UNIQUE NONCLUSTERED INDEX UX_production_record_empresa_id_id
            ON dbo.production_record (empresa_id, id);

    -- Clave candidata para exigir que el resultado pertenezca a la misma empresa.
    IF NOT EXISTS
    (
        SELECT 1
        FROM sys.indexes
        WHERE object_id = OBJECT_ID(N'dbo.result')
          AND name = N'UX_result_empresa_id_id'
    )
        CREATE UNIQUE NONCLUSTERED INDEX UX_result_empresa_id_id
            ON dbo.[result] (empresa_id, id);

    CREATE TABLE dbo.production_record_result
    (
        empresa_id int NOT NULL,
        production_record_id nvarchar(250) NOT NULL,
        result_id int NOT NULL,
        link_source varchar(12) NOT NULL,
        created_at_utc datetime2(6) NOT NULL
            CONSTRAINT DF_production_record_result_created_at_utc DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_production_record_result
            PRIMARY KEY (empresa_id, production_record_id, result_id),
        CONSTRAINT CK_production_record_result_link_source
            CHECK (link_source IN ('manual', 'carga')),
        CONSTRAINT FK_production_record_result_production_record
            FOREIGN KEY (empresa_id, production_record_id)
            REFERENCES dbo.production_record (empresa_id, id),
        CONSTRAINT FK_production_record_result_result
            FOREIGN KEY (empresa_id, result_id)
            REFERENCES dbo.[result] (empresa_id, id)
    );

    CREATE NONCLUSTERED INDEX IX_production_record_result_empresa_result
        ON dbo.production_record_result (empresa_id, result_id, production_record_id);

    COMMIT TRANSACTION;
    SELECT N'Tabla dbo.production_record_result creada.' AS mensaje;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
