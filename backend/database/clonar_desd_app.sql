/*
    Clon completo de Desd_app para ensayar la migración. SQL Server 2016 CU1 o posterior.
    Ejecutar el archivo completo desde SSMS con permisos de respaldo y restauración.

    COPIAR: crea un .bak y restaura una base nueva en la misma instancia.
    RESPALDAR: genera y verifica el .bak para trasladarlo a una instancia de pruebas.
    RESTAURAR: en la instancia de pruebas, usa el .bak generado en el paso anterior.

    Con los valores iniciales, el script usa la conexión activa de SSMS y las
    carpetas de la instancia. Verifica la conexión antes de ejecutar el archivo.
    Para exigir una instancia específica, configura @InstanciaEsperada con el
    valor de SELECT SERVERPROPERTY('ServerName').
    Las rutas corresponden al servidor SQL y su cuenta de servicio necesita acceso.
    Reservar espacio para el respaldo, los archivos restaurados y la comprobación.
    El .bak y la copia contienen datos reales. Mantenerlos en almacenamiento restringido.
    En otra instancia, revisar la compatibilidad y el certificado con clave privada si hay TDE.
    Los logins y trabajos de SQL Server Agent pertenecen a la instancia y se gestionan aparte.
*/
USE [master];
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;

DECLARE @Modo nvarchar(16) = N'COPIAR';
DECLARE @InstanciaEsperada sysname = NULL; -- NULL usa la conexión activa de SSMS.
DECLARE @Destino sysname = N'Desd_app_Pruebas';
-- Ejemplo de configuración
-- DECLARE @CarpetaRespaldo nvarchar(4000) = N'D:\SQLBackups\Pruebas\';
DECLARE @CarpetaRespaldo nvarchar(4000) = NULL; -- NULL usa la carpeta de respaldo de la instancia.
DECLARE @ArchivoRespaldo nvarchar(4000) = NULL; -- Ruta completa del .bak en modo RESTAURAR.
DECLARE @CarpetaDatos nvarchar(4000) = NULL; -- NULL usa la ruta de datos de la instancia.
DECLARE @CarpetaLog nvarchar(4000) = NULL; -- NULL usa la ruta de log de la instancia.

DECLARE @Origen sysname = N'Desd_app';
DECLARE @InstanciaActual sysname = CONVERT(sysname, SERVERPROPERTY(N'ServerName'));

IF @InstanciaEsperada IS NOT NULL AND (@InstanciaActual IS NULL OR @InstanciaEsperada <> @InstanciaActual)
BEGIN
    SELECT @InstanciaActual AS instancia_detectada, @InstanciaEsperada AS instancia_configurada;
    THROW 51000, N'La conexión de SSMS no coincide con la instancia configurada.', 1;
END;
IF @Modo IS NULL OR @Modo NOT IN (N'COPIAR', N'RESPALDAR', N'RESTAURAR')
    THROW 51001, N'El modo debe ser COPIAR, RESPALDAR o RESTAURAR.', 1;
IF @@TRANCOUNT <> 0
    THROW 51002, N'Ejecuta el script fuera de una transacción abierta.', 1;
SET IMPLICIT_TRANSACTIONS OFF;

