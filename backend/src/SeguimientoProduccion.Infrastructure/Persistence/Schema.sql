IF OBJECT_ID(N'dbo.[user]', N'U') IS NULL
    THROW 50001, 'La tabla dbo.user del sistema actual no existe.', 1;
IF OBJECT_ID(N'dbo.encargado_users', N'U') IS NULL
    THROW 50002, 'La tabla dbo.encargado_users del sistema actual no existe.', 1;

IF OBJECT_ID(N'dbo.production_import', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.production_import (
        id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_production_import PRIMARY KEY,
        kind nvarchar(32) NOT NULL,
        file_name nvarchar(260) NOT NULL,
        imported_at datetimeoffset NOT NULL,
        imported_by_user_id int NOT NULL,
        accepted_rows int NOT NULL,
        rejected_rows int NOT NULL,
        CONSTRAINT FK_production_import_user FOREIGN KEY (imported_by_user_id) REFERENCES dbo.[user](id)
    );
END;

IF OBJECT_ID(N'dbo.production_record', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.production_record (
        id nvarchar(250) NOT NULL CONSTRAINT PK_production_record PRIMARY KEY,
        reception_date_raw nvarchar(4000) NOT NULL,
        reception_date date NULL,
        pys_box nvarchar(4000) NOT NULL,
        processing_box nvarchar(4000) NOT NULL,
        series_or_subseries nvarchar(4000) NOT NULL,
        storage_unit nvarchar(4000) NOT NULL,
        record_type nvarchar(4000) NOT NULL,
        record_number nvarchar(4000) NOT NULL,
        observations nvarchar(4000) NOT NULL,
        additional nvarchar(4000) NOT NULL,
        leader_name nvarchar(4000) NOT NULL,
        assigned_user_id int NULL,
        imported_at datetimeoffset NOT NULL,
        imported_by_user_id int NOT NULL,
        import_batch_id int NOT NULL,
        work_started_at datetimeoffset NULL,
        work_completed_at datetimeoffset NULL,
        work_completed_by_user_id int NULL,
        concurrency_token rowversion NOT NULL,
        CONSTRAINT FK_production_record_import FOREIGN KEY (import_batch_id) REFERENCES dbo.production_import(id),
        CONSTRAINT FK_production_record_importer FOREIGN KEY (imported_by_user_id) REFERENCES dbo.[user](id),
        CONSTRAINT FK_production_record_assigned_user FOREIGN KEY (assigned_user_id) REFERENCES dbo.[user](id),
        CONSTRAINT FK_production_record_completed_by FOREIGN KEY (work_completed_by_user_id) REFERENCES dbo.[user](id)
    );
    CREATE INDEX IX_production_record_assigned_user_id ON dbo.production_record(assigned_user_id);
    CREATE INDEX IX_production_record_work_completed_at ON dbo.production_record(work_completed_at);
    CREATE INDEX IX_production_record_reception_date ON dbo.production_record(reception_date);
END;

IF COL_LENGTH(N'dbo.production_record', N'reception_date_raw') = 500
    ALTER TABLE dbo.production_record ALTER COLUMN reception_date_raw nvarchar(4000) NOT NULL;
IF COL_LENGTH(N'dbo.production_record', N'pys_box') = 500
    ALTER TABLE dbo.production_record ALTER COLUMN pys_box nvarchar(4000) NOT NULL;
IF COL_LENGTH(N'dbo.production_record', N'processing_box') = 500
    ALTER TABLE dbo.production_record ALTER COLUMN processing_box nvarchar(4000) NOT NULL;
IF COL_LENGTH(N'dbo.production_record', N'record_number') = 500
    ALTER TABLE dbo.production_record ALTER COLUMN record_number nvarchar(4000) NOT NULL;
IF COL_LENGTH(N'dbo.production_record', N'leader_name') = 500
    ALTER TABLE dbo.production_record ALTER COLUMN leader_name nvarchar(4000) NOT NULL;

IF OBJECT_ID(N'dbo.production_note', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.production_note (
        id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_production_note PRIMARY KEY,
        reference_id nvarchar(250) NOT NULL,
        kind nvarchar(32) NOT NULL,
        note nvarchar(4000) NOT NULL,
        created_at datetimeoffset NOT NULL,
        created_by_user_id int NOT NULL,
        import_batch_id int NULL,
        CONSTRAINT FK_production_note_user FOREIGN KEY (created_by_user_id) REFERENCES dbo.[user](id),
        CONSTRAINT FK_production_note_import FOREIGN KEY (import_batch_id) REFERENCES dbo.production_import(id)
    );
    CREATE INDEX IX_production_note_reference_created ON dbo.production_note(reference_id, created_at);
END;

IF OBJECT_ID(N'dbo.production_leader_user', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.production_leader_user (
        leader_key nvarchar(250) NOT NULL CONSTRAINT PK_production_leader_user PRIMARY KEY,
        leader_name nvarchar(250) NOT NULL,
        user_id int NOT NULL,
        CONSTRAINT FK_production_leader_user_user FOREIGN KEY (user_id) REFERENCES dbo.[user](id) ON DELETE CASCADE
    );
END;
