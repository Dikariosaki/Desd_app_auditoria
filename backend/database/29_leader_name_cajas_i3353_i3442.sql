-- 29: el texto leader_name de las cajas I3353..I3442 (y de sus expedientes) pasa a ser el de Ma. Eugenia Cárdenas.
-- La cuenta del líder (coordinator_user_id = 63) ya estaba asignada; solo faltaba el nombre en texto, que otras
-- vistas y reportes ("Supervisor", "Líder" del inventario) siguen leyendo. Ejecutar en la base Desd_app.
-- Es idempotente: si se repite, no cambia nada más. Para deshacer, ver el bloque final.
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @empresaId int = 1;
DECLARE @userId int = 63;                                  -- 52033326 Ma. Eugenia Cárdenas
DECLARE @leader nvarchar(250) = (SELECT TOP (1) eu.leader_key FROM dbo.empresa_usuario eu
                                 WHERE eu.empresa_id = @empresaId AND eu.user_id = @userId);
IF @leader IS NULL OR LTRIM(RTRIM(@leader)) = N'' THROW 52900, 'La cuenta 63 no tiene leader_key en empresa_usuario.', 1;

-- Cajas de la lista (I3353 a I3442).
DECLARE @cajas TABLE (id int PRIMARY KEY);
INSERT @cajas
SELECT b.id FROM dbo.production_box b
WHERE b.empresa_id = @empresaId AND LEN(b.codigo) = 5 AND b.codigo LIKE N'I[0-9][0-9][0-9][0-9]'
  AND b.codigo BETWEEN N'I3353' AND N'I3442'
  AND b.coordinator_user_id = @userId;                     -- solo las que ya son de ella
IF (SELECT COUNT(*) FROM @cajas) <> 90 THROW 52901, 'Se esperaban 90 cajas asignadas a la cuenta 63.', 1;

BEGIN TRANSACTION;

UPDATE b SET b.leader_name = @leader
FROM dbo.production_box b JOIN @cajas c ON c.id = b.id
WHERE ISNULL(b.leader_name, N'') <> @leader;
DECLARE @cajasCambiadas int = @@ROWCOUNT;

UPDATE r SET r.leader_name = @leader
FROM dbo.production_record r JOIN @cajas c ON c.id = r.box_id
WHERE r.coordinator_user_id = @userId AND ISNULL(r.leader_name, N'') <> @leader;
DECLARE @registrosCambiados int = @@ROWCOUNT;

SELECT @leader AS leader_name, @cajasCambiadas AS cajas_actualizadas, @registrosCambiados AS expedientes_actualizados;

-- Debe quedar un solo valor y 90 cajas / 718 expedientes con él.
SELECT b.leader_name, COUNT(*) AS cajas FROM dbo.production_box b JOIN @cajas c ON c.id = b.id GROUP BY b.leader_name;
SELECT r.leader_name, COUNT(*) AS expedientes FROM dbo.production_record r JOIN @cajas c ON c.id = r.box_id GROUP BY r.leader_name;

COMMIT TRANSACTION;

/* Deshacer: antes de este script, I3353..I3424 (72 cajas, 584 expedientes) tenían leader_name = 'AIDE FORERO'
   e I3425..I3442 (18 cajas, 134 expedientes) tenían 'ALEJANDRO PEÑARANDA'; los expedientes igual que su caja.

   UPDATE b SET b.leader_name = CASE WHEN b.codigo <= N'I3424' THEN N'AIDE FORERO' ELSE N'ALEJANDRO PEÑARANDA' END
   FROM dbo.production_box b
   WHERE b.empresa_id = 1 AND LEN(b.codigo) = 5 AND b.codigo LIKE N'I[0-9][0-9][0-9][0-9]' AND b.codigo BETWEEN N'I3353' AND N'I3442';

   UPDATE r SET r.leader_name = b.leader_name
   FROM dbo.production_record r JOIN dbo.production_box b ON b.id = r.box_id
   WHERE b.empresa_id = 1 AND LEN(b.codigo) = 5 AND b.codigo LIKE N'I[0-9][0-9][0-9][0-9]' AND b.codigo BETWEEN N'I3353' AND N'I3442';
*/