IF @Modo <> N'RESPALDAR'
BEGIN
    IF NULLIF(LTRIM(RTRIM(@Destino)), N'') IS NULL OR LOWER(@Destino) = LOWER(@Origen)
        THROW 51003, N'Indica un nombre nuevo y distinto de Desd_app para la base de pruebas.', 1;
    IF DB_ID(@Destino) IS NOT NULL
        THROW 51004, N'La base de destino ya existe. Elige un nombre nuevo.', 1;

    SET @CarpetaDatos = COALESCE(@CarpetaDatos, CONVERT(nvarchar(4000), SERVERPROPERTY(N'InstanceDefaultDataPath')));
    SET @CarpetaLog = COALESCE(@CarpetaLog, CONVERT(nvarchar(4000), SERVERPROPERTY(N'InstanceDefaultLogPath')));
    IF NULLIF(@CarpetaDatos, N'') IS NULL OR NULLIF(@CarpetaLog, N'') IS NULL
        THROW 51005, N'Indica las carpetas de datos y log del servidor.', 1;
    IF RIGHT(@CarpetaDatos, 1) NOT IN (N'\', N'/')
        SET @CarpetaDatos += CASE WHEN LEFT(@CarpetaDatos, 1) = N'/' THEN N'/' ELSE N'\' END;
    IF RIGHT(@CarpetaLog, 1) NOT IN (N'\', N'/')
        SET @CarpetaLog += CASE WHEN LEFT(@CarpetaLog, 1) = N'/' THEN N'/' ELSE N'\' END;
END;

-- Un nombre de archivo distinto por ejecución evita reutilizar respaldos o archivos de otra base.
DECLARE @Etiqueta nvarchar(64) = N'Desd_app_copia_' + CONVERT(nvarchar(36), NEWID());
IF @Modo = N'RESTAURAR'
BEGIN
    IF NULLIF(LTRIM(RTRIM(@ArchivoRespaldo)), N'') IS NULL
        THROW 51006, N'Indica el .bak de Desd_app que generó este script. Se usará el conjunto 1.', 1;
END
ELSE
BEGIN
    IF NOT EXISTS (SELECT 1 FROM sys.databases WHERE name = @Origen AND state = 0 AND source_database_id IS NULL)
        THROW 51007, N'Desd_app debe existir y estar en línea en la instancia de origen.', 1;
    SET @CarpetaRespaldo = COALESCE(
        NULLIF(@CarpetaRespaldo, N''),
        CONVERT(nvarchar(4000), SERVERPROPERTY(N'InstanceDefaultBackupPath')),
        N''
    );
    -- Si la propiedad no está disponible, SQL Server resuelve el nombre en su carpeta de respaldo.
    IF @CarpetaRespaldo <> N'' AND RIGHT(@CarpetaRespaldo, 1) NOT IN (N'\', N'/')
        SET @CarpetaRespaldo += CASE WHEN LEFT(@CarpetaRespaldo, 1) = N'/' THEN N'/' ELSE N'\' END;
    IF LEN(@CarpetaRespaldo) + LEN(@Etiqueta) + 4 > 260
        THROW 51009, N'La ruta del respaldo es demasiado larga. Usa una carpeta más corta.', 1;

    SET @ArchivoRespaldo = @CarpetaRespaldo + @Etiqueta + N'.bak';
    SELECT @InstanciaActual AS instancia, @Origen AS origen,
           CASE WHEN @Modo = N'COPIAR' THEN @Destino END AS base_destino,
           @ArchivoRespaldo AS archivo_respaldo;

    BEGIN TRY
        BACKUP DATABASE @Origen TO DISK = @ArchivoRespaldo
            WITH COPY_ONLY, CHECKSUM, STOP_ON_ERROR, NOINIT, STATS = 10;
    END TRY
    BEGIN CATCH
        THROW;
    END CATCH;
END;

IF @Modo = N'RESPALDAR'
BEGIN
    BEGIN TRY
        RESTORE VERIFYONLY FROM DISK = @ArchivoRespaldo WITH FILE = 1, CHECKSUM, STOP_ON_ERROR;
    END TRY
    BEGIN CATCH
        THROW;
    END CATCH;
    SELECT @ArchivoRespaldo AS respaldo_verificado;
    RETURN;
END;

-- Leer los nombres lógicos del respaldo, incluidos archivos secundarios y contenedores.
DECLARE @ArchivosRespaldo table (
    LogicalName nvarchar(128), PhysicalName nvarchar(260), [Type] char(1), FileGroupName nvarchar(128),
    Size numeric(20,0), MaxSize numeric(20,0), FileID bigint, CreateLSN numeric(25,0), DropLSN numeric(25,0),
    UniqueID uniqueidentifier, ReadOnlyLSN numeric(25,0), ReadWriteLSN numeric(25,0), BackupSizeInBytes bigint,
    SourceBlockSize int, FileGroupID int, LogGroupGUID uniqueidentifier, DifferentialBaseLSN numeric(25,0),
    DifferentialBaseGUID uniqueidentifier, IsReadOnly bit, IsPresent bit, TDEThumbprint varbinary(32),
    SnapshotURL nvarchar(360)
);

INSERT INTO @ArchivosRespaldo
    EXEC sys.sp_executesql N'RESTORE FILELISTONLY FROM DISK = @Archivo WITH FILE = 1;',
        N'@Archivo nvarchar(4000)', @Archivo = @ArchivoRespaldo;

IF NOT EXISTS (SELECT 1 FROM @ArchivosRespaldo WHERE IsPresent = 1 AND [Type] = 'D')
   OR NOT EXISTS (SELECT 1 FROM @ArchivosRespaldo WHERE IsPresent = 1 AND [Type] = 'L')
   OR EXISTS (SELECT 1 FROM @ArchivosRespaldo WHERE IsPresent = 0 AND DropLSN IS NULL)
   OR EXISTS (SELECT 1 FROM @ArchivosRespaldo WHERE IsPresent = 1 AND [Type] NOT IN ('D', 'L', 'S', 'F'))
    THROW 51010, N'El respaldo no contiene los archivos esperados para una restauración completa.', 1;

DECLARE @RutasDestino table (LogicalName nvarchar(128), FileID bigint, Ruta nvarchar(4000));
INSERT @RutasDestino (LogicalName, FileID, Ruta)
SELECT LogicalName, FileID,
    CASE WHEN [Type] = 'L' THEN @CarpetaLog ELSE @CarpetaDatos END
    + @Etiqueta + N'_' + [Type] + N'_' + CONVERT(nvarchar(20), FileID)
    + CASE WHEN [Type] = 'L' THEN N'.ldf'
           WHEN [Type] = 'D' AND FileID = 1 THEN N'.mdf'
           WHEN [Type] = 'D' THEN N'.ndf'
           ELSE N'' END
FROM @ArchivosRespaldo
WHERE IsPresent = 1;

IF EXISTS (SELECT 1 FROM @RutasDestino WHERE LEN(Ruta) > 260)
    THROW 51011, N'Una ruta de archivo restaurado es demasiado larga. Usa carpetas más cortas.', 1;

DECLARE @MovimientosXml xml;
DECLARE @Mover nvarchar(max);

SELECT @MovimientosXml = (
    SELECT N', MOVE N''' + REPLACE(LogicalName, N'''', N'''''') + N''' TO N'''
        + REPLACE(Ruta, N'''', N'''''') + N''''
    FROM @RutasDestino
    ORDER BY FileID
    FOR XML PATH(''), TYPE
);
SELECT @Mover = @MovimientosXml.value('.', 'nvarchar(max)');

SELECT LogicalName AS nombre_logico, Ruta AS ruta_destino FROM @RutasDestino ORDER BY FileID;

BEGIN TRY
    DECLARE @Sql nvarchar(max) = N'RESTORE VERIFYONLY FROM DISK = @Archivo WITH FILE = 1, CHECKSUM, STOP_ON_ERROR' + @Mover + N';';
    EXEC sys.sp_executesql @Sql, N'@Archivo nvarchar(4000)', @Archivo = @ArchivoRespaldo;

    IF DB_ID(@Destino) IS NOT NULL
        THROW 51004, N'La base de destino ya existe. Elige un nombre nuevo.', 1;

    -- RESTRICTED_USER deja la copia disponible inicialmente para los administradores.
    SET @Sql = N'RESTORE DATABASE ' + QUOTENAME(@Destino)
        + N' FROM DISK = @Archivo WITH FILE = 1, CHECKSUM, RECOVERY, RESTRICTED_USER, STATS = 10' + @Mover + N';';
    EXEC sys.sp_executesql @Sql, N'@Archivo nvarchar(4000)', @Archivo = @ArchivoRespaldo;

    SET @Sql = N'DBCC CHECKDB (' + QUOTENAME(@Destino, N'''') + N') WITH NO_INFOMSGS;';
    EXEC sys.sp_executesql @Sql;
END TRY
BEGIN CATCH
    THROW;
END CATCH;

SELECT @InstanciaActual AS instancia, name AS base_restaurada, state_desc AS estado,
       user_access_desc AS acceso, @ArchivoRespaldo AS archivo_respaldo
FROM sys.databases WHERE name = @Destino;

/*
    Los scripts de pruebas apuntan a Desd_app_Pruebas. Si configuraste otro nombre,
    adapta los USE y los guardas de base en copias de esos scripts. Verifica con
    SELECT SERVERPROPERTY('ServerName') AS instancia, DB_NAME() AS base_actual.

    Configura la instancia, el catálogo y las credenciales de pruebas en la app.
    Si el usuario de la app necesita acceso normal, revisa primero quién puede entrar
    a la copia y cambia el acceso de la base restaurada a MULTI_USER desde SSMS.
*/
