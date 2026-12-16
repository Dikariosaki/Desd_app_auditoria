/* Cambia el numero (caja proc) y/o la caja PYS de una caja cargada mal.
   Con @aplicar = 0 solo muestra como quedaria y deshace todo. Con @aplicar = 1 guarda. */
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @empresa_id int          = 1;
DECLARE @caja_mala  nvarchar(50) = N'C0000';   -- numero actual
DECLARE @caja_buena nvarchar(50) = N'C0001';   -- numero correcto (igual al actual si solo cambia la PYS)
DECLARE @pys_buena  nvarchar(50) = NULL;       -- NULL = no cambiar la caja PYS
DECLARE @aplicar    bit          = 0;

DECLARE @id int = (SELECT id FROM dbo.production_box WHERE empresa_id = @empresa_id AND codigo = @caja_mala);
IF @id IS NULL THROW 50001, N'La caja actual no existe.', 1;
IF EXISTS (SELECT 1 FROM dbo.production_box WHERE empresa_id = @empresa_id AND codigo = @caja_buena AND id <> @id)
    THROW 50002, N'Ya existe otra caja con el numero nuevo: habria que unirlas, no renombrar.', 1;

BEGIN TRANSACTION;

UPDATE dbo.production_box
SET codigo = @caja_buena, pys_box = COALESCE(@pys_buena, pys_box)
WHERE id = @id;

/* La aplicacion solo muestra los PDF cuya carpeta coincide con la caja: se renombra tambien. */
UPDATE dbo.result_file
SET carpeta = CASE WHEN UPPER(LEFT(LTRIM(carpeta), 5)) = N'CAJA ' THEN CONCAT(N'CAJA ', @caja_buena) ELSE @caja_buena END
WHERE empresa_id = @empresa_id
  AND TRIM(CASE WHEN UPPER(LEFT(LTRIM(carpeta), 5)) = N'CAJA ' THEN SUBSTRING(LTRIM(carpeta), 6, 200) ELSE carpeta END) = @caja_mala;
DECLARE @pdf int = @@ROWCOUNT;

/* Planimetria: solo si el numero nuevo no esta ya registrado. */
UPDATE dbo.planimetria
SET archivo_central = @caja_buena, pys_box = COALESCE(@pys_buena, pys_box)
WHERE empresa_id = @empresa_id AND archivo_central = @caja_mala
  AND (@caja_buena = @caja_mala
       OR NOT EXISTS (SELECT 1 FROM dbo.planimetria WHERE empresa_id = @empresa_id AND archivo_central = @caja_buena));
DECLARE @plan int = @@ROWCOUNT;

SELECT b.codigo AS caja_proc, b.pys_box AS caja_pys, @pdf AS pdf_renombrados, @plan AS planimetria_cambiada,
       (SELECT COUNT(*) FROM dbo.production_record r WHERE r.box_id = b.id) AS expedientes
FROM dbo.production_box b
WHERE b.id = @id;

IF @aplicar = 1
BEGIN
    COMMIT;
    PRINT N'Cambio guardado.';
END
ELSE
BEGIN
    ROLLBACK;
    PRINT N'Solo simulacion: no se guardo nada. Pon @aplicar = 1 para guardar.';
END;
