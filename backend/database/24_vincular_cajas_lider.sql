/* 24 - Asigna al lider operativo las cajas que solo tienen su nombre en los expedientes (idempotente).
   Correr despues de cargar la planimetria con LIDER ASIGNADO. No cambia lideres ni digitalizadores ya puestos.
   Con @aplicar = 0 solo muestra los conteos y deshace todo. */
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @empresa_id int = 1;
DECLARE @aplicar    bit = 0;
DECLARE @admin_id   int = (SELECT MIN(id) FROM dbo.[user] WHERE is_super_admin = 1);
DECLARE @ahora      datetimeoffset(3) = SYSDATETIMEOFFSET();

BEGIN TRANSACTION;

SELECT UPPER(TRIM(m.leader_key)) COLLATE Latin1_General_100_CI_AS AS LeaderKey, MIN(m.user_id) AS UserId
INTO #lider
FROM dbo.empresa_usuario m
JOIN dbo.[user] u ON u.id = m.user_id
WHERE m.empresa_id = @empresa_id AND m.is_active = 1 AND u.is_active = 1 AND u.is_super_admin = 0
  AND LOWER(TRIM(m.role)) IN (N'admin', N'encargado', N'manager') AND NULLIF(TRIM(m.leader_key), N'') IS NOT NULL
GROUP BY UPPER(TRIM(m.leader_key));

SELECT b.id AS BoxId, MIN(l.UserId) AS UserId, MIN(TRIM(r.leader_name)) AS Lider, COUNT(DISTINCT l.UserId) AS Lideres
INTO #caja
FROM dbo.production_box b
JOIN dbo.production_record r ON r.box_id = b.id
JOIN #lider l ON l.LeaderKey = UPPER(TRIM(r.leader_name)) COLLATE Latin1_General_100_CI_AS
WHERE b.empresa_id = @empresa_id AND b.coordinator_user_id IS NULL
GROUP BY b.id;

/* Cajas con expedientes de dos lideres distintos: se listan y no se tocan. */
SELECT b.codigo AS caja_con_varios_lideres FROM #caja c JOIN dbo.production_box b ON b.id = c.BoxId WHERE c.Lideres > 1;
DELETE #caja WHERE Lideres > 1;

UPDATE b
SET coordinator_user_id = c.UserId, coordinator_assigned_at = @ahora,
    leader_name = CASE WHEN COALESCE(TRIM(b.leader_name), N'') = N'' THEN c.Lider ELSE b.leader_name END
FROM dbo.production_box b
JOIN #caja c ON c.BoxId = b.id;
DECLARE @cajas int = @@ROWCOUNT;

UPDATE r
SET coordinator_user_id = b.coordinator_user_id, coordinator_assigned_at = @ahora,
    coordinator_assigned_by_user_id = @admin_id
FROM dbo.production_record r
JOIN dbo.production_box b ON b.id = r.box_id
WHERE r.empresa_id = @empresa_id AND r.coordinator_user_id IS NULL AND b.coordinator_user_id IS NOT NULL;
DECLARE @expedientes int = @@ROWCOUNT;

INSERT dbo.production_event (empresa_id, box_id, accion, [at], user_id, target_user_id)
SELECT @empresa_id, BoxId, N'COORDINATOR_ASSIGNED', @ahora, @admin_id, UserId
FROM #caja
WHERE @admin_id IS NOT NULL;

SELECT @cajas AS cajas_asignadas, @expedientes AS expedientes_actualizados;
SELECT u.username AS lider, COUNT(*) AS cajas FROM #caja c JOIN dbo.[user] u ON u.id = c.UserId GROUP BY u.username;
DROP TABLE #lider, #caja;

IF @aplicar = 1
BEGIN
    COMMIT;
    PRINT N'Cambios guardados.';
END
ELSE
BEGIN
    ROLLBACK;
    PRINT N'Solo simulacion: no se guardo nada. Pon @aplicar = 1 para guardar.';
END;
