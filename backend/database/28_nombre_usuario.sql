/*
  28_nombre_usuario.sql
  Agrega nombres y apellidos (opcionales) a dbo.[user]. Son columnas NULL, sin default ni restricciones:
  la otra app que comparte la tabla no necesita cambios (solo fallaría un INSERT sin lista de columnas).
  Idempotente. Ejecutar ANTES de desplegar el backend que lee estas columnas.
  Deshacer: ALTER TABLE dbo.[user] DROP COLUMN nombres, apellidos;
*/
SET NOCOUNT ON;
GO
IF COL_LENGTH('dbo.[user]', 'nombres') IS NULL
    ALTER TABLE dbo.[user] ADD nombres NVARCHAR(100) NULL;
GO
IF COL_LENGTH('dbo.[user]', 'apellidos') IS NULL
    ALTER TABLE dbo.[user] ADD apellidos NVARCHAR(100) NULL;
GO
IF COL_LENGTH('dbo.[user]', 'nombres') IS NULL OR COL_LENGTH('dbo.[user]', 'apellidos') IS NULL
    THROW 52800, '28_nombre_usuario: las columnas nombres/apellidos no quedaron creadas.', 1;
SELECT N'28_nombre_usuario' AS script,
       (SELECT COUNT(*) FROM dbo.[user]) AS usuarios,
       (SELECT COUNT(*) FROM dbo.[user] WHERE nombres IS NOT NULL OR apellidos IS NOT NULL) AS con_nombre;
GO
