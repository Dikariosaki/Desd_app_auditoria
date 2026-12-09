SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.empresa', N'codigo_visible') IS NULL
BEGIN
    ALTER TABLE dbo.empresa DROP CONSTRAINT UQ_empresa_codigo;
    ALTER TABLE dbo.empresa ALTER COLUMN codigo nvarchar(80) NULL;
    ALTER TABLE dbo.empresa ADD codigo_visible AS
        ISNULL([codigo], N'EMP:' + CONVERT(nvarchar(11), [id])) PERSISTED;
    EXEC(N'CREATE UNIQUE INDEX UX_empresa_codigo_visible ON dbo.empresa (codigo_visible);');

    ALTER TABLE dbo.empresa ADD
        nombre_producto nvarchar(250) NULL,
        descripcion nvarchar(1000) NULL,
        nivel_confianza int NOT NULL CONSTRAINT DF_empresa_nivel_confianza DEFAULT (60) WITH VALUES,
        CONSTRAINT CK_empresa_nivel_confianza CHECK (nivel_confianza BETWEEN 0 AND 100);
END;

COMMIT TRANSACTION;
