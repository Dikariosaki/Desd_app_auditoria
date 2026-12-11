USE [Desd_app_Pruebas];
GO
SET XACT_ABORT ON;
IF DB_NAME() <> N'Desd_app_Pruebas'
    THROW 51086, N'Selecciona Desd_app_Pruebas antes de ampliar el esquema.', 1;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.empresa', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.empresa (
        id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_empresa PRIMARY KEY,
        codigo nvarchar(80) NOT NULL,
        nombre nvarchar(250) NOT NULL,
        is_active bit NOT NULL CONSTRAINT DF_empresa_is_active DEFAULT (1),
        created_at datetime2(6) NOT NULL CONSTRAINT DF_empresa_created_at DEFAULT (sysutcdatetime()),
        CONSTRAINT UQ_empresa_codigo UNIQUE (codigo)
    );
END;

IF COL_LENGTH(N'dbo.[user]', N'is_super_admin') IS NULL
    ALTER TABLE dbo.[user] ADD is_super_admin bit NOT NULL CONSTRAINT DF_user_is_super_admin DEFAULT (0) WITH VALUES;

IF OBJECT_ID(N'dbo.empresa_usuario', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.empresa_usuario (
        empresa_id int NOT NULL,
        user_id int NOT NULL,
        role varchar(50) NOT NULL,
        is_active bit NOT NULL CONSTRAINT DF_empresa_usuario_is_active DEFAULT (1),
        created_at datetime2(6) NOT NULL CONSTRAINT DF_empresa_usuario_created_at DEFAULT (sysutcdatetime()),
        CONSTRAINT PK_empresa_usuario PRIMARY KEY (empresa_id, user_id),
        CONSTRAINT FK_empresa_usuario_empresa FOREIGN KEY (empresa_id) REFERENCES dbo.empresa(id),
        CONSTRAINT FK_empresa_usuario_user FOREIGN KEY (user_id) REFERENCES dbo.[user](id),
        CONSTRAINT CK_empresa_usuario_role CHECK (role IN ('admin', 'user'))
    );
END;

-- Nullable durante backfill. Los escritores actuales siguen asignando filas al tenant inicial
-- hasta coordinar el corte con los procesos que insertan resultados de auditoría.
DECLARE @tables table (table_name sysname NOT NULL);
INSERT @tables VALUES
 (N'encargado_users'), (N'production_import'), (N'production_record'), (N'production_note'),
 (N'production_leader_user'), (N'result'), (N'result_file'), (N'result_item'),
 (N'result_status'), (N'result_prediction'), (N'result_duplicate'), (N'activity_event');

DECLARE @table sysname, @sql nvarchar(max);
DECLARE tenant_tables CURSOR LOCAL FAST_FORWARD FOR SELECT table_name FROM @tables;
OPEN tenant_tables;
FETCH NEXT FROM tenant_tables INTO @table;
WHILE @@FETCH_STATUS = 0
BEGIN
    IF OBJECT_ID(N'dbo.' + QUOTENAME(@table), N'U') IS NOT NULL
       AND COL_LENGTH(N'dbo.' + @table, N'empresa_id') IS NULL
    BEGIN
        SET @sql = N'ALTER TABLE dbo.' + QUOTENAME(@table) + N' ADD empresa_id int NULL;';
        EXEC sys.sp_executesql @sql;
    END;
    FETCH NEXT FROM tenant_tables INTO @table;
END;
CLOSE tenant_tables;
DEALLOCATE tenant_tables;

COMMIT;
GO
