/*
    Prepara claves de negocio repetibles por empresa para las tablas que usa esta API.
    Cambia solo las claves primarias; no borra ni actualiza filas.

    Ejecutar manualmente en la copia de pruebas y en ventana de mantenimiento.
    Requiere respaldo verificado y que 04_endurecer_empresa.sql haya terminado correctamente.
    Si hay claves foráneas entrantes o duplicados por empresa, aborta antes de cambiar nada.
*/
USE [Desd_app_Pruebas];
GO
SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @BaseEsperada sysname = N'Desd_app_Pruebas';
DECLARE @sql nvarchar(max);
DECLARE @table sysname;
DECLARE @pk sysname;
DECLARE @pkType nvarchar(20);
DECLARE @targetExists bit;
DECLARE @hasDuplicates bit;
DECLARE @key1 sysname;
DECLARE @key2 sysname;
DECLARE @key3 sysname;

IF DB_NAME() <> @BaseEsperada
    THROW 51030, N'Selecciona la base de pruebas configurada en SSMS.', 1;

DECLARE @Targets table
(
    table_name sysname NOT NULL PRIMARY KEY,
    key1 sysname NOT NULL,
    key2 sysname NOT NULL,
    key3 sysname NULL
);
INSERT @Targets VALUES
    (N'production_record', N'empresa_id', N'id', NULL),
    (N'production_leader_user', N'empresa_id', N'leader_key', NULL),
    (N'encargado_users', N'empresa_id', N'encargado_id', N'user_id');

DECLARE @Preflight table (table_name sysname NOT NULL, issue nvarchar(200) NOT NULL);
INSERT @Preflight
SELECT target.table_name, N'tabla o columna requerida faltante'
FROM @Targets target
WHERE OBJECT_ID(N'dbo.' + QUOTENAME(target.table_name), N'U') IS NULL
   OR COL_LENGTH(N'dbo.' + target.table_name, N'empresa_id') IS NULL
   OR COL_LENGTH(N'dbo.' + target.table_name, target.key2) IS NULL
   OR (target.key3 IS NOT NULL AND COL_LENGTH(N'dbo.' + target.table_name, target.key3) IS NULL);

IF EXISTS (SELECT 1 FROM @Preflight)
BEGIN
    SELECT table_name, issue FROM @Preflight;
    THROW 51031, N'Faltan tablas o columnas requeridas. No se aplicaron cambios.', 1;
END;

DECLARE target_check CURSOR LOCAL FAST_FORWARD FOR
    SELECT table_name, key1, key2, key3 FROM @Targets;
OPEN target_check;
FETCH NEXT FROM target_check INTO @table, @key1, @key2, @key3;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @hasDuplicates = 0;
    SET @sql = N'IF EXISTS (SELECT 1 FROM dbo.' + QUOTENAME(@table)
        + N' GROUP BY empresa_id, ' + QUOTENAME(@key2)
        + CASE WHEN @key3 IS NULL THEN N'' ELSE N', ' + QUOTENAME(@key3) END
        + N' HAVING COUNT_BIG(*) > 1) SET @Found = 1;'
        + N' IF EXISTS (SELECT 1 FROM dbo.' + QUOTENAME(@table) + N' WHERE empresa_id IS NULL) SET @Found = 1;';
    EXEC sys.sp_executesql @sql, N'@Found bit OUTPUT', @Found = @hasDuplicates OUTPUT;
    IF @hasDuplicates = 1
    BEGIN
        CLOSE target_check;
        DEALLOCATE target_check;
        SELECT @table AS tabla_con_conflictos;
        THROW 51032, N'Hay claves duplicadas por empresa o empresa_id NULL. No se aplicaron cambios.', 1;
    END;

    IF EXISTS
    (
        SELECT 1 FROM sys.foreign_keys
        WHERE referenced_object_id = OBJECT_ID(N'dbo.' + @table)
    )
    BEGIN
        CLOSE target_check;
        DEALLOCATE target_check;
        SELECT @table AS tabla_con_referencias_foraneas;
        THROW 51033, N'Hay claves foráneas entrantes; revisa su migración antes de cambiar esta PK.', 1;
    END;
    FETCH NEXT FROM target_check INTO @table, @key1, @key2, @key3;
