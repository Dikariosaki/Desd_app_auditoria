# Requerimientos

Vamos a hacer un aplicativo de seguimiento y estandarizacion en c# y angular, el backend con clean architecture y el frontend en una arquitectura por ramas, tenemos estos requerimientos


Inventario para manejo de produccion,
filtro para produccion ver por usuario

cargue de entrada bajo excel, se maneja por id, id de caja

el id llamara a todos los campos del excel, si no existe el id, se va a crear una opcion de agregar o poner observacion, tambien existira esto de forma masiva mediante otro excel

dashboard para verificar produccion, graficos de tiempo, de nivel de produccion, y filtrado por persona,
tiempo promedio 

vamos a ver metrizas avanzadas de todo segun los roles


## Ejemplo entrada Excel
RECEPCION PYS	CAJA PYS	CAJA PROC	ID	SERIE O  SUBSERIE	IDENTIFICACION DE LA UNIDAD DE ALMACENAMIENTO (EXPEDIENTE, CARPETA, LIBRO)	TIPO	NUMERO	OBSERVACIONES	ADICIONALES	LIDER
26-nov	000001	C2836	99959	Procesos Disciplinarios	155-101586-2004	ANEXO     	4	SAAVEDRA SAENZ, CARLOS OVIDIO		ELKIN A. LOPEZ
26-nov	000001	C2836	99960	Procesos Disciplinarios	155-101586-2004	ANEXO     	5	SAAVEDRA SAENZ, CARLOS OVIDIO		ELKIN A. LOPEZ




## db actual

