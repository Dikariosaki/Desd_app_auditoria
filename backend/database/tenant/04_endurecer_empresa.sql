/*
    Endurece empresa_id después del backfill inicial.
    Ejecutar el archivo completo desde SSMS sobre Desd_app_Pruebas.
    No crea empresas adicionales ni elimina filas ni claves existentes.

    Para este paso, encargado_users conserva su clave primaria compuesta por sus IDs actuales.
    Las claves de negocio existentes siguen siendo globales. La autorización por empresa debe
    estar aplicada en la API antes de habilitar el acceso de usuarios o escritores externos.
*/
USE [Desd_app_Pruebas];
GO
SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @BaseEsperada sysname = N'Desd_app_Pruebas';
DECLARE @sql nvarchar(max);
DECLARE @table sysname;
DECLARE @constraint sysname;
DECLARE @index sysname;

IF DB_NAME() <> @BaseEsperada
    THROW 51020, N'Selecciona la base de pruebas configurada en SSMS.', 1;
IF DB_ID() IS NULL
    THROW 51021, N'No existe la base de pruebas configurada.', 1;
IF EXISTS (SELECT 1 FROM sys.databases WHERE name = @BaseEsperada AND state_desc <> N'ONLINE')
    THROW 51022, N'La base de pruebas no está en línea.', 1;

IF OBJECT_ID(N'tempdb..#NullCounts', N'U') IS NOT NULL
    DROP TABLE #NullCounts;

DECLARE @TenantTables table (table_name sysname NOT NULL PRIMARY KEY);
INSERT @TenantTables VALUES
 (N'encargado_users'), (N'production_import'), (N'production_record'), (N'production_note'),
 (N'production_leader_user'), (N'result'), (N'result_file'), (N'result_item'),
 (N'result_status'), (N'result_prediction'), (N'result_duplicate'), (N'activity_event');

DECLARE @MissingTables table (table_name sysname NOT NULL);
INSERT @MissingTables
SELECT t.table_name FROM @TenantTables t
WHERE OBJECT_ID(QUOTENAME(N'dbo') + N'.' + QUOTENAME(t.table_name), N'U') IS NULL
   OR COL_LENGTH(N'dbo.' + t.table_name, N'empresa_id') IS NULL;

IF EXISTS (SELECT 1 FROM @MissingTables)
BEGIN
    SELECT table_name AS tabla_faltante FROM @MissingTables;
    THROW 51023, N'Faltan tablas o columnas empresa_id. No se aplicaron cambios.', 1;
END;

CREATE TABLE #NullCounts (table_name sysname NOT NULL, pending_rows bigint NOT NULL);
DECLARE tenant_tables CURSOR LOCAL FAST_FORWARD FOR SELECT table_name FROM @TenantTables;
OPEN tenant_tables;
FETCH NEXT FROM tenant_tables INTO @table;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'INSERT #NullCounts (table_name, pending_rows) SELECT @TableName, COUNT_BIG(*) FROM dbo.'
        + QUOTENAME(@table) + N' WHERE empresa_id IS NULL;';
    EXEC sys.sp_executesql @sql,
        N'@TableName sysname', @TableName = @table;
    FETCH NEXT FROM tenant_tables INTO @table;
END;
CLOSE tenant_tables;
DEALLOCATE tenant_tables;

IF EXISTS (SELECT 1 FROM #NullCounts WHERE pending_rows > 0)
BEGIN
    SELECT table_name, pending_rows FROM #NullCounts WHERE pending_rows > 0;
    THROW 51024, N'Hay filas sin empresa asignada. No se aplicaron cambios.', 1;
END;

BEGIN TRANSACTION;

SET @sql = N'ALTER TABLE dbo.empresa WITH CHECK CHECK CONSTRAINT ALL;';
EXEC sys.sp_executesql @sql;

DECLARE tenant_tables CURSOR LOCAL FAST_FORWARD FOR SELECT table_name FROM @TenantTables;
OPEN tenant_tables;
FETCH NEXT FROM tenant_tables INTO @table;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @constraint = N'FK_' + @table + N'_empresa';
    SET @index = N'IX_' + @table + N'_empresa_id';
    SET @sql = N'IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = @ConstraintName AND parent_object_id = OBJECT_ID(N''dbo.'' + @TableName))'
        + N' ALTER TABLE dbo.' + QUOTENAME(@table)
        + N' WITH CHECK ADD CONSTRAINT ' + QUOTENAME(@constraint)
        + N' FOREIGN KEY (empresa_id) REFERENCES dbo.empresa(id);'
        + N' ALTER TABLE dbo.' + QUOTENAME(@table)
        + N' WITH CHECK CHECK CONSTRAINT ' + QUOTENAME(@constraint) + N';'
        + N' IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N''dbo.'' + @TableName) AND name = N''empresa_id'' AND is_nullable = 1)'
        + N' ALTER TABLE dbo.' + QUOTENAME(@table) + N' ALTER COLUMN empresa_id int NOT NULL;'
        + N' IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N''dbo.'' + @TableName) AND name = @IndexName)'
        + N' CREATE INDEX ' + QUOTENAME(@index) + N' ON dbo.' + QUOTENAME(@table) + N'(empresa_id);';
    EXEC sys.sp_executesql @sql,
        N'@TableName sysname, @ConstraintName sysname, @IndexName sysname',
        @TableName = @table, @ConstraintName = @constraint, @IndexName = @index;
    FETCH NEXT FROM tenant_tables INTO @table;
END;
CLOSE tenant_tables;
DEALLOCATE tenant_tables;
COMMIT TRANSACTION;

SELECT t.table_name,
       SUM(CASE WHEN c.is_nullable = 1 THEN 1 ELSE 0 END) AS nullable_empresa_columns
FROM @TenantTables t
JOIN sys.tables st ON st.name = t.table_name
JOIN sys.schemas ss ON ss.schema_id = st.schema_id AND ss.name = N'dbo'
JOIN sys.columns c ON c.object_id = st.object_id AND c.name = N'empresa_id'
GROUP BY t.table_name;
GO