END;
CLOSE target_check;
DEALLOCATE target_check;

BEGIN TRANSACTION;
DECLARE apply_keys CURSOR LOCAL FAST_FORWARD FOR
    SELECT table_name, key1, key2, key3 FROM @Targets;
OPEN apply_keys;
FETCH NEXT FROM apply_keys INTO @table, @key1, @key2, @key3;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @targetExists = 0;
    SET @sql = N'SELECT @Exists = CASE WHEN EXISTS ('
        + N'SELECT 1 FROM sys.indexes i WHERE i.object_id = OBJECT_ID(N''dbo.' + @table + N''') AND i.is_primary_key = 1'
        + N' AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0) = '
        + CASE WHEN @key3 IS NULL THEN N'2' ELSE N'3' END
        + N' AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal = 1 AND c.name = N''' + @key1 + N''')'
        + N' AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal = 2 AND c.name = N''' + @key2 + N''')'
        + CASE WHEN @key3 IS NULL THEN N'' ELSE N' AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal = 3 AND c.name = N''' + @key3 + N''')' END
        + N') THEN 1 ELSE 0 END;';
    EXEC sys.sp_executesql @sql, N'@Exists bit OUTPUT', @Exists = @targetExists OUTPUT;

    IF @targetExists = 0
    BEGIN
        SELECT @pk = kc.name, @pkType = CASE WHEN i.type_desc = N'CLUSTERED' THEN N'CLUSTERED' ELSE N'NONCLUSTERED' END
        FROM sys.key_constraints kc
        JOIN sys.indexes i ON i.object_id = kc.parent_object_id AND i.index_id = kc.unique_index_id
        WHERE kc.parent_object_id = OBJECT_ID(N'dbo.' + @table) AND kc.type = N'PK';
        IF @pk IS NULL
        BEGIN
            ROLLBACK TRANSACTION;
            CLOSE apply_keys;
            DEALLOCATE apply_keys;
            THROW 51034, N'No se encontró la clave primaria actual. No se aplicaron cambios.', 1;
        END;

        SET @sql = N'ALTER TABLE dbo.' + QUOTENAME(@table) + N' DROP CONSTRAINT ' + QUOTENAME(@pk) + N';'
            + N' ALTER TABLE dbo.' + QUOTENAME(@table) + N' ADD CONSTRAINT ' + QUOTENAME(N'PK_' + @table + N'_empresa')
            + N' PRIMARY KEY ' + @pkType + N' (' + QUOTENAME(@key1) + N', ' + QUOTENAME(@key2)
            + CASE WHEN @key3 IS NULL THEN N'' ELSE N', ' + QUOTENAME(@key3) END + N');';
        EXEC sys.sp_executesql @sql;
    END;
    FETCH NEXT FROM apply_keys INTO @table, @key1, @key2, @key3;
    SET @pk = NULL;
END;
CLOSE apply_keys;
DEALLOCATE apply_keys;
COMMIT TRANSACTION;

SELECT target.table_name,
       STRING_AGG(c.name, N', ') WITHIN GROUP (ORDER BY ic.key_ordinal) AS primary_key_columns
FROM @Targets target
JOIN sys.key_constraints kc ON kc.parent_object_id = OBJECT_ID(N'dbo.' + target.table_name) AND kc.type = N'PK'
JOIN sys.index_columns ic ON ic.object_id = kc.parent_object_id AND ic.index_id = kc.unique_index_id AND ic.key_ordinal > 0
JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
GROUP BY target.table_name
ORDER BY target.table_name;
GO
