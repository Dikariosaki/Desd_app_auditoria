/* 18 - Planimetria (fuente de verdad de las cajas) y alta automatica de expedientes que llegan de mas en una caja.
   Idempotente. Aplicar sobre la base ya convertida con 15_migracion_completa.sql (no modifica datos existentes).

   dbo.planimetria
     Lista oficial de cajas: PYS <-> ARCHIVO CENTRAL (= CAJA PROC). Solo se consulta para saber si una caja existe;
     el administrador la alimenta desde Excel.

   dbo.production_associate_extra_records
     Una carga vincula los archivos a la CAJA (carpeta = codigo de caja, nombre del archivo = ID del expediente).
     Si el ID del archivo no esta en esa caja, se crea el expediente dentro de ella (identidad = caja + ID) y el archivo
     pasa a vincularse a el. Solo se crean expedientes con ID numerico y nunca desde archivos de caja (CAJA_...), para no
     inventar expedientes con archivos sueltos. La API lo ejecuta despues de dbo.production_sync_evidence.
     Requiere 19_expediente_por_caja.sql (ID unico por caja); misma definicion que alli. */
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'dbo.planimetria', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.planimetria (
        id                 int IDENTITY(1,1) NOT NULL CONSTRAINT PK_planimetria PRIMARY KEY,
        empresa_id         int NOT NULL CONSTRAINT FK_planimetria_empresa REFERENCES dbo.empresa(id),
        pys_box            nvarchar(50) COLLATE Latin1_General_100_CI_AS NOT NULL,
        archivo_central    nvarchar(50) COLLATE Latin1_General_100_CI_AS NOT NULL,
        created_at         datetimeoffset(3) NOT NULL CONSTRAINT DF_planimetria_created DEFAULT (SYSDATETIMEOFFSET()),
        created_by_user_id int NULL CONSTRAINT FK_planimetria_user REFERENCES dbo.[user](id),
        CONSTRAINT UX_planimetria_central UNIQUE (empresa_id, archivo_central),
        CONSTRAINT UX_planimetria_pys UNIQUE (empresa_id, pys_box)
    );
    PRINT N'Tabla dbo.planimetria creada.';
END;
GO

CREATE OR ALTER PROCEDURE dbo.production_associate_extra_records
    @empresa_id int = NULL    -- NULL = todas las empresas
AS
BEGIN
    /* 19_expediente_por_caja: el expediente se crea por (caja, ID). */
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    /* Archivos vinculados a una caja y el ID del expediente que dice su nombre (misma regla de dbo.production_sync_evidence:
       ultimo segmento de la ruta, sin extension, sin sufijo _aaaammdd_hhmmss). */
    CREATE TABLE #arch (empresa_id int NOT NULL, result_file_id int NOT NULL, box_id int NOT NULL,
                        nombre nvarchar(500) COLLATE Latin1_General_100_CI_AS NULL);
    INSERT #arch (empresa_id, result_file_id, box_id, nombre)
    SELECT f.empresa_id, f.id, l.box_id, LEFT(TRIM(REPLACE(CONVERT(nvarchar(500), f.filename), N'\', N'/')), 500)
    FROM dbo.production_file_link l
    JOIN dbo.result_file f ON f.id = l.result_file_id
    WHERE l.box_id IS NOT NULL AND (@empresa_id IS NULL OR f.empresa_id = @empresa_id);

    IF NOT EXISTS (SELECT 1 FROM #arch) RETURN;

    UPDATE #arch SET nombre = RIGHT(nombre, CHARINDEX(N'/', REVERSE(nombre) + N'/') - 1);
    UPDATE #arch SET nombre = LEFT(nombre, LEN(nombre) - CHARINDEX(N'.', REVERSE(nombre)))
    WHERE CHARINDEX(N'.', REVERSE(nombre)) > 1 AND CHARINDEX(N'.', REVERSE(nombre)) < LEN(nombre);
    UPDATE a SET nombre = LEFT(a.nombre, p.posicion - 1)
    FROM #arch a
    CROSS APPLY (VALUES (PATINDEX(N'%[_][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][_][0-9][0-9][0-9][0-9][0-9][0-9]%',
                 a.nombre COLLATE Latin1_General_100_BIN2))) p(posicion)
    WHERE p.posicion > 0;
    UPDATE #arch SET nombre = NULLIF(TRIM(nombre), N'');

    -- Solo IDs numericos de hasta 100 caracteres que aun no existen como expediente de ESA caja.
    DELETE a FROM #arch a
    WHERE a.nombre IS NULL OR LEN(a.nombre) > 100 OR a.nombre LIKE N'%[^0-9]%'
       OR EXISTS (SELECT 1 FROM dbo.production_record r
                  WHERE r.empresa_id = a.empresa_id AND r.box_id = a.box_id
                    AND r.codigo COLLATE Latin1_General_100_CI_AS = a.nombre);

    IF NOT EXISTS (SELECT 1 FROM #arch) RETURN;

    SELECT DISTINCT empresa_id, box_id, nombre AS codigo
    INTO #nuevos
    FROM #arch;

    DECLARE @admin int = (SELECT MIN(id) FROM dbo.[user] WHERE is_super_admin = 1);
    IF @admin IS NULL RETURN;

    BEGIN TRY
        BEGIN TRANSACTION;

        -- Una importacion automatica por empresa (los expedientes exigen import_id).
        INSERT dbo.production_import (empresa_id, kind, file_name, imported_at, imported_by_user_id, accepted_rows, rejected_rows)
        SELECT e.empresa_id, 'Automatic', N'Expedientes agregados desde cargas', SYSDATETIMEOFFSET(), @admin, 0, 0
        FROM (SELECT DISTINCT empresa_id FROM #nuevos) e
        WHERE NOT EXISTS (SELECT 1 FROM dbo.production_import i WHERE i.empresa_id = e.empresa_id AND i.kind = 'Automatic');

        INSERT dbo.production_record (empresa_id, codigo, box_id, import_id)
        SELECT n.empresa_id, n.codigo, n.box_id,
               (SELECT MIN(i.id) FROM dbo.production_import i WHERE i.empresa_id = n.empresa_id AND i.kind = 'Automatic')
        FROM #nuevos n
        WHERE NOT EXISTS (SELECT 1 FROM dbo.production_record r
                          WHERE r.empresa_id = n.empresa_id AND r.box_id = n.box_id
                            AND r.codigo COLLATE Latin1_General_100_CI_AS = n.codigo);

        -- Los archivos de cada nuevo expediente dejan de apuntar a la caja y apuntan al expediente de esa caja.
        UPDATE l SET l.record_id = r.id, l.box_id = NULL
        FROM #arch a
        JOIN dbo.production_file_link l ON l.result_file_id = a.result_file_id AND l.box_id = a.box_id
        JOIN dbo.production_record r ON r.empresa_id = a.empresa_id AND r.box_id = a.box_id
                                    AND r.codigo COLLATE Latin1_General_100_CI_AS = a.nombre;

        UPDATE i SET i.accepted_rows = (SELECT COUNT(*) FROM dbo.production_record r WHERE r.import_id = i.id)
        FROM dbo.production_import i
        WHERE i.kind = 'Automatic' AND i.empresa_id IN (SELECT empresa_id FROM #nuevos);

        COMMIT;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK;
        THROW;
    END CATCH;

    SELECT COUNT(*) AS Value FROM #nuevos;   -- "Value": nombre de columna que espera EF para un escalar
END;
GO
