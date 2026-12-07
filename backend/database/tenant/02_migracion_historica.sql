SET XACT_ABORT ON;

-- Selecciona la base de pruebas en SSMS antes de ejecutar el archivo completo.
DECLARE @BaseEsperada sysname = N'Desd_app_Pruebas';
DECLARE @Codigo nvarchar(80) = N'PROCURADURIA'; -- Reemplazar por el código acordado.
DECLARE @Nombre nvarchar(250) = N'Procuraduria'; -- Reemplazar por el nombre real.
DECLARE @SuperAdminUsername nvarchar(250) = N'admin'; -- NULL muestra las cuentas activas y termina.
DECLARE @EmpresaId int;
DECLARE @SuperAdminId int;

IF @BaseEsperada IS NULL OR DB_NAME() <> @BaseEsperada
    THROW 51003, N'Selecciona en SSMS la base indicada en @BaseEsperada.', 1;

SELECT @SuperAdminId = id
FROM dbo.[user]
WHERE username = NULLIF(LTRIM(RTRIM(@SuperAdminUsername)), N'') AND is_active = 1;

IF @SuperAdminId IS NULL
BEGIN
    SELECT username, role, is_admin
    FROM dbo.[user]
    WHERE is_active = 1
    ORDER BY CASE WHEN is_admin = 1 OR LOWER(role) = 'admin' THEN 0 ELSE 1 END, username;

    IF NULLIF(LTRIM(RTRIM(@SuperAdminUsername)), N'') IS NOT NULL
        THROW 51001, N'La cuenta indicada en @SuperAdminUsername no existe o está inactiva en esta base.', 1;
    RETURN;
END;

BEGIN TRANSACTION;
UPDATE dbo.[user]
SET is_super_admin = 1
WHERE id = @SuperAdminId AND is_active = 1;
IF @@ROWCOUNT = 0
    THROW 51001, N'La cuenta elegida ya no está activa en esta base.', 1;

IF NOT EXISTS (SELECT 1 FROM dbo.empresa WHERE codigo = @Codigo)
    INSERT dbo.empresa (codigo, nombre) VALUES (@Codigo, @Nombre);
SELECT @EmpresaId = id FROM dbo.empresa WHERE codigo = @Codigo;

-- Copia roles de usuario existentes como membresías de la empresa inicial.
INSERT dbo.empresa_usuario (empresa_id, user_id, role)
SELECT @EmpresaId, u.id,
       CASE WHEN u.is_admin = 1 OR LOWER(u.role) = 'admin' THEN 'admin'
            WHEN LOWER(u.role) IN ('encargado', 'manager') THEN 'encargado' ELSE 'user' END
FROM dbo.[user] u
WHERE NOT EXISTS (SELECT 1 FROM dbo.empresa_usuario eu WHERE eu.empresa_id = @EmpresaId AND eu.user_id = u.id);

-- Actualizaciones por lotes, reanudables. Conservan las filas y los vínculos existentes.
DECLARE @Batch int = 5000, @Rows int = 1, @table sysname, @sql nvarchar(max);
DECLARE tenant_tables CURSOR LOCAL FAST_FORWARD FOR
    SELECT name FROM (VALUES (N'encargado_users'), (N'production_import'), (N'production_record'),
      (N'production_note'), (N'production_leader_user'), (N'result'), (N'result_file'),
      (N'result_item'), (N'result_status'), (N'result_prediction'), (N'result_duplicate'),
      (N'activity_event')) tables(name);
OPEN tenant_tables;
FETCH NEXT FROM tenant_tables INTO @table;
WHILE @@FETCH_STATUS = 0
BEGIN
    IF OBJECT_ID(N'dbo.' + QUOTENAME(@table), N'U') IS NOT NULL
       AND COL_LENGTH(N'dbo.' + @table, N'empresa_id') IS NOT NULL
    BEGIN
        SET @Rows = 1;
        WHILE @Rows > 0
        BEGIN
            SET @sql = N'UPDATE TOP (@Batch) dbo.' + QUOTENAME(@table) +
                N' SET empresa_id = @EmpresaId WHERE empresa_id IS NULL; SET @Rows = @@ROWCOUNT;';
            EXEC sys.sp_executesql @sql,
                N'@Batch int, @EmpresaId int, @Rows int OUTPUT', @Batch, @EmpresaId, @Rows OUTPUT;
        END;
    END;
    FETCH NEXT FROM tenant_tables INTO @table;
END;
CLOSE tenant_tables;
DEALLOCATE tenant_tables;
COMMIT;
GO
