using Microsoft.EntityFrameworkCore;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class ProductionDbContext(DbContextOptions<ProductionDbContext> options, ITenantContext? tenantContext = null) : DbContext(options)
{
    // -1 is reserved for isolated in-memory contexts used by existing tests. HTTP requests
    // always receive the registered tenant context, where no claim resolves to 0 (fail closed).
    public int CurrentEmpresaId => tenantContext?.EmpresaId ?? -1;
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Empresa> Empresas => Set<Empresa>();
    public DbSet<EmpresaUsuario> EmpresaUsuarios => Set<EmpresaUsuario>();
    public DbSet<AuditResult> AuditResults => Set<AuditResult>();
    public DbSet<AuditResultFile> AuditResultFiles => Set<AuditResultFile>();
    public DbSet<AuditResultItem> AuditResultItems => Set<AuditResultItem>();
    public DbSet<AuditResultStatus> AuditResultStatuses => Set<AuditResultStatus>();
    public DbSet<AuditResultPrediction> AuditResultPredictions => Set<AuditResultPrediction>();
    public DbSet<AuditResultDuplicate> AuditResultDuplicates => Set<AuditResultDuplicate>();
    public DbSet<ManagerUser> ManagerUsers => Set<ManagerUser>();
    public DbSet<ProductionEntry> Entries => Set<ProductionEntry>();
    public DbSet<ProductionNote> Notes => Set<ProductionNote>();
    public DbSet<ProductionImport> Imports => Set<ProductionImport>();
    public DbSet<ProductionAssignmentChange> AssignmentChanges => Set<ProductionAssignmentChange>();
    public DbSet<LeaderUserMapping> LeaderMappings => Set<LeaderUserMapping>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.ToTable("user", "dbo");
            entity.HasKey(user => user.Id);
            entity.Property(user => user.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(user => user.Username).HasColumnName("username").HasMaxLength(250).IsRequired();
            entity.HasIndex(user => user.Username).IsUnique();
            entity.Property(user => user.PasswordHash).HasColumnName("password").HasColumnType("varchar(250)").IsUnicode(false).IsRequired();
            entity.Property(user => user.Role).HasColumnName("role").HasMaxLength(50).IsRequired();
            entity.Property(user => user.IsAdmin).HasColumnName("is_admin");
            entity.Property(user => user.IsSuperAdmin).HasColumnName("is_super_admin");
            entity.Property(user => user.IsActive).HasColumnName("is_active");
            entity.Property(user => user.CreatedAt).HasColumnName("created_at");
            entity.Property(user => user.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<Empresa>(entity =>
        {
            entity.ToTable("empresa", "dbo");
            entity.HasKey(company => company.Id);
            entity.Property(company => company.Id).HasColumnName("id").UseIdentityColumn();
            entity.Property(company => company.Codigo).HasColumnName("codigo_visible").HasMaxLength(80)
                .HasComputedColumnSql("ISNULL([codigo], N'EMP:' + CONVERT(nvarchar(11), [id]))", stored: true);
            entity.Property(company => company.Nombre).HasColumnName("nombre").HasMaxLength(250).IsRequired();
            entity.Property(company => company.NombreProducto).HasColumnName("nombre_producto").HasMaxLength(250);
            entity.Property(company => company.Descripcion).HasColumnName("descripcion").HasMaxLength(1000);
            entity.Property(company => company.NivelConfianza).HasColumnName("nivel_confianza");
            entity.Property(company => company.MinDpi).HasColumnName("min_dpi");
            entity.Property(company => company.IsActive).HasColumnName("is_active");
        });

        modelBuilder.Entity<EmpresaUsuario>(entity =>
        {
            entity.ToTable("empresa_usuario", "dbo");
            entity.HasKey(membership => new { membership.EmpresaId, membership.UserId });
            entity.Property(membership => membership.EmpresaId).HasColumnName("empresa_id");
            entity.Property(membership => membership.UserId).HasColumnName("user_id");
            entity.Property(membership => membership.Role).HasColumnName("role").HasMaxLength(50).IsRequired();
            entity.Property(membership => membership.IsActive).HasColumnName("is_active");
        });

        modelBuilder.Entity<AuditResult>(entity =>
        {
            entity.ToTable("result", "dbo");
            entity.HasKey(result => result.Id);
            entity.Property(result => result.EmpresaId).HasColumnName("empresa_id");
            entity.Property(result => result.Id).HasColumnName("id");
            entity.Property(result => result.CollectionId).HasColumnName("collection_id").HasMaxLength(250).IsRequired();
            entity.Property(result => result.UserId).HasColumnName("user_id");
            entity.Property(result => result.CreatedAt).HasColumnName("created_at");
            entity.Property(result => result.UpdatedAt).HasColumnName("updated_at");
            entity.Property(result => result.DeletedAt).HasColumnName("deleted_at");
        });

        modelBuilder.Entity<AuditResultFile>(entity =>
        {
            entity.ToTable("result_file", "dbo");
            entity.HasKey(file => file.Id);
            entity.Property(file => file.EmpresaId).HasColumnName("empresa_id");
            entity.Property(file => file.Id).HasColumnName("id");
            entity.Property(file => file.ResultId).HasColumnName("result_id");
            entity.Property(file => file.TaskId).HasColumnName("task_id").HasMaxLength(250).IsRequired();
            entity.Property(file => file.FileName).HasColumnName("filename").HasMaxLength(500).IsRequired();
            entity.Property(file => file.Pages).HasColumnName("pages");
            entity.Property(file => file.SizeBytes).HasColumnName("size_bytes");
            entity.Property(file => file.FileFormat).HasColumnName("file_format");
            entity.Property(file => file.DpiX).HasColumnName("dpi_x");
            entity.Property(file => file.DpiY).HasColumnName("dpi_y");
            entity.Property(file => file.HasOcr).HasColumnName("has_ocr");
            entity.Property(file => file.DpiApprovedByUserId).HasColumnName("dpi_approved_by_user_id");
            entity.Property(file => file.DpiApprovedAtUtc).HasColumnName("dpi_approved_at_utc");
            entity.Property(file => file.DpiApprovalReason).HasColumnName("dpi_approval_reason").HasMaxLength(500);
        });

        modelBuilder.Entity<AuditResultItem>(entity =>
        {
            entity.ToTable("result_item", "dbo");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.EmpresaId).HasColumnName("empresa_id");
            entity.Property(item => item.Id).HasColumnName("id");
            entity.Property(item => item.ResultId).HasColumnName("result_id");
            entity.Property(item => item.ResultFileId).HasColumnName("result_file_id");
        });

        modelBuilder.Entity<AuditResultStatus>(entity =>
        {
            entity.ToTable("result_status", "dbo");
            entity.HasKey(status => status.Id);
            entity.Property(status => status.EmpresaId).HasColumnName("empresa_id");
            entity.Property(status => status.Id).HasColumnName("id");
            entity.Property(status => status.ResultId).HasColumnName("result_id");
            entity.Property(status => status.Status).HasColumnName("status").HasMaxLength(16).IsUnicode(false).IsRequired();
            entity.Property(status => status.TotalFiles).HasColumnName("total_files");
            entity.Property(status => status.TotalFilesProcessed).HasColumnName("total_files_processed");
            entity.Property(status => status.TotalItemsExpected).HasColumnName("total_items_expected");
            entity.Property(status => status.TotalItemsProcessed).HasColumnName("total_items_processed");
            entity.Property(status => status.LastUpdated).HasColumnName("last_updated");
        });

        modelBuilder.Entity<AuditResultPrediction>(entity =>
        {
            entity.ToTable("result_prediction", "dbo");
            entity.HasKey(prediction => prediction.Id);
            entity.Property(prediction => prediction.EmpresaId).HasColumnName("empresa_id");
            entity.Property(prediction => prediction.Id).HasColumnName("id");
            entity.Property(prediction => prediction.ResultId).HasColumnName("result_id");
            entity.Property(prediction => prediction.ResultFileId).HasColumnName("result_file_id");
            entity.Property(prediction => prediction.Page).HasColumnName("pagina");
            entity.Property(prediction => prediction.Rotation).HasColumnName("rotacion");
            entity.Property(prediction => prediction.RotationConfidence).HasColumnName("rotacion_confianza_pct");
            entity.Property(prediction => prediction.Inclination).HasColumnName("inclinacion");
            entity.Property(prediction => prediction.InclinationConfidence).HasColumnName("inclinacion_confianza_pct");
            entity.Property(prediction => prediction.Crop).HasColumnName("corte");
            entity.Property(prediction => prediction.CropConfidence).HasColumnName("corte_confianza_pct");
            entity.Property(prediction => prediction.Legibility).HasColumnName("legibilidad");
            entity.Property(prediction => prediction.LegibilityConfidence).HasColumnName("legibilidad_confianza_pct");
            entity.Property(prediction => prediction.InferenceTime).HasColumnName("tiempo_inferencia");
            entity.Property(prediction => prediction.Blank).HasColumnName("blanco");
            entity.Property(prediction => prediction.BlankConfidence).HasColumnName("blanco_confianza_pct");
        });

        modelBuilder.Entity<AuditResultDuplicate>(entity =>
        {
            entity.ToTable("result_duplicate", "dbo");
            entity.HasKey(duplicate => duplicate.Id);
            entity.Property(duplicate => duplicate.EmpresaId).HasColumnName("empresa_id");
            entity.Property(duplicate => duplicate.Id).HasColumnName("id");
            entity.Property(duplicate => duplicate.ResultItemId).HasColumnName("result_item_id");
        });

        modelBuilder.Entity<ManagerUser>(entity =>
        {
            entity.ToTable("encargado_users", "dbo");
            entity.HasKey(link => new { link.EmpresaId, link.ManagerId, link.UserId });
            entity.Property(link => link.EmpresaId).HasColumnName("empresa_id");
            entity.Property(link => link.ManagerId).HasColumnName("encargado_id");
            entity.Property(link => link.UserId).HasColumnName("user_id");
        });

        modelBuilder.Entity<ProductionImport>(entity =>
        {
            entity.ToTable("production_import", "dbo");
            entity.HasKey(import => import.Id);
            entity.Property(import => import.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(import => import.EmpresaId).HasColumnName("empresa_id");
            entity.Property(import => import.Kind).HasColumnName("kind").HasMaxLength(32).IsRequired();
            entity.Property(import => import.FileName).HasColumnName("file_name").HasMaxLength(260).IsRequired();
            entity.Property(import => import.ImportedAt).HasColumnName("imported_at");
            entity.Property(import => import.ImportedByUserId).HasColumnName("imported_by_user_id");
            entity.Property(import => import.AcceptedRows).HasColumnName("accepted_rows");
            entity.Property(import => import.RejectedRows).HasColumnName("rejected_rows");
        });

        modelBuilder.Entity<LoadEvidence>(entity =>
        {
            entity.ToView("production_load_evidence", "dbo");
            entity.HasKey(load => new { load.EmpresaId, load.RecordId });
            entity.HasOne<ProductionEntry>().WithOne(entry => entry.Evidence)
                .HasForeignKey<LoadEvidence>(load => new { load.EmpresaId, load.RecordId });
        });
        modelBuilder.Entity<ProductionEntry>(entity =>
        {
            entity.ToTable("production_record", "dbo");
            entity.HasKey(record => new { record.EmpresaId, record.Id });
            entity.Property(record => record.EmpresaId).HasColumnName("empresa_id");
            entity.Property(record => record.Id).HasColumnName("id").HasMaxLength(250).ValueGeneratedNever();
            entity.Property(record => record.ReceptionDateRaw).HasColumnName("reception_date_raw").HasMaxLength(4000).IsRequired();
            entity.Property(record => record.ReceptionDate).HasColumnName("reception_date");
            entity.Property(record => record.PysBox).HasColumnName("pys_box").HasMaxLength(4000).IsRequired();
            entity.Property(record => record.ProcessingBox).HasColumnName("processing_box").HasMaxLength(4000).IsRequired();
            entity.Property(record => record.SeriesOrSubseries).HasColumnName("series_or_subseries").HasMaxLength(4000).IsRequired();
            entity.Property(record => record.StorageUnit).HasColumnName("storage_unit").HasMaxLength(4000).IsRequired();
            entity.Property(record => record.Type).HasColumnName("record_type").HasMaxLength(4000).IsRequired();
            entity.Property(record => record.Number).HasColumnName("record_number").HasMaxLength(4000).IsRequired();
            entity.Property(record => record.Observations).HasColumnName("observations").HasMaxLength(4000).IsRequired();
            entity.Property(record => record.Additional).HasColumnName("additional").HasMaxLength(4000).IsRequired();
            entity.Property(record => record.LeaderName).HasColumnName("leader_name").HasMaxLength(4000).IsRequired();
            entity.Property(record => record.AssignedUserId).HasColumnName("assigned_user_id");
            entity.Property(record => record.ImportedAt).HasColumnName("imported_at");
            entity.Property(record => record.ImportedByUserId).HasColumnName("imported_by_user_id");
            entity.Property(record => record.ImportBatchId).HasColumnName("import_batch_id");
            entity.Property(record => record.AssignedAt).HasColumnName("assigned_at");
            entity.Property(record => record.CoordinatorUserId).HasColumnName("coordinator_user_id");
            entity.Property(record => record.CoordinatorAssignedAt).HasColumnName("coordinator_assigned_at");
            entity.Property(record => record.CoordinatorAssignedByUserId).HasColumnName("coordinator_assigned_by_user_id");
            entity.Property(record => record.WorkStartedAt).HasColumnName("work_started_at");
            entity.Property(record => record.WorkOpenedAt).HasColumnName("work_opened_at");
            entity.Property(record => record.WorkOpenedByUserId).HasColumnName("work_opened_by_user_id");
            entity.Property(record => record.WorkCompletedAt).HasColumnName("work_completed_at");
            entity.Property(record => record.WorkCompletedByUserId).HasColumnName("work_completed_by_user_id");
            entity.Property(record => record.ConcurrencyToken).HasColumnName("concurrency_token");
            if (Database.IsSqlServer()) entity.Property(record => record.ConcurrencyToken).IsRowVersion();
            else entity.Property(record => record.ConcurrencyToken).IsConcurrencyToken().ValueGeneratedNever();
            entity.HasIndex(record => record.AssignedUserId);
            entity.HasIndex(record => record.WorkCompletedAt);
            entity.HasIndex(record => record.ReceptionDate);
            entity.HasOne<ProductionImport>().WithMany().HasForeignKey(record => record.ImportBatchId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductionAssignmentChange>(entity =>
        {
            entity.ToTable("production_assignment_history", "dbo");
            entity.HasKey(change => change.Id);
            entity.Property(change => change.Id).HasColumnName("id");
            entity.Property(change => change.EmpresaId).HasColumnName("empresa_id");
            entity.Property(change => change.ProductionRecordId).HasColumnName("production_record_id").HasMaxLength(250);
            entity.Property(change => change.ChangedByUserId).HasColumnName("changed_by_user_id");
            entity.Property(change => change.PreviousAssignedUserId).HasColumnName("previous_assigned_user_id");
            entity.Property(change => change.PreviousAssignedAt).HasColumnName("previous_assigned_at");
            entity.Property(change => change.NewAssignedUserId).HasColumnName("new_assigned_user_id");
            entity.Property(change => change.ChangedAtUtc).HasColumnName("changed_at_utc");
            entity.Property(change => change.Observation).HasColumnName("observation").HasMaxLength(500);
            entity.HasOne<ProductionEntry>().WithMany().HasForeignKey(change => new { change.EmpresaId, change.ProductionRecordId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasQueryFilter(change => CurrentEmpresaId < 0 || CurrentEmpresaId > 0 && change.EmpresaId == CurrentEmpresaId);
        });

        modelBuilder.Entity<ProductionNote>(entity =>
        {
            entity.ToTable("production_note", "dbo");
            entity.HasKey(note => note.Id);
            entity.Property(note => note.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(note => note.EmpresaId).HasColumnName("empresa_id");
            entity.Property(note => note.ReferenceId).HasColumnName("reference_id").HasMaxLength(250).IsRequired();
            entity.Property(note => note.Kind).HasColumnName("kind").HasMaxLength(32).IsRequired();
            entity.Property(note => note.Text).HasColumnName("note").HasMaxLength(4000).IsRequired();
            entity.Property(note => note.CreatedAt).HasColumnName("created_at");
            entity.Property(note => note.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.Property(note => note.ImportBatchId).HasColumnName("import_batch_id");
            entity.HasIndex(note => new { note.ReferenceId, note.CreatedAt });
            entity.HasOne<ProductionImport>().WithMany().HasForeignKey(note => note.ImportBatchId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LeaderUserMapping>(entity =>
        {
            entity.ToTable("production_leader_user", "dbo");
            entity.HasKey(mapping => new { mapping.EmpresaId, mapping.LeaderKey });
            entity.Property(mapping => mapping.EmpresaId).HasColumnName("empresa_id");
            entity.Property(mapping => mapping.LeaderKey).HasColumnName("leader_key").HasMaxLength(250);
            entity.Property(mapping => mapping.LeaderName).HasColumnName("leader_name").HasMaxLength(250).IsRequired();
            entity.Property(mapping => mapping.UserId).HasColumnName("user_id");
            entity.HasOne<AppUser>().WithMany().HasForeignKey(mapping => mapping.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ManagerUser>().HasQueryFilter(link => CurrentEmpresaId < 0 || CurrentEmpresaId > 0 && link.EmpresaId == CurrentEmpresaId);
        modelBuilder.Entity<ProductionImport>().HasQueryFilter(import => CurrentEmpresaId < 0 || CurrentEmpresaId > 0 && import.EmpresaId == CurrentEmpresaId);
        modelBuilder.Entity<ProductionEntry>().HasQueryFilter(record => CurrentEmpresaId < 0 || CurrentEmpresaId > 0 && record.EmpresaId == CurrentEmpresaId);
        modelBuilder.Entity<ProductionNote>().HasQueryFilter(note => CurrentEmpresaId < 0 || CurrentEmpresaId > 0 && note.EmpresaId == CurrentEmpresaId);
        modelBuilder.Entity<LeaderUserMapping>().HasQueryFilter(mapping => CurrentEmpresaId < 0 || CurrentEmpresaId > 0 && mapping.EmpresaId == CurrentEmpresaId);
        modelBuilder.Entity<AuditResult>().HasQueryFilter(result => CurrentEmpresaId < 0 || CurrentEmpresaId > 0 && result.EmpresaId == CurrentEmpresaId);
        modelBuilder.Entity<AuditResultFile>().HasQueryFilter(file => CurrentEmpresaId < 0 || CurrentEmpresaId > 0 && file.EmpresaId == CurrentEmpresaId);
        modelBuilder.Entity<AuditResultItem>().HasQueryFilter(item => CurrentEmpresaId < 0 || CurrentEmpresaId > 0 && item.EmpresaId == CurrentEmpresaId);
        modelBuilder.Entity<AuditResultStatus>().HasQueryFilter(status => CurrentEmpresaId < 0 || CurrentEmpresaId > 0 && status.EmpresaId == CurrentEmpresaId);
        modelBuilder.Entity<AuditResultPrediction>().HasQueryFilter(prediction => CurrentEmpresaId < 0 || CurrentEmpresaId > 0 && prediction.EmpresaId == CurrentEmpresaId);
        modelBuilder.Entity<AuditResultDuplicate>().HasQueryFilter(duplicate => CurrentEmpresaId < 0 || CurrentEmpresaId > 0 && duplicate.EmpresaId == CurrentEmpresaId);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampAndValidateTenantRows();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampAndValidateTenantRows();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampAndValidateTenantRows()
    {
        if (CurrentEmpresaId < 0) return;
        foreach (var entry in ChangeTracker.Entries().Where(entry => entry.Entity is ManagerUser or ProductionImport or ProductionAssignmentChange or ProductionEntry or ProductionNote or LeaderUserMapping or AuditResult or AuditResultFile or AuditResultItem or AuditResultStatus or AuditResultPrediction or AuditResultDuplicate))
        {
            var property = entry.Property("EmpresaId");
            if (entry.State == EntityState.Added && (int)property.CurrentValue! == 0)
            {
                if (CurrentEmpresaId <= 0) throw new InvalidOperationException("No se pueden guardar datos sin una empresa activa.");
                property.CurrentValue = CurrentEmpresaId;
            }
            else if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted && (int)property.CurrentValue! != CurrentEmpresaId)
                throw new InvalidOperationException("No se pueden modificar datos de otra empresa.");
        }
    }
}