USE [Desd_app]
GO
/****** Objeto: UserDefinedFunction [dbo].[desd_report_confidence] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE FUNCTION [dbo].[desd_report_confidence](@value nvarchar(4000))
RETURNS float
AS
BEGIN
    -- Keep the same numeric characters used by the PostgreSQL report.
    DECLARE @position int = PATINDEX(N'%[^0-9.]%', COALESCE(@value, '') COLLATE Latin1_General_100_BIN2);
    WHILE @position > 0
    BEGIN
        SET @value = STUFF(@value, @position, 1, '');
        SET @position = PATINDEX(N'%[^0-9.]%', COALESCE(@value, '') COLLATE Latin1_General_100_BIN2);
    END;
    RETURN COALESCE(TRY_CONVERT(float, NULLIF(@value, '')), 0);
END;

GO
/****** Objeto: Table [dbo].[result_item] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[result_item](
	[id] [int] IDENTITY(1,1) NOT NULL,
	[result_id] [int] NULL,
	[task_id] [nvarchar](250) NOT NULL,
	[data] [nvarchar](max) NOT NULL,
	[created_at] [datetime2](6) NOT NULL,
PRIMARY KEY CLUSTERED 
(
	[id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]
GO
/****** Objeto: View [dbo].[desd_result_prediction_source] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

CREATE   VIEW [dbo].[desd_result_prediction_source] AS
SELECT ri.id AS result_item_id, payload.nombre_archivo,
       TRY_CONVERT(int, NULLIF(payload.pagina, N'')) AS pagina,
       payload.modelo, payload.nombre_clase,
       TRY_CONVERT(decimal(19, 8), CASE
           WHEN RIGHT(raw.confianza, 1) <> N'%' AND score.value BETWEEN 0 AND 1 THEN score.value * 100
           ELSE score.value END) AS confianza_pct,
       TRY_CONVERT(float, NULLIF(payload.tiempo_inferencia, N'')) AS tiempo_inferencia
FROM dbo.result_item ri
CROSS APPLY OPENJSON(ri.data) WITH (
    nombre_archivo nvarchar(max),
    pagina nvarchar(max),
    modelo nvarchar(max),
    nombre_clase nvarchar(max),
    confianza nvarchar(max),
    tiempo_inferencia nvarchar(max)
) payload
CROSS APPLY (VALUES (LTRIM(RTRIM(payload.confianza)))) raw(confianza)
CROSS APPLY (VALUES (TRY_CONVERT(float, NULLIF(LTRIM(RTRIM(
    CASE WHEN RIGHT(raw.confianza, 1) = N'%'
         THEN LEFT(raw.confianza, LEN(raw.confianza) - 1) ELSE raw.confianza END)), N'')))) score(value)
WHERE SUBSTRING(ri.data, PATINDEX(N'%[^ ' + NCHAR(9) + NCHAR(10) + NCHAR(13) + N']%', ri.data), 1) = N'{' AND payload.nombre_archivo IS NOT NULL;

GO
/****** Objeto: View [dbo].[desd_result_duplicate_source] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO

CREATE   VIEW [dbo].[desd_result_duplicate_source] AS
SELECT ri.id AS result_item_id, payload.filename,
       TRY_CONVERT(int, NULLIF(payload.pagina1, N'')) AS pagina1,
       TRY_CONVERT(int, NULLIF(payload.pagina2, N'')) AS pagina2,
       TRY_CONVERT(float, NULLIF(payload.similitud, N'')) AS similitud,
       payload.message
FROM dbo.result_item ri
CROSS APPLY OPENJSON(ri.data) WITH (
    filename nvarchar(max),
    nombre_archivo nvarchar(max),
    pagina1 nvarchar(max),
    pagina2 nvarchar(max),
    similitud nvarchar(max),
    message nvarchar(max)
) payload
WHERE SUBSTRING(ri.data, PATINDEX(N'%[^ ' + NCHAR(9) + NCHAR(10) + NCHAR(13) + N']%', ri.data), 1) = N'{'
  AND payload.filename IS NOT NULL AND payload.nombre_archivo IS NULL;

GO
/****** Objeto: Table [dbo].[activity_event] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[activity_event](
	[id] [bigint] IDENTITY(1,1) NOT NULL,
	[occurred_at] [datetime2](6) NOT NULL,
	[actor_id] [int] NOT NULL,
	[actor_name] [nvarchar](250) NOT NULL,
	[action] [varchar](40) NOT NULL,
	[target_id] [nvarchar](250) NOT NULL,
	[http_status] [smallint] NOT NULL,
PRIMARY KEY CLUSTERED 
(
	[id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
/****** Objeto: Table [dbo].[allowed_ips] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[allowed_ips](
	[id] [int] IDENTITY(1,1) NOT NULL,
	[ip] [nvarchar](250) NOT NULL,
	[is_active] [bit] NOT NULL,
	[created_at] [datetime2](6) NOT NULL,
	[updated_at] [datetime2](6) NOT NULL,
PRIMARY KEY CLUSTERED 
(
	[id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY],
UNIQUE NONCLUSTERED 
(
	[ip] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
/****** Objeto: Table [dbo].[desd_schema_migrations] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[desd_schema_migrations](
	[version] [int] NOT NULL,
	[applied_at] [datetime2](6) NOT NULL,
PRIMARY KEY CLUSTERED 
(
	[version] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
/****** Objeto: Table [dbo].[encargado_users] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[encargado_users](
	[encargado_id] [int] NOT NULL,
	[user_id] [int] NOT NULL,
	[created_at] [datetime2](6) NOT NULL,
PRIMARY KEY CLUSTERED 
(
	[encargado_id] ASC,
	[user_id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
/****** Objeto: Table [dbo].[result] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[result](
	[id] [int] IDENTITY(1,1) NOT NULL,
	[collection_id] [nvarchar](250) NOT NULL,
	[user_id] [int] NOT NULL,
	[created_at] [datetime2](6) NOT NULL,
	[updated_at] [datetime2](6) NOT NULL,
PRIMARY KEY CLUSTERED 
(
	[id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY],
UNIQUE NONCLUSTERED 
(
	[collection_id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
/****** Objeto: Table [dbo].[result_duplicate] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[result_duplicate](
	[result_item_id] [int] NOT NULL,
	[filename] [nvarchar](max) NOT NULL,
	[pagina1] [int] NULL,
	[pagina2] [int] NULL,
	[similitud] [float] NULL,
	[message] [nvarchar](max) NULL,
PRIMARY KEY CLUSTERED 
(
	[result_item_id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]
GO
/****** Objeto: Table [dbo].[result_file] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[result_file](
	[id] [int] IDENTITY(1,1) NOT NULL,
	[result_id] [int] NOT NULL,
	[task_id] [nvarchar](250) NOT NULL,
	[filename] [nvarchar](500) NOT NULL,
	[file_path] [nvarchar](max) NOT NULL,
	[source] [varchar](50) NOT NULL,
	[pages] [int] NOT NULL,
	[size_bytes] [bigint] NOT NULL,
	[created_at] [datetime2](6) NOT NULL,
PRIMARY KEY CLUSTERED 
(
	[id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]
GO
/****** Objeto: Table [dbo].[result_prediction] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[result_prediction](
	[result_item_id] [int] NOT NULL,
	[nombre_archivo] [nvarchar](max) NOT NULL,
	[pagina] [int] NULL,
	[modelo] [nvarchar](max) NULL,
	[nombre_clase] [nvarchar](max) NULL,
	[confianza_pct] [decimal](19, 8) NULL,
	[tiempo_inferencia] [float] NULL,
PRIMARY KEY CLUSTERED 
(
	[result_item_id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]
GO
/****** Objeto: Table [dbo].[result_status] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[result_status](
	[id] [int] IDENTITY(1,1) NOT NULL,
	[result_id] [int] NOT NULL,
	[status] [varchar](16) NOT NULL,
	[total_files] [int] NULL,
	[total_files_processed] [int] NULL,
	[total_items_expected] [int] NULL,
	[total_items_processed] [int] NOT NULL,
	[models] [nvarchar](250) NULL,
	[current_file] [nvarchar](250) NULL,
	[last_updated] [datetime2](6) NOT NULL,
PRIMARY KEY CLUSTERED 
(
	[id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY],
UNIQUE NONCLUSTERED 
(
	[result_id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
/****** Objeto: Table [dbo].[user] Fecha de script: 2/12/2026 4:52:21 p. m. ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
CREATE TABLE [dbo].[user](
	[id] [int] IDENTITY(1,1) NOT NULL,
	[username] [nvarchar](250) NOT NULL,
	[password] [varchar](250) NOT NULL,
	[role] [varchar](50) NOT NULL,
	[is_admin] [bit] NOT NULL,
	[is_active] [bit] NOT NULL,
	[created_at] [datetime2](6) NOT NULL,
	[updated_at] [datetime2](6) NOT NULL,
PRIMARY KEY CLUSTERED 
(
	[id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY],
UNIQUE NONCLUSTERED 
(
	[username] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON [PRIMARY]
) ON [PRIMARY]
GO
ALTER TABLE [dbo].[activity_event] ADD  DEFAULT (sysutcdatetime()) FOR [occurred_at]
GO
ALTER TABLE [dbo].[activity_event] ADD  DEFAULT ('') FOR [target_id]
GO
ALTER TABLE [dbo].[allowed_ips] ADD  DEFAULT ((1)) FOR [is_active]
GO
ALTER TABLE [dbo].[allowed_ips] ADD  DEFAULT (sysutcdatetime()) FOR [created_at]
GO
ALTER TABLE [dbo].[allowed_ips] ADD  DEFAULT (sysutcdatetime()) FOR [updated_at]
GO
ALTER TABLE [dbo].[desd_schema_migrations] ADD  DEFAULT (sysutcdatetime()) FOR [applied_at]
GO
ALTER TABLE [dbo].[encargado_users] ADD  DEFAULT (sysutcdatetime()) FOR [created_at]
GO
ALTER TABLE [dbo].[result] ADD  DEFAULT (sysutcdatetime()) FOR [created_at]
GO
ALTER TABLE [dbo].[result] ADD  DEFAULT (sysutcdatetime()) FOR [updated_at]
GO
ALTER TABLE [dbo].[result_file] ADD  DEFAULT ('') FOR [file_path]
GO
ALTER TABLE [dbo].[result_file] ADD  DEFAULT ('api') FOR [source]
GO
ALTER TABLE [dbo].[result_file] ADD  DEFAULT ((0)) FOR [pages]
GO
ALTER TABLE [dbo].[result_file] ADD  DEFAULT ((0)) FOR [size_bytes]
GO
ALTER TABLE [dbo].[result_file] ADD  DEFAULT (sysutcdatetime()) FOR [created_at]
GO
ALTER TABLE [dbo].[result_item] ADD  DEFAULT (sysutcdatetime()) FOR [created_at]
GO
ALTER TABLE [dbo].[result_status] ADD  DEFAULT ('UPLOADING') FOR [status]
GO
ALTER TABLE [dbo].[result_status] ADD  DEFAULT ((0)) FOR [total_files_processed]
GO
ALTER TABLE [dbo].[result_status] ADD  DEFAULT ((0)) FOR [total_items_processed]
GO
ALTER TABLE [dbo].[result_status] ADD  DEFAULT (sysutcdatetime()) FOR [last_updated]
GO
ALTER TABLE [dbo].[user] ADD  DEFAULT ('user') FOR [role]
GO
ALTER TABLE [dbo].[user] ADD  DEFAULT ((0)) FOR [is_admin]
GO
ALTER TABLE [dbo].[user] ADD  DEFAULT ((1)) FOR [is_active]
GO
ALTER TABLE [dbo].[user] ADD  DEFAULT (sysutcdatetime()) FOR [created_at]
GO
ALTER TABLE [dbo].[user] ADD  DEFAULT (sysutcdatetime()) FOR [updated_at]
GO
ALTER TABLE [dbo].[encargado_users]  WITH CHECK ADD FOREIGN KEY([encargado_id])
REFERENCES [dbo].[user] ([id])
GO
ALTER TABLE [dbo].[encargado_users]  WITH CHECK ADD FOREIGN KEY([user_id])
REFERENCES [dbo].[user] ([id])
GO
ALTER TABLE [dbo].[result]  WITH CHECK ADD FOREIGN KEY([user_id])
REFERENCES [dbo].[user] ([id])
GO
ALTER TABLE [dbo].[result_duplicate]  WITH CHECK ADD FOREIGN KEY([result_item_id])
REFERENCES [dbo].[result_item] ([id])
ON DELETE CASCADE
GO
ALTER TABLE [dbo].[result_file]  WITH CHECK ADD FOREIGN KEY([result_id])
REFERENCES [dbo].[result] ([id])
ON DELETE CASCADE
GO
ALTER TABLE [dbo].[result_item]  WITH CHECK ADD FOREIGN KEY([result_id])
REFERENCES [dbo].[result] ([id])
ON DELETE CASCADE
GO
ALTER TABLE [dbo].[result_prediction]  WITH CHECK ADD FOREIGN KEY([result_item_id])
REFERENCES [dbo].[result_item] ([id])
ON DELETE CASCADE
GO
ALTER TABLE [dbo].[result_status]  WITH CHECK ADD FOREIGN KEY([result_id])
REFERENCES [dbo].[result] ([id])
GO
ALTER TABLE [dbo].[activity_event]  WITH CHECK ADD CHECK  (([http_status]>=(200) AND [http_status]<=(599)))
GO
ALTER TABLE [dbo].[encargado_users]  WITH CHECK ADD CHECK  (([encargado_id]<>[user_id]))
GO
ALTER TABLE [dbo].[result_item]  WITH CHECK ADD CHECK  ((isjson([data])=(1)))
GO
ALTER TABLE [dbo].[result_status]  WITH CHECK ADD CHECK  (([status]='FAILED' OR [status]='COMPLETED' OR [status]='RUNNING' OR [status]='PENDING' OR [status]='UPLOADING'))
GO
