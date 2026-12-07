/*
    Conserva el ID de EMPRESA-INICIAL y lo renombra como PROCURADURIA.
    Si existe una empresa PROCURADURIA duplicada, la conserva inactiva y desactiva
    sus membresias. Nunca borra filas ni reasigna datos de tenant.
    El script aborta si la empresa duplicada tiene datos en cualquiera de las tablas
    operativas; en ese caso se requiere revisar esos datos antes de continuar.
    Ejecutar manualmente en SSMS sobre la copia de pruebas.
*/
USE [Desd_app_Pruebas];
GO
SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @BaseEsperada sysname = N'Desd_app_Pruebas';
DECLARE @CodigoAnterior nvarchar(80) = N'EMPRESA-INICIAL';
DECLARE @CodigoNuevo nvarchar(80) = N'PROCURADURIA';
DECLARE @NombreNuevo nvarchar(250) = N'Procuraduria';
DECLARE @EmpresaInicialId int;
DECLARE @EmpresaDuplicadaId int;
DECLARE @CodigoRetirado nvarchar(80);
DECLARE @NombreRetirado nvarchar(250);
DECLARE @sql nvarchar(max);
DECLARE @table sysname;
DECLARE @rows bigint;

IF DB_NAME() <> @BaseEsperada
    THROW 51040, N'Selecciona la base de pruebas configurada en SSMS.', 1;
IF OBJECT_ID(N'dbo.empresa', N'U') IS NULL OR OBJECT_ID(N'dbo.empresa_usuario', N'U') IS NULL
    THROW 51041, N'Faltan las tablas dbo.empresa o dbo.empresa_usuario.', 1;

SELECT @EmpresaInicialId = id FROM dbo.empresa WHERE codigo = @CodigoAnterior;
SELECT @EmpresaDuplicadaId = id FROM dbo.empresa WHERE codigo = @CodigoNuevo;

IF @EmpresaInicialId IS NULL
BEGIN
    IF @EmpresaDuplicadaId IS NOT NULL
    BEGIN
        SELECT id, codigo, nombre, is_active FROM dbo.empresa WHERE id = @EmpresaDuplicadaId;
        RETURN;
    END;
    THROW 51042, N'No se encontro EMPRESA-INICIAL ni PROCURADURIA.', 1;
END;

DECLARE @TenantTables table (table_name sysname NOT NULL PRIMARY KEY);
INSERT @TenantTables VALUES
    (N'encargado_users'), (N'production_import'), (N'production_record'), (N'production_note'),
    (N'production_leader_user'), (N'result'), (N'result_file'), (N'result_item'),
    (N'result_status'), (N'result_prediction'), (N'result_duplicate'), (N'activity_event');

IF @EmpresaDuplicadaId IS NOT NULL AND @EmpresaDuplicadaId <> @EmpresaInicialId
BEGIN
    IF EXISTS (SELECT 1 FROM @TenantTables t
               WHERE OBJECT_ID(N'dbo.' + QUOTENAME(t.table_name), N'U') IS NULL
                  OR COL_LENGTH(N'dbo.' + t.table_name, N'empresa_id') IS NULL)
        THROW 51043, N'Falta una tabla o columna empresa_id requerida. No se aplicaron cambios.', 1;

    IF OBJECT_ID(N'tempdb..#DuplicateTenantRows', N'U') IS NOT NULL
        DROP TABLE #DuplicateTenantRows;
    CREATE TABLE #DuplicateTenantRows (table_name sysname NOT NULL, row_count bigint NOT NULL);
    DECLARE duplicate_rows CURSOR LOCAL FAST_FORWARD FOR SELECT table_name FROM @TenantTables;
    OPEN duplicate_rows;
    FETCH NEXT FROM duplicate_rows INTO @table;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @rows = 0;
        SET @sql = N'SELECT @Count = COUNT_BIG(*) FROM dbo.' + QUOTENAME(@table) + N' WHERE empresa_id = @CompanyId;';
        EXEC sys.sp_executesql @sql, N'@CompanyId int, @Count bigint OUTPUT',
            @CompanyId = @EmpresaDuplicadaId, @Count = @rows OUTPUT;
        INSERT #DuplicateTenantRows VALUES (@table, @rows);
        FETCH NEXT FROM duplicate_rows INTO @table;
    END;
    CLOSE duplicate_rows;
    DEALLOCATE duplicate_rows;

    IF EXISTS (SELECT 1 FROM #DuplicateTenantRows WHERE row_count > 0)
    BEGIN
        SELECT table_name, row_count FROM #DuplicateTenantRows WHERE row_count > 0 ORDER BY table_name;
        THROW 51044, N'La empresa duplicada tiene datos operativos. No se aplicaron cambios.', 1;
    END;

    SET @CodigoRetirado = N'PROCURADURIA-ANTERIOR-' + CONVERT(nvarchar(12), @EmpresaDuplicadaId);
    SET @NombreRetirado = N'Procuraduria duplicada (inactiva)';
    IF EXISTS (SELECT 1 FROM dbo.empresa WHERE codigo = @CodigoRetirado AND id <> @EmpresaDuplicadaId)
        THROW 51045, N'Ya existe el codigo de resguardo para la empresa duplicada.', 1;
END;

BEGIN TRANSACTION;

IF @EmpresaDuplicadaId IS NOT NULL AND @EmpresaDuplicadaId <> @EmpresaInicialId
BEGIN
    UPDATE dbo.empresa_usuario
    SET is_active = 0
    WHERE empresa_id = @EmpresaDuplicadaId AND is_active = 1;

    UPDATE dbo.empresa
    SET codigo = @CodigoRetirado,
        nombre = @NombreRetirado,
        is_active = 0
    WHERE id = @EmpresaDuplicadaId;
END;

UPDATE dbo.empresa
SET codigo = @CodigoNuevo,
    nombre = @NombreNuevo,
    is_active = 1
WHERE id = @EmpresaInicialId AND codigo = @CodigoAnterior;
IF @@ROWCOUNT <> 1
    THROW 51046, N'No se pudo actualizar la empresa inicial; se revierte la transaccion.', 1;

COMMIT TRANSACTION;

SELECT id, codigo, nombre, is_active
FROM dbo.empresa
WHERE id IN (@EmpresaInicialId, @EmpresaDuplicadaId)
ORDER BY id;
GO
