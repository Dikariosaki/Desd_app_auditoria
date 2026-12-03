using Microsoft.EntityFrameworkCore;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class ProductionDbContext(DbContextOptions<ProductionDbContext> options) : DbContext(options)
{
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<ManagerUser> ManagerUsers => Set<ManagerUser>();
    public DbSet<ProductionEntry> Entries => Set<ProductionEntry>();
    public DbSet<ProductionNote> Notes => Set<ProductionNote>();
    public DbSet<ProductionImport> Imports => Set<ProductionImport>();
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
            entity.Property(user => user.IsActive).HasColumnName("is_active");
            entity.Property(user => user.CreatedAt).HasColumnName("created_at");
            entity.Property(user => user.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<ManagerUser>(entity =>
        {
            entity.ToTable("encargado_users", "dbo");
            entity.HasKey(link => new { link.ManagerId, link.UserId });
            entity.Property(link => link.ManagerId).HasColumnName("encargado_id");
            entity.Property(link => link.UserId).HasColumnName("user_id");
        });

        modelBuilder.Entity<ProductionImport>(entity =>
        {
            entity.ToTable("production_import", "dbo");
            entity.HasKey(import => import.Id);
            entity.Property(import => import.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(import => import.Kind).HasColumnName("kind").HasMaxLength(32).IsRequired();
            entity.Property(import => import.FileName).HasColumnName("file_name").HasMaxLength(260).IsRequired();
            entity.Property(import => import.ImportedAt).HasColumnName("imported_at");
            entity.Property(import => import.ImportedByUserId).HasColumnName("imported_by_user_id");
            entity.Property(import => import.AcceptedRows).HasColumnName("accepted_rows");
            entity.Property(import => import.RejectedRows).HasColumnName("rejected_rows");
        });

        modelBuilder.Entity<ProductionEntry>(entity =>
        {
            entity.ToTable("production_record", "dbo");
            entity.HasKey(record => record.Id);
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
            entity.Property(record => record.WorkStartedAt).HasColumnName("work_started_at");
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

        modelBuilder.Entity<ProductionNote>(entity =>
        {
            entity.ToTable("production_note", "dbo");
            entity.HasKey(note => note.Id);
            entity.Property(note => note.Id).HasColumnName("id").ValueGeneratedOnAdd();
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
            entity.HasKey(mapping => mapping.LeaderKey);
            entity.Property(mapping => mapping.LeaderKey).HasColumnName("leader_key").HasMaxLength(250);
            entity.Property(mapping => mapping.LeaderName).HasColumnName("leader_name").HasMaxLength(250).IsRequired();
            entity.Property(mapping => mapping.UserId).HasColumnName("user_id");
            entity.HasOne<AppUser>().WithMany().HasForeignKey(mapping => mapping.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
