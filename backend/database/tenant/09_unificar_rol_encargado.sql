USE [Desd_app];
GO
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.empresa_usuario', N'U') IS NOT NULL
BEGIN
    UPDATE dbo.empresa_usuario
    SET role = 'admin'
    WHERE LOWER(LTRIM(RTRIM(role))) IN ('encargado', 'manager');

    IF EXISTS (
        SELECT 1 FROM sys.check_constraints
        WHERE parent_object_id = OBJECT_ID(N'dbo.empresa_usuario')
          AND name = N'CK_empresa_usuario_role'
    )
        ALTER TABLE dbo.empresa_usuario DROP CONSTRAINT CK_empresa_usuario_role;

    ALTER TABLE dbo.empresa_usuario WITH CHECK
        ADD CONSTRAINT CK_empresa_usuario_role CHECK (role IN ('admin', 'user'));
END;

COMMIT TRANSACTION;
GO
