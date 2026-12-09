using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class EfProductionRepository(ProductionDbContext db) : IProductionRepository
{
    private const string InventoryFilesCte = """
        WITH Filtered AS
        (
            SELECT p.empresa_id, p.id, p.processing_box, p.assigned_user_id, p.assigned_at,
                   p.reception_date, e.ResultId AS result_id, e.[Status] AS EvidenceStatus, e.RecordedAt AS recorded_at
            FROM dbo.production_record p
            LEFT JOIN dbo.production_load_evidence e ON e.EmpresaId = p.empresa_id AND e.RecordId = p.id
            WHERE p.empresa_id = @empresaId
              AND ((@allUsers = 1 AND (@selectedUserId IS NULL OR p.assigned_user_id = @selectedUserId))
                   OR (@allUsers = 0 AND p.assigned_user_id IS NOT NULL
                       AND p.assigned_user_id IN (SELECT TRY_CONVERT(int, [value]) FROM OPENJSON(@visibleUserIds)))
                   OR (@includeUnassigned = 1 AND @selectedUserId IS NULL AND p.assigned_user_id IS NULL))
              AND (@selectedUserId IS NULL OR p.assigned_user_id = @selectedUserId)
              AND (@query IS NULL OR CHARINDEX(@query, p.id) > 0 OR CHARINDEX(@query, p.processing_box) > 0
                   OR CHARINDEX(@query, p.pys_box) > 0 OR CHARINDEX(@query, p.series_or_subseries) > 0
                   OR CHARINDEX(@query, p.storage_unit) > 0 OR CHARINDEX(@query, p.record_type) > 0
                   OR CHARINDEX(@query, p.record_number) > 0 OR CHARINDEX(@query, p.observations) > 0
                   OR CHARINDEX(@query, p.additional) > 0 OR CHARINDEX(@query, p.leader_name) > 0)
              AND (@fromDate IS NULL OR p.reception_date >= @fromDate)
              AND (@toDate IS NULL OR p.reception_date < @toDate)
        ), Matched AS
        (
            SELECT entry.*,
                   COALESCE(NULLIF(TRIM(entry.processing_box), N''), N'Sin caja') AS ProcessingBoxKey,
                   auditFile.FileId, auditFile.FileName, auditFile.Pages, auditFile.AuditStatus,
                   COALESCE(predictions.PredictedPages, 0) AS PredictedPages,
                   CASE WHEN auditFile.FileId IS NULL OR auditFile.Pages <= 0
                              OR COALESCE(predictions.PredictedPages, 0) < auditFile.Pages THEN CAST(1 AS bit)
                        ELSE CAST(0 AS bit) END AS PendingReview,
                   CASE WHEN auditFile.FileId IS NULL THEN CAST(NULL AS int)
                        WHEN auditFile.Pages - COALESCE(predictions.PredictedPages, 0) > 0
                            THEN CONVERT(int, auditFile.Pages - COALESCE(predictions.PredictedPages, 0))
                        ELSE 0 END AS PendingPages
            FROM Filtered entry
            OUTER APPLY
            (
                SELECT TOP (1) f.id AS FileId, f.filename AS FileName, f.pages AS Pages, latest.[status] AS AuditStatus
                FROM dbo.result_file f
                CROSS APPLY (VALUES (TRIM(REPLACE(f.filename, N'\', N'/')))) AS path(Value)
                CROSS APPLY (VALUES (RIGHT(path.Value, CHARINDEX(N'/', REVERSE(path.Value) + N'/') - 1))) AS leaf(Value)
                CROSS APPLY (VALUES (CHARINDEX(N'.', REVERSE(leaf.Value)))) AS extension(Position)
                CROSS APPLY (VALUES (CASE WHEN extension.Position > 1 AND extension.Position < LEN(leaf.Value)
                    THEN LEFT(leaf.Value, LEN(leaf.Value) - extension.Position) ELSE leaf.Value END)) AS baseName(Value)
                CROSS APPLY (VALUES (PATINDEX(N'%[_][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][_][0-9][0-9][0-9][0-9][0-9][0-9]%',
                    COALESCE(baseName.Value, N'') COLLATE Latin1_General_100_BIN2))) AS suffix(Position)
                CROSS APPLY (VALUES (CASE WHEN suffix.Position > 0 THEN LEFT(baseName.Value, suffix.Position - 1)
                    ELSE baseName.Value END)) AS fileKey(Value)
                OUTER APPLY
                (
                    SELECT TOP (1) s.[status]
                    FROM dbo.result_status s
                    WHERE s.empresa_id = f.empresa_id AND s.result_id = f.result_id
                    ORDER BY s.last_updated DESC, s.id DESC
                ) latest
                WHERE f.empresa_id = entry.empresa_id AND f.result_id = entry.result_id
                  AND fileKey.Value COLLATE Latin1_General_100_BIN2 = entry.id COLLATE Latin1_General_100_BIN2
                ORDER BY f.id DESC
            ) auditFile
            OUTER APPLY
            (
                SELECT CONVERT(int, COUNT(DISTINCT prediction.pagina)) AS PredictedPages
                FROM dbo.result_prediction prediction
                WHERE prediction.empresa_id = entry.empresa_id AND prediction.result_file_id = auditFile.FileId
                  AND prediction.pagina BETWEEN 1 AND auditFile.Pages
            ) predictions
        )
        """;

    private static string NormalizeRole(string role) => role.Trim().ToLowerInvariant() switch
    {
        "encargado" or "manager" => "admin",
        "admin" => "admin",
        "operator" or "user" => "user",
        _ => role
    };

    private static bool IsAdministratorRole(string role) => NormalizeRole(role) == "admin";

    public Task<AppUser?> FindUserByUsernameAsync(string username, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(user => user.Username == username, cancellationToken);

    public Task<AppUser?> FindUserByIdAsync(int id, CancellationToken cancellationToken) =>
        db.Users.SingleOrDefaultAsync(user => user.Id == id, cancellationToken);

    public Task<AppUser?> FindGlobalUserByIdAsync(int id, CancellationToken cancellationToken) =>
        db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(user => user.Id == id, cancellationToken);

    public Task<bool> HasAnyUsersAsync(CancellationToken cancellationToken) =>
        db.Users.IgnoreQueryFilters().AnyAsync(cancellationToken);

    public async Task<IReadOnlyList<EmpresaAccess>> GetEmpresasForUserAsync(int userId, bool isSuperAdmin, CancellationToken cancellationToken)
    {
        var companies = isSuperAdmin
            ? await db.Empresas.AsNoTracking().Where(company => company.IsActive).OrderBy(company => company.Nombre).ToListAsync(cancellationToken)
            : await (from membership in db.EmpresaUsuarios.AsNoTracking()
                     join company in db.Empresas.AsNoTracking() on membership.EmpresaId equals company.Id
                     where membership.UserId == userId && membership.IsActive && company.IsActive
                     orderby company.Nombre
                     select company).ToListAsync(cancellationToken);
        var roles = isSuperAdmin ? new Dictionary<int, string>() : await db.EmpresaUsuarios.AsNoTracking()
            .Where(membership => membership.UserId == userId && membership.IsActive)
            .ToDictionaryAsync(membership => membership.EmpresaId, membership => membership.Role, cancellationToken);
        return companies.Select(company => new EmpresaAccess(company, isSuperAdmin ? "admin" : NormalizeRole(roles[company.Id]))).ToArray();
    }

    public async Task<EmpresaAccess?> GetEmpresaAccessAsync(int userId, int empresaId, bool isSuperAdmin, CancellationToken cancellationToken)
    {
        var company = await db.Empresas.AsNoTracking().SingleOrDefaultAsync(item => item.Id == empresaId && item.IsActive, cancellationToken);
        if (company is null) return null;
        if (isSuperAdmin) return new EmpresaAccess(company, "admin");
        var membership = await db.EmpresaUsuarios.AsNoTracking().SingleOrDefaultAsync(item =>
            item.EmpresaId == empresaId && item.UserId == userId && item.IsActive, cancellationToken);
        return membership is null ? null : new EmpresaAccess(company, NormalizeRole(membership.Role));
    }

    public async Task<IReadOnlyList<Empresa>> GetEmpresasAsync(CancellationToken cancellationToken) =>
        await db.Empresas.AsNoTracking().OrderBy(company => company.Nombre).ToListAsync(cancellationToken);

    public async Task<Empresa> CreateEmpresaAsync(Empresa empresa, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Empresas.Add(empresa);
        await db.SaveChangesAsync(cancellationToken);
        empresa.Codigo = $"EMP-{empresa.Id:D6}";
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return empresa;
    }

    public async Task SaveEmpresaAsync(Empresa empresa, CancellationToken cancellationToken)
    {
        var existing = await db.Empresas.SingleOrDefaultAsync(item => item.Id == empresa.Id, cancellationToken)
            ?? throw new InvalidOperationException("La empresa no existe.");
        existing.Nombre = empresa.Nombre;
        existing.NombreProducto = empresa.NombreProducto;
        existing.Descripcion = empresa.Descripcion;
        existing.NivelConfianza = empresa.NivelConfianza;
        existing.IsActive = empresa.IsActive;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<Empresa?> UpdateEmpresaAsync(int id, Empresa empresa, CancellationToken cancellationToken)
    {
        var company = await db.Empresas.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (company is null) return null;

        company.Nombre = empresa.Nombre;
        company.NombreProducto = empresa.NombreProducto;
        company.Descripcion = empresa.Descripcion;
        company.NivelConfianza = empresa.NivelConfianza;
        company.IsActive = empresa.IsActive;
        await db.SaveChangesAsync(cancellationToken);
        return company;
    }

    public async Task<IReadOnlyList<AppUser>> GetUsersAsync(CancellationToken cancellationToken)
    {
        var users = await (from membership in db.EmpresaUsuarios.AsNoTracking()
                           join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
                           where membership.EmpresaId == db.CurrentEmpresaId
                           orderby user.Username
                           select new { User = user, membership.Role, membership.IsActive }).ToListAsync(cancellationToken);
        return users.Select(item =>
        {
            var copy = new AppUser { Id = item.User.Id, Username = item.User.Username, PasswordHash = item.User.PasswordHash,
                Role = NormalizeRole(item.Role), IsAdmin = IsAdministratorRole(item.Role), IsActive = item.User.IsActive && item.IsActive,
                IsSuperAdmin = item.User.IsSuperAdmin, CreatedAt = item.User.CreatedAt, UpdatedAt = item.User.UpdatedAt };
            return copy;
        }).ToArray();
    }

    public async Task<IReadOnlyList<AppUser>> GetUsersForEmpresaAsync(int empresaId, CancellationToken cancellationToken)
    {
        var users = await (from membership in db.EmpresaUsuarios.IgnoreQueryFilters().AsNoTracking()
                           join user in db.Users.IgnoreQueryFilters().AsNoTracking() on membership.UserId equals user.Id
                           where membership.EmpresaId == empresaId
                           orderby user.Username
                           select new { User = user, membership.Role, membership.IsActive }).ToListAsync(cancellationToken);
        return users.Select(item => new AppUser
        {
            Id = item.User.Id,
            Username = item.User.Username,
            PasswordHash = item.User.PasswordHash,
            Role = NormalizeRole(item.Role),
            IsAdmin = IsAdministratorRole(item.Role),
            IsActive = item.User.IsActive && item.IsActive,
            IsSuperAdmin = item.User.IsSuperAdmin,
            CreatedAt = item.User.CreatedAt,
            UpdatedAt = item.User.UpdatedAt
        }).ToArray();
    }

    public async Task<IReadOnlyList<ProjectUserRow>> GetProjectUsersAsync(CancellationToken cancellationToken)
    {
        // The legacy user and project membership role columns can have different SQL collations.
        var rows = await (from user in db.Users.IgnoreQueryFilters().AsNoTracking()
                          join membership in db.EmpresaUsuarios.IgnoreQueryFilters().AsNoTracking()
                              on user.Id equals membership.UserId into memberships
                          from membership in memberships.DefaultIfEmpty()
                          orderby user.Username, membership.EmpresaId
                          select new
                          {
                              user.Id, user.Username, user.Role, user.IsActive, user.IsSuperAdmin,
                              EmpresaId = (int?)membership.EmpresaId,
                              MembershipRole = (string?)membership.Role,
                              MembershipActive = (bool?)membership.IsActive
                          }).ToListAsync(cancellationToken);
        return rows.Select(row =>
        {
            var role = row.MembershipRole ?? row.Role;
            var normalizedRole = NormalizeRole(role);
            return new ProjectUserRow(row.Id, row.Username, normalizedRole, IsAdministratorRole(role) || row.IsSuperAdmin,
                row.IsActive && (row.MembershipActive ?? true), row.IsSuperAdmin, row.EmpresaId);
        }).ToArray();
    }

    public async Task<IReadOnlySet<int>> GetManagedUserIdsAsync(int managerId, CancellationToken cancellationToken) =>
        (await db.ManagerUsers.AsNoTracking().Where(link => link.ManagerId == managerId)
            .Select(link => link.UserId).ToListAsync(cancellationToken)).ToHashSet();

    public async Task SaveManagerUserLinkAsync(int managerId, int userId, bool add, CancellationToken cancellationToken)
    {
        var link = await db.ManagerUsers.SingleOrDefaultAsync(item => item.ManagerId == managerId && item.UserId == userId, cancellationToken);
        if (add && link is null) db.ManagerUsers.Add(new ManagerUser { ManagerId = managerId, UserId = userId });
        else if (!add && link is not null) db.ManagerUsers.Remove(link);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveUserAsync(AppUser user, CancellationToken cancellationToken)
    {
        var empresaId = db.CurrentEmpresaId;
        if (empresaId <= 0) throw new InvalidOperationException("Se requiere una empresa activa para administrar usuarios.");
        if (user.Id == 0)
        {
            user.IsActive = true;
            user.CreatedAt = DateTime.UtcNow;
            user.UpdatedAt = user.CreatedAt;
            db.Users.Add(user);
            await db.SaveChangesAsync(cancellationToken);
            db.EmpresaUsuarios.Add(new EmpresaUsuario { EmpresaId = empresaId, UserId = user.Id, Role = user.Role, IsActive = user.IsActive });
        }
        else
        {
            var membership = await db.EmpresaUsuarios.SingleOrDefaultAsync(item => item.EmpresaId == empresaId && item.UserId == user.Id, cancellationToken)
                ?? throw new InvalidOperationException("El usuario no pertenece a la empresa activa.");
            var existing = await db.Users.SingleOrDefaultAsync(item => item.Id == user.Id, cancellationToken)
                ?? throw new InvalidOperationException("La cuenta no existe.");
            existing.Username = user.Username;
            existing.PasswordHash = user.PasswordHash;
            membership.Role = user.Role;
            membership.IsActive = user.IsActive;
            user.UpdatedAt = existing.UpdatedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveUserForEmpresaAsync(AppUser user, int empresaId, CancellationToken cancellationToken)
    {
        var companyIsActive = await db.Empresas.IgnoreQueryFilters()
            .Where(company => company.Id == empresaId)
            .Select(company => (bool?)company.IsActive)
            .SingleOrDefaultAsync(cancellationToken);
        if (companyIsActive is null || user.Id == 0 && !companyIsActive.Value)
            throw new InvalidOperationException("La empresa no existe o está inactiva.");

        var membership = await db.EmpresaUsuarios.IgnoreQueryFilters()
            .SingleOrDefaultAsync(item => item.EmpresaId == empresaId && item.UserId == user.Id, cancellationToken);
        if (user.Id == 0)
        {
            user.IsActive = true;
            user.IsSuperAdmin = false;
            user.CreatedAt = DateTime.UtcNow;
            user.UpdatedAt = user.CreatedAt;
            db.Users.Add(user);
            await db.SaveChangesAsync(cancellationToken);
            membership = new EmpresaUsuario { EmpresaId = empresaId, UserId = user.Id };
            db.EmpresaUsuarios.Add(membership);
        }
        else
        {
            var existing = await db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(item => item.Id == user.Id, cancellationToken)
                ?? throw new InvalidOperationException("La cuenta no existe.");
            if (existing.IsSuperAdmin) throw new InvalidOperationException("No se puede administrar al administrador global como usuario de un tenant.");
            if (membership is null) throw new InvalidOperationException("El usuario no pertenece a la empresa seleccionada.");
            existing.Username = user.Username;
            existing.PasswordHash = user.PasswordHash;
            existing.UpdatedAt = DateTime.UtcNow;
            membership.Role = user.Role;
            membership.IsActive = user.IsActive;
            user.UpdatedAt = existing.UpdatedAt;
        }
        membership.Role = user.Role;
        membership.IsActive = user.IsActive;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveBootstrapAdminAsync(AppUser user, CancellationToken cancellationToken)
    {
        var existing = await db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(item => item.Username == user.Username, cancellationToken);
        if (existing is not null)
        {
            existing.PasswordHash = user.PasswordHash;
            existing.Role = "admin";
            existing.IsAdmin = false;
            existing.IsSuperAdmin = true;
            existing.IsActive = true;
            existing.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        user.IsAdmin = false;
        user.IsSuperAdmin = true;
        user.CreatedAt = DateTime.UtcNow;
        user.UpdatedAt = user.CreatedAt;
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlySet<string>> FindExistingEntryIdsAsync(IEnumerable<string> ids, CancellationToken cancellationToken)
    {
        var candidates = ids.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in candidates.Chunk(1_500))
            result.UnionWith(await db.Entries.AsNoTracking().Where(entry => chunk.Contains(entry.Id))
                .Select(entry => entry.Id).ToListAsync(cancellationToken));
        return result;
    }

    public async Task<IReadOnlyList<ProductionEntry>> FindEntriesAsync(IEnumerable<string> ids, CancellationToken cancellationToken)
    {
        var candidates = ids.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var result = new List<ProductionEntry>();
        foreach (var chunk in candidates.Chunk(1_500))
            result.AddRange(await db.Entries.AsNoTracking().Where(entry => chunk.Contains(entry.Id)).ToListAsync(cancellationToken));
        return result;
    }

    public Task<ProductionEntry?> FindEntryAsync(string id, CancellationToken cancellationToken) =>
        db.Entries.AsNoTracking().Include(entry => entry.Evidence).SingleOrDefaultAsync(entry => entry.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ProductionEntry>> SearchEntriesAsync(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, int take,
        CancellationToken cancellationToken)
    {
        return await FilterEntries(query, selectedUserId, visibleUserIds, allUsers, includeUnassigned, fromUtc, toUtc)
            .Include(entry => entry.Evidence).OrderBy(entry => entry.Id).Take(take).ToListAsync(cancellationToken);
    }

    public async Task<(IReadOnlyList<ProductionInventoryBoxAggregate> Items, int Total)> GetInventoryBoxesAsync(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, string assignmentState,
        string reviewState, int page, int pageSize,
        CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return ([], 0);
        var sql = InventoryFilesCte + """
            SELECT ProcessingBoxKey AS ProcessingBox, CONVERT(int, COUNT(*)) AS FileCount,
                   SUM(CASE WHEN assigned_user_id IS NULL THEN 1 ELSE 0 END) AS UnassignedFiles,
                   SUM(CASE WHEN PendingReview = 1 THEN 1 ELSE 0 END) AS PendingFiles,
                   SUM(CASE WHEN PendingPages IS NULL THEN 0 ELSE PendingPages END) AS PendingPages,
                   SUM(CASE WHEN FileId IS NULL THEN 1 ELSE 0 END) AS UnknownPageFiles,
                   CONVERT(int, COUNT(*) OVER()) AS TotalCount
            FROM Matched
            WHERE (@assignmentState = N'all' OR (@assignmentState = N'unassigned' AND assigned_user_id IS NULL)
                   OR (@assignmentState = N'assigned' AND assigned_user_id IS NOT NULL))
              AND (@reviewState = N'all' OR (@reviewState = N'pending' AND PendingReview = 1)
                   OR (@reviewState = N'reviewed' AND PendingReview = 0))
            GROUP BY ProcessingBoxKey
            ORDER BY ProcessingBoxKey
            OFFSET @pageOffset ROWS FETCH NEXT @pageSize ROWS ONLY
            """;
        var rows = await db.Database.SqlQueryRaw<ProductionInventoryBoxAggregate>(sql,
            InventoryParameters(query, selectedUserId, visibleUserIds, allUsers, includeUnassigned, fromUtc, toUtc,
                assignmentState, reviewState, page, pageSize)).ToListAsync(cancellationToken);
        return (rows, rows.FirstOrDefault()?.TotalCount ?? 0);
    }

    public async Task<(IReadOnlyList<ProductionInventoryFileQueryRow> Items, int Total)> GetInventoryFilesForBoxAsync(
        string processingBox, string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds,
        bool allUsers, bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        string assignmentState, string reviewState,
        int page, int pageSize, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return ([], 0);
        var sql = InventoryFilesCte + """
            SELECT id AS Id, FileName, Pages AS TotalPages, AuditStatus, assigned_user_id AS AssignedUserId,
                   CASE
                       WHEN EvidenceStatus = 'COMPLETED' AND assigned_user_id IS NOT NULL AND assigned_at IS NULL THEN N'Cargada · antigüedad sin determinar'
                       WHEN EvidenceStatus = 'COMPLETED' AND recorded_at < assigned_at THEN N'Ya estaba cargada'
                       WHEN EvidenceStatus = 'COMPLETED' THEN N'Cargada'
                       WHEN EvidenceStatus = 'FAILED' THEN N'Intento fallido'
                       WHEN EvidenceStatus IN ('UPLOADING', 'PENDING', 'RUNNING') THEN N'Carga en curso'
                       WHEN EvidenceStatus IS NULL THEN N'Pendiente'
                       ELSE N'Intento sin estado confirmado'
                   END AS Status,
                   PendingPages, PendingReview, CONVERT(int, COUNT(*) OVER()) AS TotalCount
            FROM Matched
            WHERE ProcessingBoxKey = @processingBox
              AND (@assignmentState = N'all' OR (@assignmentState = N'unassigned' AND assigned_user_id IS NULL)
                   OR (@assignmentState = N'assigned' AND assigned_user_id IS NOT NULL))
              AND (@reviewState = N'all' OR (@reviewState = N'pending' AND PendingReview = 1)
                   OR (@reviewState = N'reviewed' AND PendingReview = 0))
            ORDER BY id
            OFFSET @pageOffset ROWS FETCH NEXT @pageSize ROWS ONLY
            """;
        var parameters = InventoryParameters(query, selectedUserId, visibleUserIds, allUsers, includeUnassigned,
            fromUtc, toUtc, assignmentState, reviewState, page, pageSize).Append(
            new SqlParameter("@processingBox", SqlDbType.NVarChar, 4000) { Value = processingBox.Trim() }).ToArray();
        var rows = await db.Database.SqlQueryRaw<ProductionInventoryFileQueryRow>(sql, parameters).ToListAsync(cancellationToken);
        return (rows, rows.FirstOrDefault()?.TotalCount ?? 0);
    }

    private SqlParameter[] InventoryParameters(string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds,
        bool allUsers, bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        string assignmentState, string reviewState, int page, int pageSize) =>
    [
        new("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
        new("@query", SqlDbType.NVarChar, 4000) { Value = string.IsNullOrWhiteSpace(query) ? DBNull.Value : query.Trim() },
        new("@selectedUserId", SqlDbType.Int) { Value = selectedUserId is null ? DBNull.Value : selectedUserId.Value },
        new("@visibleUserIds", SqlDbType.NVarChar, -1) { Value = JsonSerializer.Serialize(visibleUserIds) },
        new("@allUsers", SqlDbType.Bit) { Value = allUsers },
        new("@includeUnassigned", SqlDbType.Bit) { Value = includeUnassigned },
        new("@fromDate", SqlDbType.DateTime2) { Value = fromUtc is null ? DBNull.Value : DateOnly.FromDateTime(fromUtc.Value.UtcDateTime).ToDateTime(TimeOnly.MinValue) },
        new("@toDate", SqlDbType.DateTime2) { Value = toUtc is null ? DBNull.Value : DateOnly.FromDateTime(toUtc.Value.UtcDateTime).ToDateTime(TimeOnly.MinValue) },
        new("@assignmentState", SqlDbType.NVarChar, 16) { Value = assignmentState },
        new("@reviewState", SqlDbType.NVarChar, 16) { Value = reviewState },
        new("@pageOffset", SqlDbType.Int) { Value = (page - 1) * pageSize },
        new("@pageSize", SqlDbType.Int) { Value = pageSize }
    ];

    private IQueryable<ProductionEntry> FilterEntries(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc)
    {
        var entries = db.Entries.AsNoTracking().AsQueryable();
        if (allUsers)
        {
            if (selectedUserId is int selected) entries = entries.Where(entry => entry.AssignedUserId == selected);
        }
        else
        {
            entries = entries.Where(entry => entry.AssignedUserId != null && visibleUserIds.Contains(entry.AssignedUserId.Value));
            if (selectedUserId is int selected) entries = entries.Where(entry => entry.AssignedUserId == selected);
        }
        if (includeUnassigned && selectedUserId is null) entries = entries.Union(db.Entries.AsNoTracking().Where(entry => entry.AssignedUserId == null));
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            entries = entries.Where(entry => entry.Id.Contains(term) || entry.PysBox.Contains(term) || entry.ProcessingBox.Contains(term)
                || entry.SeriesOrSubseries.Contains(term) || entry.StorageUnit.Contains(term) || entry.Type.Contains(term)
                || entry.Number.Contains(term) || entry.Observations.Contains(term) || entry.Additional.Contains(term)
                || entry.LeaderName.Contains(term));
        }
        if (fromUtc is not null) entries = entries.Where(entry => entry.ReceptionDate != null && entry.ReceptionDate >= DateOnly.FromDateTime(fromUtc.Value.UtcDateTime));
        if (toUtc is not null) entries = entries.Where(entry => entry.ReceptionDate != null && entry.ReceptionDate < DateOnly.FromDateTime(toUtc.Value.UtcDateTime));
        return entries;
    }

    public async Task<IReadOnlyList<ProductionInventoryAuditFile>> GetInventoryAuditFilesAsync(
        int[] resultIds, CancellationToken cancellationToken)
    {
        if (resultIds.Length == 0 || db.CurrentEmpresaId <= 0) return [];
        return await db.Database.SqlQuery<ProductionInventoryAuditFile>($"""
            SELECT f.result_id AS ResultId, f.id AS FileId, f.filename AS FileName, f.pages AS Pages,
                   status.[status] AS Status
            FROM dbo.result_file f
            OUTER APPLY (
                SELECT TOP (1) s.[status]
                FROM dbo.result_status s
                WHERE s.empresa_id = f.empresa_id AND s.result_id = f.result_id
                ORDER BY s.last_updated DESC, s.id DESC
            ) status
            WHERE f.empresa_id = {db.CurrentEmpresaId}
              AND f.result_id IN (SELECT CONVERT(int, [value]) FROM OPENJSON({JsonSerializer.Serialize(resultIds)}))
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProductionInventoryPageStatus>> GetInventoryPageStatusesAsync(
        int resultId, int fileId, int pageCount, bool pendingOnly, CancellationToken cancellationToken)
    {
        if (pageCount <= 0 || db.CurrentEmpresaId <= 0) return [];
        var predictedPages = await db.AuditResultPredictions.AsNoTracking()
            .Where(prediction => prediction.ResultId == resultId && prediction.ResultFileId == fileId)
            .Select(prediction => prediction.Page).Distinct().ToListAsync(cancellationToken);
        var predicted = predictedPages.ToHashSet();
        return Enumerable.Range(1, pageCount)
            .Where(page => !pendingOnly || !predicted.Contains(page))
            .Select(page => new ProductionInventoryPageStatus(page,
                predicted.Contains(page) ? "Revisada" : "Pendiente de revisión")).ToArray();
    }

    public async Task<IReadOnlyList<ProductionNote>> GetNotesAsync(
        string id, IReadOnlyCollection<int> visibleUserIds, bool allCreators, CancellationToken cancellationToken)
    {
        var notes = db.Notes.AsNoTracking().Where(note => note.ReferenceId == id);
        if (!allCreators)
        {
            var recordIsVisible = await db.Entries.AsNoTracking().AnyAsync(entry => entry.Id == id
                && entry.AssignedUserId != null && visibleUserIds.Contains(entry.AssignedUserId.Value), cancellationToken);
            if (!recordIsVisible) notes = notes.Where(note => visibleUserIds.Contains(note.CreatedByUserId));
        }
        return await notes.OrderByDescending(note => note.CreatedAt).ToListAsync(cancellationToken);
    }

    public async Task SaveInventoryImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionEntry> entries, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        db.Imports.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var entry in entries) entry.ImportBatchId = batch.Id;
        db.Entries.AddRange(entries);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task SaveNotesImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionNote> notes, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        db.Imports.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var note in notes) note.ImportBatchId = batch.Id;
        db.Notes.AddRange(notes);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task SaveNoteAsync(ProductionNote note, CancellationToken cancellationToken)
    {
        db.Notes.Add(note);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProductionNote>> GetNotesForImportAsync(int importId, CancellationToken cancellationToken) =>
        await db.Notes.AsNoTracking().Where(note => note.ImportBatchId == importId).OrderBy(note => note.Id).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<LeaderUserMapping>> GetLeaderMappingsAsync(CancellationToken cancellationToken) =>
        await db.LeaderMappings.AsNoTracking().OrderBy(mapping => mapping.LeaderName).ToListAsync(cancellationToken);

    public async Task SaveLeaderMappingAsync(LeaderUserMapping mapping, CancellationToken cancellationToken)
    {
        var existing = await db.LeaderMappings.SingleOrDefaultAsync(item => item.LeaderKey == mapping.LeaderKey, cancellationToken);
        if (existing is null) db.LeaderMappings.Add(mapping);
        else { existing.LeaderName = mapping.LeaderName; existing.UserId = mapping.UserId; }
        var matchingRecords = await db.Entries.Where(entry => entry.LeaderName.Trim().ToUpper() == mapping.LeaderKey
            && entry.WorkStartedAt == null && entry.WorkCompletedAt == null).ToListAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        foreach (var record in matchingRecords.Where(record => record.AssignedUserId != mapping.UserId))
        {
            record.AssignedUserId = mapping.UserId;
            record.AssignedAt = now;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<ProductionAssignmentPage> GetAssignmentsAsync(ProductionAssignmentQuery query, CancellationToken cancellationToken)
    {
        var entries = db.Entries.AsNoTracking();
        if (query.IdFrom is long from && query.IdTo is long to)
        {
            entries = db.Entries.FromSqlInterpolated($"""
                SELECT * FROM dbo.production_record
                WHERE [id] <> ''
                  AND [id] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9]%'
                  AND TRY_CONVERT(bigint, [id]) BETWEEN {from} AND {to}
                """).AsNoTracking();
        }
        if (!string.IsNullOrWhiteSpace(query.Query))
        {
            var term = query.Query.Trim().ToUpper();
            entries = entries.Where(entry => entry.Id.ToUpper().Contains(term) || entry.ProcessingBox.ToUpper().Contains(term) || entry.LeaderName.ToUpper().Contains(term));
        }
        if (query.AssignmentState == "assigned") entries = entries.Where(entry => entry.AssignedUserId != null);
        else if (query.AssignmentState == "unassigned") entries = entries.Where(entry => entry.AssignedUserId == null);
        if (query.AssignedUserId is int assignedUserId) entries = entries.Where(entry => entry.AssignedUserId == assignedUserId);
        if (query.EligibleFor is int eligibleFor)
            entries = entries.Where(entry => entry.WorkStartedAt == null && entry.WorkCompletedAt == null
                && (entry.AssignedUserId == null || entry.AssignedUserId != eligibleFor));

        var total = await entries.CountAsync(cancellationToken);
        var records = await entries.Include(entry => entry.Evidence).OrderBy(entry => entry.ImportedAt).ThenBy(entry => entry.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        var ids = records.Where(entry => entry.AssignedUserId != null).Select(entry => entry.AssignedUserId!.Value).Distinct().ToArray();
        var names = ids.Length == 0 ? new Dictionary<int, string>() : await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive && ids.Contains(user.Id)
            select new { user.Id, user.Username }).ToDictionaryAsync(item => item.Id, item => item.Username, cancellationToken);
        return new ProductionAssignmentPage(records.Select(entry => new ProductionAssignmentRow(entry.Id, entry.LeaderName,
            entry.AssignedUserId, entry.AssignedUserId is int id ? names.GetValueOrDefault(id) : null,
            entry.Status, entry.ImportedAt, entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null,
            entry.ProcessingBox, entry.AssignedAt, entry.Evidence)).ToArray(),
            query.Page, query.PageSize, total);
    }

    public async Task<AssignmentBatchResult> AssignEntriesAsync(IReadOnlyList<string> ids, int userId, CancellationToken cancellationToken)
    {
        var result = new List<AssignmentOutcome>(ids.Count);
        foreach (var id in ids)
        {
            var entry = await db.Entries.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
            if (entry is null) { result.Add(new(id, "unavailable")); continue; }
            if (entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null) { result.Add(new(id, "locked")); continue; }
            if (entry.AssignedUserId == userId) { result.Add(new(id, "unchanged")); continue; }
            var token = entry.ConcurrencyToken;
            var changed = await db.Entries.Where(row => row.Id == id && row.ConcurrencyToken == token
                    && row.WorkStartedAt == null && row.WorkCompletedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.AssignedUserId, (int?)userId)
                    .SetProperty(row => row.AssignedAt, (DateTimeOffset?)DateTimeOffset.UtcNow), cancellationToken);
            result.Add(new(id, changed == 1 ? "assigned" : "conflict"));
        }
        return new AssignmentBatchResult(result);
    }

    public async Task<LeaderMappingImpact> PreviewLeaderMappingAsync(string leaderKey, CancellationToken cancellationToken)
    {
        var matching = db.Entries.Where(entry => entry.LeaderName.Trim().ToUpper() == leaderKey);
        var eligible = await matching.CountAsync(entry => entry.WorkStartedAt == null && entry.WorkCompletedAt == null, cancellationToken);
        var protectedCount = await matching.CountAsync(entry => entry.WorkStartedAt != null || entry.WorkCompletedAt != null, cancellationToken);
        return new LeaderMappingImpact(eligible, protectedCount);
    }

    public async Task<bool> AssignEntryAsync(string id, int? userId, CancellationToken cancellationToken)
    {
        var entry = await db.Entries.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (entry is null || entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null) return false;
        if (entry.AssignedUserId == userId) return true;
        entry.AssignedAt = userId is null ? null : DateTimeOffset.UtcNow;
        entry.AssignedUserId = userId;
        try { await db.SaveChangesAsync(cancellationToken); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
    }

    public async Task<IReadOnlyList<ProductionEntry>> GetDashboardEntriesAsync(
        IReadOnlyCollection<int> visibleUserIds, bool allUsers, int? selectedUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        var entries = db.Entries.AsNoTracking().Include(entry => entry.Evidence).AsQueryable();
        if (!allUsers)
            entries = entries.Where(entry => entry.AssignedUserId != null && visibleUserIds.Contains(entry.AssignedUserId.Value)
                || entry.Evidence != null && visibleUserIds.Contains(entry.Evidence.UserId));
        if (selectedUserId is int userId)
            entries = entries.Where(entry => entry.AssignedUserId == userId || entry.Evidence != null && entry.Evidence.UserId == userId);
        if (fromUtc is not null) entries = entries.Where(entry => entry.Evidence != null && entry.Evidence.RecordedAt >= fromUtc);
        if (toUtc is not null) entries = entries.Where(entry => entry.Evidence != null && entry.Evidence.RecordedAt < toUtc);
        return await entries.ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DashboardLoadProgress>> GetDashboardLoadProgressAsync(
        int[] resultIds, CancellationToken cancellationToken)
    {
        if (resultIds.Length == 0 || db.CurrentEmpresaId <= 0) return [];

        return await db.Database.SqlQuery<DashboardLoadProgress>($"""
            SELECT r.id AS ResultId, s.total_files_processed AS FilesProcessed,
                   COALESCE(s.total_files, totals.Files) AS TotalFiles, totals.Pages AS TotalPages,
                   CASE WHEN success.AllExpectedItemsProcessed = 1 THEN totals.Pages
                        ELSE progress.PagesProcessed END AS PagesProcessed,
                   CASE WHEN success.AllExpectedItemsProcessed = 1 THEN totals.Pages
                        ELSE progress.PagesSucceeded END AS PagesSucceeded
            FROM dbo.[result] r
            OUTER APPLY (
                SELECT TOP (1) st.[status], st.total_files_processed, st.total_files,
                               st.total_items_expected, st.total_items_processed
                FROM dbo.result_status st
                WHERE st.empresa_id = r.empresa_id AND st.result_id = r.id
                ORDER BY st.last_updated DESC, st.id DESC
            ) s
            CROSS APPLY (
                SELECT COUNT(*) AS Files, COALESCE(SUM(f.pages), 0) AS Pages
                FROM dbo.result_file f
                WHERE f.empresa_id = r.empresa_id AND f.result_id = r.id
            ) totals
            CROSS APPLY (VALUES (
                CASE WHEN s.[status] = 'COMPLETED' AND s.total_items_expected > 0
                          AND s.total_items_processed >= s.total_items_expected THEN 1 ELSE 0 END
            )) success(AllExpectedItemsProcessed)
            CROSS APPLY (
                SELECT COUNT(*) AS PagesProcessed, COALESCE(SUM(HasPrediction), 0) AS PagesSucceeded
                FROM (
                    SELECT FileId, Page, MAX(HasPrediction) AS HasPrediction
                    FROM (
                        SELECT p.result_file_id AS FileId, p.pagina AS Page, 1 AS HasPrediction
                        FROM dbo.result_prediction p
                        JOIN dbo.result_file f ON f.empresa_id = p.empresa_id AND f.id = p.result_file_id
                                              AND f.result_id = r.id
                        WHERE p.empresa_id = r.empresa_id AND p.result_id = r.id
                        UNION ALL
                        SELECT f.id, TRY_CONVERT(int, JSON_VALUE(i.[data], '$.pagina')), 0
                        FROM dbo.result_item i
                        CROSS APPLY (
                            SELECT MIN(candidateFile.id) AS Id
                            FROM dbo.result_file candidateFile
                            WHERE candidateFile.empresa_id = i.empresa_id AND candidateFile.result_id = r.id
                              AND (candidateFile.id = i.result_file_id OR (
                                  i.result_file_id IS NULL AND i.result_id = r.id AND candidateFile.task_id = i.task_id
                                  AND candidateFile.filename = COALESCE(JSON_VALUE(i.[data], '$.nombre_archivo'),
                                                               JSON_VALUE(i.[data], '$.filename'))
                              ))
                            HAVING COUNT(*) = 1
                        ) f
                        WHERE i.empresa_id = r.empresa_id AND (i.result_id IS NULL OR i.result_id = r.id)
                    ) candidates
                    WHERE Page IS NOT NULL
                    GROUP BY FileId, Page
                ) distinct_pages
            ) progress
            WHERE r.empresa_id = {db.CurrentEmpresaId} AND r.deleted_at IS NULL
                AND r.id IN (SELECT CONVERT(int, [value]) FROM OPENJSON({System.Text.Json.JsonSerializer.Serialize(resultIds)}))
            """).ToListAsync(cancellationToken);
    }

    public async Task<AuditResultsDashboard> GetAuditResultsDashboardAsync(
        IReadOnlyCollection<int> visibleUserIds, int? selectedUserId, CancellationToken cancellationToken)
    {
        var results = db.AuditResults.AsNoTracking()
            .Where(result => result.DeletedAt == null && visibleUserIds.Contains(result.UserId));
        if (selectedUserId is int userId) results = results.Where(result => result.UserId == userId);
        var collections = await results.CountAsync(cancellationToken);
        var files = await db.AuditResultFiles.AsNoTracking().CountAsync(file => results.Any(result => result.Id == file.ResultId), cancellationToken);
        var items = await db.AuditResultFiles.AsNoTracking()
            .Where(file => results.Any(result => result.Id == file.ResultId))
            .SumAsync(file => (int?)file.Pages, cancellationToken) ?? 0;
        var latestStatuses = await db.AuditResultStatuses.AsNoTracking()
            .Where(status => results.Any(result => result.Id == status.ResultId))
            .GroupBy(status => status.ResultId)
            .Select(group => group.OrderByDescending(status => status.LastUpdated).ThenByDescending(status => status.Id).First())
            .ToListAsync(cancellationToken);
        var filesProcessed = latestStatuses.Sum(status => status.TotalFilesProcessed ?? 0);
        var itemsProcessed = latestStatuses.Sum(status => status.TotalItemsProcessed);
        var predictedPages = await db.AuditResultPredictions.AsNoTracking()
            .CountAsync(prediction => results.Any(result => result.Id == prediction.ResultId), cancellationToken);
        var duplicates = await db.AuditResultDuplicates.AsNoTracking()
            .CountAsync(duplicate => db.AuditResultItems.Any(item => item.Id == duplicate.ResultItemId
                && item.ResultId != null && results.Any(result => result.Id == item.ResultId)), cancellationToken);
        var failedCollections = latestStatuses.Count(status => status.Status == "FAILED");

        var recent = await results.OrderByDescending(result => result.CreatedAt).ThenByDescending(result => result.Id)
            .Select(result => new RecentAuditResult(
                result.Id,
                result.CollectionId,
                result.UserId,
                db.Users.Where(user => user.Id == result.UserId).Select(user => user.Username).FirstOrDefault() ?? "Usuario no disponible",
                result.CreatedAt,
                db.AuditResultStatuses.Where(status => status.ResultId == result.Id).OrderByDescending(status => status.LastUpdated)
                    .ThenByDescending(status => status.Id).Select(status => status.Status).FirstOrDefault() ?? "SIN ESTADO",
                db.AuditResultFiles.Count(file => file.ResultId == result.Id),
                db.AuditResultFiles.Where(file => file.ResultId == result.Id).Sum(file => (int?)file.Pages) ?? 0,
                db.AuditResultStatuses.Where(status => status.ResultId == result.Id).OrderByDescending(status => status.LastUpdated)
                    .ThenByDescending(status => status.Id).Select(status => status.TotalFilesProcessed).FirstOrDefault() ?? 0,
                db.AuditResultFiles.Where(file => file.ResultId == result.Id).Sum(file => (int?)file.Pages) ?? 0,
                db.AuditResultStatuses.Where(status => status.ResultId == result.Id).OrderByDescending(status => status.LastUpdated)
                    .ThenByDescending(status => status.Id).Select(status => status.TotalItemsProcessed).FirstOrDefault(),
                db.AuditResultPredictions.Count(prediction => prediction.ResultId == result.Id),
                db.AuditResultDuplicates.Count(duplicate => db.AuditResultItems.Any(item => item.Id == duplicate.ResultItemId && item.ResultId == result.Id))))
            .Take(10).ToListAsync(cancellationToken);

        return new AuditResultsDashboard(collections, files, filesProcessed, items, itemsProcessed,
            predictedPages, duplicates, failedCollections, recent);
    }

    public async Task<IReadOnlyList<AuditResultFileRow>?> GetAuditResultFilesAsync(
        int resultId, IReadOnlyCollection<int> visibleUserIds, CancellationToken cancellationToken)
    {
        var resultExists = await db.AuditResults.AsNoTracking().AnyAsync(result => result.Id == resultId
            && result.DeletedAt == null && visibleUserIds.Contains(result.UserId), cancellationToken);
        if (!resultExists) return null;
        var files = await db.AuditResultFiles.AsNoTracking().Where(file => file.ResultId == resultId)
            .OrderBy(file => file.FileName).Select(file => new AuditResultFileRow(
                file.Id, file.FileName, file.Pages, file.SizeBytes,
                db.AuditResultPredictions.Count(prediction => prediction.ResultFileId == file.Id),
                db.AuditResultItems.Count(item => item.ResultFileId == file.Id),
                db.AuditResultDuplicates.Count(duplicate => db.AuditResultItems.Any(item => item.Id == duplicate.ResultItemId && item.ResultFileId == file.Id))))
            .ToListAsync(cancellationToken);
        return files;
    }

    public async Task<IReadOnlyList<AuditResultPageRow>?> GetAuditResultPagesAsync(
        int resultId, int fileId, IReadOnlyCollection<int> visibleUserIds, CancellationToken cancellationToken)
    {
        var fileIsAccessible = await db.AuditResultFiles.AsNoTracking().AnyAsync(file => file.Id == fileId && file.ResultId == resultId
            && db.AuditResults.Any(result => result.Id == file.ResultId && result.DeletedAt == null && visibleUserIds.Contains(result.UserId)), cancellationToken);
        if (!fileIsAccessible) return null;
        return await db.AuditResultPredictions.AsNoTracking().Where(prediction => prediction.ResultFileId == fileId && prediction.ResultId == resultId)
            .OrderBy(prediction => prediction.Page)
            .Select(prediction => new AuditResultPageRow(prediction.Page, prediction.Rotation, prediction.RotationConfidence,
                prediction.Inclination, prediction.InclinationConfidence, prediction.Crop, prediction.CropConfidence,
                prediction.Legibility, prediction.LegibilityConfidence, prediction.Blank, prediction.BlankConfidence,
                prediction.InferenceTime)).ToListAsync(cancellationToken);
    }
}
