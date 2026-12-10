using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class EfProductionRepository(ProductionDbContext db) : IProductionRepository
{
    private const string AuditFileKeySql = """
            CROSS APPLY (VALUES (TRIM(REPLACE(f.filename, N'\', N'/')))) AS path(Value)
            CROSS APPLY (VALUES (RIGHT(path.Value, CHARINDEX(N'/', REVERSE(path.Value) + N'/') - 1))) AS leaf(Value)
            CROSS APPLY (VALUES (CHARINDEX(N'.', REVERSE(leaf.Value)))) AS extension(Position)
            CROSS APPLY (VALUES (CASE WHEN extension.Position > 1 AND extension.Position < LEN(leaf.Value)
                THEN LEFT(leaf.Value, LEN(leaf.Value) - extension.Position) ELSE leaf.Value END)) AS baseName(Value)
            CROSS APPLY (VALUES (PATINDEX(N'%[_][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][_][0-9][0-9][0-9][0-9][0-9][0-9]%',
                COALESCE(baseName.Value, N'') COLLATE Latin1_General_100_BIN2))) AS suffix(Position)
            CROSS APPLY (VALUES (CASE WHEN suffix.Position > 0 THEN LEFT(baseName.Value, suffix.Position - 1)
                ELSE baseName.Value END)) AS fileKey(Value)
        """;

    private static readonly string InventoryFilesCte = $"""
        SELECT RecordId, ResultId, [Status], RecordedAt
        INTO #inventory_evidence
        FROM dbo.production_load_evidence
        WHERE EmpresaId = @empresaId;

        CREATE UNIQUE CLUSTERED INDEX IX_inventory_evidence ON #inventory_evidence (RecordId);

        WITH Filtered AS
        (
            SELECT p.empresa_id, p.id, p.processing_box, p.pys_box, p.assigned_user_id, p.assigned_at,
                   p.reception_date, CASE WHEN @query IS NULL OR CHARINDEX(@query, p.id) > 0
                       OR CHARINDEX(@query, p.processing_box) > 0 OR CHARINDEX(@query, p.pys_box) > 0
                       OR CHARINDEX(@query, p.series_or_subseries) > 0 OR CHARINDEX(@query, p.storage_unit) > 0
                       OR CHARINDEX(@query, p.record_type) > 0 OR CHARINDEX(@query, p.record_number) > 0
                       OR CHARINDEX(@query, p.observations) > 0 OR CHARINDEX(@query, p.additional) > 0
                       OR CHARINDEX(@query, p.leader_name) > 0 THEN 1 ELSE 0 END AS RecordMatches, e.ResultId AS result_id, e.[Status] AS EvidenceStatus, e.RecordedAt AS recorded_at,
                   r.collection_id, r.created_at, p.work_started_at, p.work_completed_at,
                   MAX(CASE WHEN e.[Status] = 'COMPLETED' THEN 0 ELSE 1 END) OVER (
                       PARTITION BY COALESCE(NULLIF(TRIM(p.processing_box), N''), N'Sin caja')) AS BoxPending, r.user_id AS result_user_id,
                   CASE WHEN e.ResultId IS NOT NULL AND r.id IS NOT NULL THEN 1 ELSE 0 END AS HasResult
            FROM dbo.production_record p
            LEFT JOIN #inventory_evidence e ON e.RecordId = p.id
            LEFT JOIN dbo.[result] r ON r.empresa_id = p.empresa_id AND r.id = e.ResultId AND r.deleted_at IS NULL
            WHERE p.empresa_id = @empresaId
              AND ((@allUsers = 1 AND (@selectedUserId IS NULL OR p.assigned_user_id = @selectedUserId))
                   OR (@allUsers = 0 AND p.assigned_user_id IS NOT NULL
                       AND p.assigned_user_id IN (SELECT TRY_CONVERT(int, [value]) FROM OPENJSON(@visibleUserIds)))
                   OR (@includeUnassigned = 1 AND @selectedUserId IS NULL AND p.assigned_user_id IS NULL))
              AND (@selectedUserId IS NULL OR p.assigned_user_id = @selectedUserId)
              AND (@fromDate IS NULL OR p.reception_date >= @fromDate)
              AND (@toDate IS NULL OR p.reception_date < @toDate)
              AND (@processingBox IS NULL OR COALESCE(NULLIF(TRIM(p.processing_box), N''), N'Sin caja') = @processingBox)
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
                {AuditFileKeySql}
                OUTER APPLY
                (
                    SELECT TOP (1) s.[status]
                    FROM dbo.result_status s
                    WHERE s.empresa_id = f.empresa_id AND s.result_id = f.result_id
                    ORDER BY s.last_updated DESC, s.id DESC
                ) latest
                LEFT JOIN dbo.production_file_link link ON link.empresa_id = f.empresa_id AND link.result_file_id = f.id
                WHERE f.empresa_id = entry.empresa_id AND f.result_id = entry.result_id
                  AND (link.production_record_id = entry.id OR (link.result_file_id IS NULL
                       AND TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = entry.id COLLATE Latin1_General_100_CI_AS))
                ORDER BY CASE WHEN link.result_file_id IS NULL THEN 1 ELSE 0 END, f.id DESC
            ) auditFile
            OUTER APPLY
            (
                SELECT CONVERT(int, COUNT(DISTINCT prediction.pagina)) AS PredictedPages
                FROM dbo.result_prediction prediction
                WHERE prediction.empresa_id = entry.empresa_id AND prediction.result_id = entry.result_id
                  AND prediction.result_file_id = auditFile.FileId
                  AND prediction.pagina BETWEEN 1 AND auditFile.Pages
            ) predictions
            WHERE entry.RecordMatches = 1 OR entry.result_id IS NOT NULL
        ), DashboardScope AS
        (
            SELECT * FROM Matched
            WHERE (RecordMatches = 1 OR CHARINDEX(@query, FileName) > 0)
              AND (@boxSearch IS NULL OR CHARINDEX(@boxSearch, ProcessingBoxKey COLLATE Latin1_General_100_CI_AS) > 0
                   OR CHARINDEX(@boxSearch, pys_box COLLATE Latin1_General_100_CI_AS) > 0)
              AND (@collectionId IS NULL OR CHARINDEX(@collectionId, collection_id) > 0)
              AND (@loadStatus IS NULL OR COALESCE(EvidenceStatus, N'NO_LOAD') = @loadStatus
                   OR (@loadStatus = N'NOT_COMPLETED' AND COALESCE(EvidenceStatus, N'NO_LOAD') <> N'COMPLETED'))
              AND (@boxState IS NULL OR (@boxState = N'completed' AND BoxPending = 0)
                   OR (@boxState = N'pending' AND BoxPending = 1))
              AND (@assignmentState = N'all' OR (@assignmentState = N'unassigned' AND assigned_user_id IS NULL)
                   OR (@assignmentState = N'assigned' AND assigned_user_id IS NOT NULL))
              AND (@reviewState = N'all' OR (@reviewState = N'pending' AND PendingReview = 1)
                   OR (@reviewState = N'reviewed' AND PendingReview = 0))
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
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        db.Empresas.Add(empresa);
        await db.SaveChangesAsync(cancellationToken);
        empresa.Codigo = $"EMP-{empresa.Id:D6}";
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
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
        existing.MinDpi = empresa.MinDpi;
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
        company.MinDpi = empresa.MinDpi;
        company.IsActive = empresa.IsActive;
        await db.SaveChangesAsync(cancellationToken);
        return company;
    }

    public Task<Empresa?> FindEmpresaAsync(int id, CancellationToken cancellationToken) =>
        db.Empresas.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

    public async Task<Empresa?> UpdateEmpresaMinDpiAsync(int id, int? minDpi, CancellationToken cancellationToken)
    {
        var company = await db.Empresas.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (company is null) return null;
        company.MinDpi = minDpi;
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

    public async Task<QualityWorkPage> GetQualityWorkAsync(QualityWorkQuery query, int userId, CancellationToken cancellationToken)
    {
        var sql = InventoryFilesCte + """

            SELECT id AS Id, ProcessingBoxKey AS Box, FileName, collection_id AS Collection,
                   Pages, PendingPages, reception_date AS ReceptionDate, review.State
            INTO #quality_work
            FROM DashboardScope
            CROSS APPLY (VALUES (CASE WHEN work_completed_at IS NOT NULL THEN N'completed'
                WHEN work_started_at IS NOT NULL THEN N'in-progress' ELSE N'pending' END)) review(State)
            WHERE (@workState = N'all' OR review.State = @workState)
              AND ((work_completed_at IS NOT NULL
                    AND (@workFromDate IS NULL OR work_completed_at >= @workFromDate)
                    AND (@workToDate IS NULL OR work_completed_at < @workToDate))
                   OR (work_completed_at IS NULL
                    AND (@workFromDate IS NULL OR assigned_at >= @workFromDate)
                    AND (@workToDate IS NULL OR assigned_at < @workToDate)));

            SELECT (SELECT COUNT(*) AS Total, COUNT(DISTINCT NULLIF(Box, N'Sin caja')) AS Boxes,
                   COUNT(CASE WHEN State <> N'completed' THEN 1 END) AS Pending,
                   COUNT(CASE WHEN State = N'completed' THEN 1 END) AS Completed,
                   COALESCE(SUM(CONVERT(bigint, PendingPages)), 0) AS PendingPages,
                   COUNT(CASE WHEN PendingPages IS NULL THEN 1 END) AS UnknownPages,
                   JSON_QUERY(COALESCE((SELECT * FROM #quality_work
                       ORDER BY CASE State WHEN N'in-progress' THEN 0 WHEN N'pending' THEN 1 ELSE 2 END, Box, Id
                       OFFSET @pageOffset ROWS FETCH NEXT @pageSize ROWS ONLY
                       FOR JSON PATH, INCLUDE_NULL_VALUES), N'[]')) AS Items
            FROM #quality_work FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS [Value];

            DROP TABLE #quality_work, #inventory_evidence;
            """;
        var parameters = InventoryParameters(query.Query, userId, [userId], false, false, null, null,
            "assigned", "all", null, null, query.Collection, null, query.Page, query.PageSize);
        var rows = await db.Database.SqlQueryRaw<string>(sql, [..parameters,
            new SqlParameter("@workState", SqlDbType.NVarChar, 16) { Value = query.State },
            new SqlParameter("@workFromDate", SqlDbType.Date) { Value = query.From is DateOnly from ? from.ToDateTime(TimeOnly.MinValue) : DBNull.Value },
            new SqlParameter("@workToDate", SqlDbType.Date) { Value = query.To is DateOnly to ? to.AddDays(1).ToDateTime(TimeOnly.MinValue) : DBNull.Value }]).ToListAsync(cancellationToken);
        var page = JsonSerializer.Deserialize<QualityWorkPage>(string.Concat(rows))
            ?? throw new InvalidOperationException("No fue posible leer la bandeja de calidad.");
        var metrics = await GetQualityWorkMetricsAsync(userId, query.From, query.To, cancellationToken);
        return page with
        {
            AssignedBoxes = metrics.AssignedBoxes, AssignedFiles = metrics.AssignedFiles,
            ProcessedBoxes = metrics.ProcessedBoxes, ProcessedFiles = metrics.ProcessedFiles,
            ProcessedImages = metrics.ProcessedImages
        };
    }

    /// <summary>
    /// "Mi Trabajo" KPIs. Assigned boxes/files are scoped to records assigned to <paramref name="userId"/>
    /// (always within the active empresa); processed images are summed once per file (DISTINCT FileId).
    /// </summary>
    public async Task<QualityWorkMetrics> GetQualityWorkMetricsAsync(int userId, DateOnly? from, DateOnly? to,
        CancellationToken cancellationToken)
    {
        DateTimeOffset? fromUtc = from is DateOnly start ? new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
        DateTimeOffset? toUtc = to is DateOnly end ? new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
        if (!db.Database.IsRelational())
        {
            var records = await GetKpiRecordsAsync(null, null, null, null, false, cancellationToken);
            var own = records.Where(item => item.Record.AssignedUserId == userId || item.Record.WorkCompletedByUserId == userId).ToArray();
            var files = await GetRecordFileLinksAsync(own.Select(item => (item.Record.RecordId, item.ResultId)).ToArray(), cancellationToken);
            return ProductionKpis.BuildQualityWorkMetrics(records.Select(item => item.Record).ToArray(), files, userId, fromUtc, toUtc);
        }
        var metricsSql = $"""
            SELECT p.empresa_id, p.id, p.processing_box, p.assigned_user_id, p.assigned_at, p.work_completed_at,
                   p.work_completed_by_user_id, e.ResultId
            INTO #own_records
            FROM dbo.production_record p
            LEFT JOIN dbo.production_load_evidence e ON e.EmpresaId = p.empresa_id AND e.RecordId = p.id
            WHERE p.empresa_id = @empresaId
              AND (p.assigned_user_id = @userId OR p.work_completed_by_user_id = @userId);

            SELECT DISTINCT ResultId INTO #own_results FROM #own_records WHERE ResultId IS NOT NULL;

            -- La clave de archivo se calcula una sola vez por archivo (no por pareja registro-archivo).
            SELECT f.id AS FileId, f.result_id AS ResultId, TRY_CONVERT(bigint, f.pages) AS Pages,
                   TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS AS FileKey,
                   CASE WHEN EXISTS (SELECT 1 FROM dbo.production_file_link link
                       WHERE link.empresa_id = f.empresa_id AND link.result_file_id = f.id) THEN 1 ELSE 0 END AS HasLink
            INTO #result_files
            FROM dbo.result_file f
            {AuditFileKeySql}
            WHERE f.empresa_id = @empresaId AND f.result_id IN (SELECT ResultId FROM #own_results);

            SELECT record.id AS RecordId, record.assigned_user_id, record.assigned_at, record.work_completed_at,
                   record.work_completed_by_user_id, f.id AS FileId, TRY_CONVERT(bigint, f.pages) AS Pages
            INTO #own_files
            FROM #own_records record
            JOIN dbo.production_file_link link ON link.empresa_id = record.empresa_id AND link.production_record_id = record.id
            JOIN dbo.result_file f ON f.empresa_id = link.empresa_id AND f.id = link.result_file_id
            UNION ALL
            SELECT record.id, record.assigned_user_id, record.assigned_at, record.work_completed_at,
                   record.work_completed_by_user_id, rf.FileId, rf.Pages
            FROM #own_records record
            JOIN #result_files rf ON rf.ResultId = record.ResultId
            WHERE rf.HasLink = 0 AND rf.FileKey = record.id COLLATE Latin1_General_100_CI_AS;

            WITH BoxCompletion AS
            (
                SELECT TRIM(processing_box) AS BoxCode, COUNT(*) AS RecordCount,
                       SUM(CASE WHEN work_completed_at IS NULL THEN 1 ELSE 0 END) AS PendingCount,
                       MAX(work_completed_at) AS CompletedAt
                FROM dbo.production_record
                WHERE empresa_id = @empresaId AND TRIM(processing_box) <> N''
                GROUP BY TRIM(processing_box)
            ), LastBoxActor AS
            (
                SELECT TRIM(processing_box) AS BoxCode, work_completed_by_user_id,
                       ROW_NUMBER() OVER (PARTITION BY TRIM(processing_box)
                           ORDER BY work_completed_at DESC, id DESC) AS Position
                FROM dbo.production_record
                WHERE empresa_id = @empresaId AND work_completed_at IS NOT NULL AND TRIM(processing_box) <> N''
            )
            SELECT
                (SELECT COUNT(DISTINCT NULLIF(TRIM(processing_box), N'')) FROM #own_records
                 WHERE assigned_user_id = @userId AND assigned_at IS NOT NULL AND
                   (@fromDate IS NULL OR assigned_at >= @fromDate) AND (@toDate IS NULL OR assigned_at < @toDate)) AS AssignedBoxes,
                (SELECT COUNT(DISTINCT FileId) FROM #own_files WHERE assigned_user_id = @userId AND assigned_at IS NOT NULL AND
                   (@fromDate IS NULL OR assigned_at >= @fromDate) AND (@toDate IS NULL OR assigned_at < @toDate)) AS AssignedFiles,
                (SELECT COUNT(*) FROM BoxCompletion box
                 JOIN LastBoxActor actor ON actor.BoxCode = box.BoxCode AND actor.Position = 1
                 WHERE box.PendingCount = 0 AND actor.work_completed_by_user_id = @userId
                   AND (@fromDate IS NULL OR box.CompletedAt >= @fromDate) AND (@toDate IS NULL OR box.CompletedAt < @toDate)) AS ProcessedBoxes,
                (SELECT COUNT(DISTINCT FileId) FROM #own_files WHERE work_completed_by_user_id = @userId
                   AND (@fromDate IS NULL OR work_completed_at >= @fromDate) AND (@toDate IS NULL OR work_completed_at < @toDate)) AS ProcessedFiles,
                (SELECT COALESCE(SUM(Pages), 0) FROM (SELECT FileId, MAX(Pages) AS Pages FROM #own_files
                   WHERE work_completed_by_user_id = @userId AND (@fromDate IS NULL OR work_completed_at >= @fromDate)
                     AND (@toDate IS NULL OR work_completed_at < @toDate) GROUP BY FileId) processed) AS ProcessedImages;

            DROP TABLE #own_records, #own_results, #result_files, #own_files;
            """;
        var rows = await db.Database.SqlQueryRaw<QualityWorkMetrics>(metricsSql,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@userId", SqlDbType.Int) { Value = userId },
            new SqlParameter("@fromDate", SqlDbType.Date) { Value = from is DateOnly fromDate ? fromDate.ToDateTime(TimeOnly.MinValue) : DBNull.Value },
            new SqlParameter("@toDate", SqlDbType.Date) { Value = to is DateOnly toDate ? toDate.AddDays(1).ToDateTime(TimeOnly.MinValue) : DBNull.Value })
            .ToListAsync(cancellationToken);
        return rows.Single();
    }

    public async Task<IReadOnlyList<QualityBoxSummary>> GetQualityBoxesAsync(int userId, string? query, string state,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        var records = await db.Entries.AsNoTracking().Include(entry => entry.Evidence)
            .Where(entry => entry.AssignedUserId == userId && entry.ProcessingBox != "")
            .Where(entry => query == null || entry.ProcessingBox.Contains(query) || entry.Id.Contains(query))
            .Where(entry => entry.WorkCompletedAt != null
                ? (fromUtc == null || entry.WorkCompletedAt >= fromUtc) && (toUtc == null || entry.WorkCompletedAt < toUtc)
                : (fromUtc == null || entry.AssignedAt >= fromUtc) && (toUtc == null || entry.AssignedAt < toUtc))
            .OrderBy(entry => entry.ProcessingBox).ThenBy(entry => entry.Id).ToListAsync(cancellationToken);
        if (records.Count == 0) return [];
        // min_dpi and actor names are loaded once for the whole inbox instead of once per record.
        var minDpi = await GetCurrentMinDpiAsync(cancellationToken);
        var validationsById = (await BuildQualityValidationsAsync(records, minDpi, cancellationToken))
            .ToDictionary(validation => validation.RecordId, StringComparer.OrdinalIgnoreCase);
        var groups = records.GroupBy(entry => entry.ProcessingBox.Trim(), StringComparer.OrdinalIgnoreCase);
        var results = new List<QualityBoxSummary>();
        foreach (var group in groups)
        {
            var entries = group.ToArray();
            var validations = entries.Select(entry => validationsById.GetValueOrDefault(entry.Id))
                .OfType<QualityRecordValidation>().ToArray();
            if (validations.Length == 0) continue;
            var fileIds = new HashSet<int>();
            long pages = 0;
            foreach (var file in validations.SelectMany(validation => validation.Files))
                if (fileIds.Add(file.FileId) && file.Pages is int count) pages += count;
            var completed = entries.Count(entry => entry.WorkCompletedAt is not null);
            var started = entries.Count(entry => entry.WorkStartedAt is not null);
            var invalid = validations.Any(validation => validation.HasInvalidFormat);
            var lowDpi = validations.Sum(validation => validation.LowDpiCount);
            var overrides = validations.Sum(validation => validation.ApprovedDpiOverridesCount);
            var boxState = completed == entries.Length ? "completed" : started > 0 ? "in-progress"
                : entries.Any(entry => entry.WorkOpenedAt is not null) ? "open" : "pending";
            if (state != "all" && boxState != state) continue;
            results.Add(new(group.Key, entries.Length, fileIds.Count, pages,
                entries.Max(entry => entry.AssignedAt), boxState,
                entries.Where(entry => entry.WorkOpenedAt is not null).Min(entry => entry.WorkOpenedAt),
                entries.Where(entry => entry.WorkOpenedAt is not null).Max(entry => entry.WorkOpenedAt),
                entries.Where(entry => entry.WorkStartedAt is not null).Min(entry => entry.WorkStartedAt),
                entries.Where(entry => entry.WorkCompletedAt is not null).Max(entry => entry.WorkCompletedAt),
                invalid, lowDpi, overrides, !invalid && validations.All(validation => validation.CanClose),
                entries.Select(entry => entry.Id).ToArray()));
        }
        return results.OrderBy(box => box.State == "completed" ? 2 : box.State == "in-progress" ? 1 : 0)
            .ThenBy(box => box.BoxCode, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<IReadOnlyList<CoordinatorAnalystLoad>> GetCoordinatorAnalystsAsync(int? leaderUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        var records = await GetKpiRecordsAsync(leaderUserId, null, fromUtc, toUtc, true, cancellationToken);
        if (records.Count == 0) return [];
        var files = await GetRecordFileLinksAsync(records.Select(item => (item.Record.RecordId, item.ResultId)).ToArray(),
            cancellationToken);
        var userIds = records.Select(item => item.Record.AssignedUserId!.Value).Distinct().ToArray();
        var usernames = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(user => userIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.Username, cancellationToken);
        return ProductionKpis.BuildAnalystLoads(records.Select(item => item.Record).ToArray(), files, usernames);
    }

    /// <summary>
    /// Records of the active empresa used for KPIs, optionally scoped to the boxes of a leader (same rule as the
    /// coordinator dashboard: production_leader_user.leader_key = production_record.leader_name), an assignee
    /// and an assignment date range.
    /// </summary>
    private async Task<IReadOnlyList<(KpiRecordRow Record, int? ResultId)>> GetKpiRecordsAsync(int? leaderUserId,
        int? assignedUserId, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, bool assignedOnly,
        CancellationToken cancellationToken)
    {
        var entries = db.Entries.AsNoTracking();
        if (leaderUserId is int leader)
        {
            var keys = (await db.LeaderMappings.AsNoTracking().Where(mapping => mapping.UserId == leader)
                    .Select(mapping => mapping.LeaderKey).ToListAsync(cancellationToken))
                .Select(key => key.Trim().ToUpperInvariant()).Distinct().ToArray();
            if (keys.Length == 0) return [];
            entries = entries.Where(entry => keys.Contains(entry.LeaderName.Trim().ToUpper()));
        }
        if (assignedOnly) entries = entries.Where(entry => entry.AssignedUserId != null);
        if (assignedUserId is int assigned) entries = entries.Where(entry => entry.AssignedUserId == assigned);
        if (fromUtc is not null) entries = entries.Where(entry => entry.AssignedAt >= fromUtc);
        if (toUtc is not null) entries = entries.Where(entry => entry.AssignedAt < toUtc);
        var rows = await entries.Select(entry => new
        {
            entry.Id, entry.ProcessingBox, entry.AssignedUserId, entry.AssignedAt, entry.WorkStartedAt,
            entry.WorkCompletedAt, entry.WorkCompletedByUserId,
            ResultId = entry.Evidence == null ? (int?)null : entry.Evidence.ResultId,
            ExternalStatus = entry.Evidence == null ? null : entry.Evidence.Status
        }).ToListAsync(cancellationToken);
        return rows.Select(row => (new KpiRecordRow(row.Id, row.ProcessingBox.Trim(), row.AssignedUserId, row.AssignedAt,
            row.WorkStartedAt, row.WorkCompletedAt, row.WorkCompletedByUserId, row.ExternalStatus), row.ResultId)).ToArray();
    }

    /// <summary>
    /// Files linked to the given records: explicit production_file_link rows win; otherwise the file of the
    /// record's load (result) whose normalized name equals the record ID. Mirrors <see cref="AuditFileKeySql"/>.
    /// </summary>
    private async Task<IReadOnlyList<RecordFileLink>> GetRecordFileLinksAsync(
        IReadOnlyCollection<(string RecordId, int? ResultId)> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0) return [];
        if (!db.Database.IsRelational())
        {
            var resultIds = records.Where(record => record.ResultId is not null).Select(record => record.ResultId!.Value)
                .Distinct().ToArray();
            var files = await db.AuditResultFiles.AsNoTracking().Where(file => resultIds.Contains(file.ResultId))
                .ToListAsync(cancellationToken);
            var filesByResult = files.ToLookup(file => file.ResultId);
            return records.Where(record => record.ResultId is not null)
                .SelectMany(record => filesByResult[record.ResultId!.Value]
                    .Where(file => AuditFileKey(file.FileName).Equals(record.RecordId, StringComparison.OrdinalIgnoreCase))
                    .Select(file => new RecordFileLink(record.RecordId, file.Id, file.Pages)))
                .ToArray();
        }
        var links = new List<RecordFileLink>();
        foreach (var chunk in records.Chunk(2_000))
        {
            var payload = JsonSerializer.Serialize(chunk.Select(record => new { r = record.RecordId, s = record.ResultId }));
            var sql = $"""
                SELECT link.production_record_id AS RecordId, f.id AS FileId, TRY_CONVERT(bigint, f.pages) AS Pages
                FROM OPENJSON(@records) WITH (RecordId nvarchar(250) '$.r') requested
                JOIN dbo.production_file_link link ON link.empresa_id = @empresaId
                    AND link.production_record_id = requested.RecordId COLLATE DATABASE_DEFAULT
                JOIN dbo.result_file f ON f.empresa_id = link.empresa_id AND f.id = link.result_file_id
                UNION ALL
                SELECT requested.RecordId, f.id, TRY_CONVERT(bigint, f.pages)
                FROM OPENJSON(@records) WITH (RecordId nvarchar(250) '$.r', ResultId int '$.s') requested
                JOIN dbo.result_file f ON f.empresa_id = @empresaId AND f.result_id = requested.ResultId
                {AuditFileKeySql}
                WHERE TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = requested.RecordId COLLATE Latin1_General_100_CI_AS
                  AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link link
                      WHERE link.empresa_id = f.empresa_id AND link.result_file_id = f.id)
                """;
            links.AddRange(await db.Database.SqlQueryRaw<RecordFileLink>(sql,
                new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
                new SqlParameter("@records", SqlDbType.NVarChar, -1) { Value = payload })
                .ToListAsync(cancellationToken));
        }
        return links;
    }

    /// <summary>C# twin of <see cref="AuditFileKeySql"/>: file leaf name without extension nor _yyyyMMdd_HHmmss suffix.</summary>
    internal static string AuditFileKey(string? fileName)
    {
        var path = (fileName ?? "").Replace('\\', '/').Trim();
        var leaf = path[(path.LastIndexOf('/') + 1)..];
        var dot = leaf.LastIndexOf('.');
        var baseName = dot > 0 && dot < leaf.Length - 1 ? leaf[..dot] : leaf;
        var suffix = System.Text.RegularExpressions.Regex.Match(baseName, @"_[0-9]{8}_[0-9]{6}");
        return (suffix.Success ? baseName[..suffix.Index] : baseName).Trim();
    }

    public async Task<CoordinatorDashboardMetrics> GetCoordinatorDashboardAsync(int? leaderUserId, int? assignedUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            var records = await GetKpiRecordsAsync(leaderUserId, assignedUserId, fromUtc, toUtc, false, cancellationToken);
            var files = await GetRecordFileLinksAsync(records.Select(item => (item.Record.RecordId, item.ResultId)).ToArray(),
                cancellationToken);
            return ProductionKpis.BuildCoordinatorMetrics(records.Select(item => item.Record).ToArray(), files);
        }
        var sql = $"""
            SET NOCOUNT ON;
            SELECT f.empresa_id AS EmpresaId, f.id AS FileId, f.result_id AS ResultId,
                   TRY_CONVERT(bigint, f.pages) AS Pages, fileKey.Value AS RecordKey
            INTO #CoordinatorFiles
            FROM dbo.result_file f
            {AuditFileKeySql}
            WHERE f.empresa_id = @empresaId;
            CREATE INDEX IX_CoordinatorFiles_Record ON #CoordinatorFiles(empresaId, ResultId, RecordKey) INCLUDE(FileId, Pages);
            -- La vista de evidencia se evalua una sola vez; unirla directamente la volvia a evaluar dentro del plan.
            SELECT RecordId, ResultId, [Status]
            INTO #CoordinatorEvidence
            FROM dbo.production_load_evidence
            WHERE EmpresaId = @empresaId;
            CREATE UNIQUE CLUSTERED INDEX IX_CoordinatorEvidence ON #CoordinatorEvidence (RecordId);
            SELECT p.empresa_id, p.id, TRIM(p.processing_box) AS BoxCode, p.assigned_user_id,
                   p.work_completed_at, e.ResultId, e.[Status] AS ExternalStatus
            INTO #CoordinatorRecords
            FROM dbo.production_record p
            LEFT JOIN #CoordinatorEvidence e ON e.RecordId = p.id
            WHERE p.empresa_id = @empresaId
              AND (@assignedUserId IS NULL OR p.assigned_user_id = @assignedUserId)
              AND (@fromUtc IS NULL OR p.assigned_at >= @fromUtc)
              AND (@toUtc IS NULL OR p.assigned_at < @toUtc)
              AND (@leaderUserId IS NULL OR EXISTS
                (SELECT 1 FROM dbo.production_leader_user leader
                 WHERE leader.empresa_id = p.empresa_id AND leader.user_id = @leaderUserId
                   AND UPPER(TRIM(leader.leader_key)) = UPPER(TRIM(p.leader_name))));
            CREATE INDEX IX_CoordinatorRecords_Id ON #CoordinatorRecords(empresa_id, id);
            SELECT record.id AS RecordId, record.BoxCode, record.work_completed_at,
                   record.ExternalStatus, coordinatorFile.FileId, coordinatorFile.Pages
            INTO #CoordinatorFileRows
            FROM #CoordinatorRecords record
            JOIN dbo.production_file_link link ON link.empresa_id = record.empresa_id
                AND link.production_record_id = record.id
            JOIN #CoordinatorFiles coordinatorFile ON coordinatorFile.EmpresaId = record.empresa_id
                AND coordinatorFile.FileId = link.result_file_id
            UNION ALL
            SELECT record.id, record.BoxCode, record.work_completed_at, record.ExternalStatus,
                   coordinatorFile.FileId, coordinatorFile.Pages
            FROM #CoordinatorRecords record
            JOIN #CoordinatorFiles coordinatorFile ON coordinatorFile.EmpresaId = record.empresa_id
                AND coordinatorFile.ResultId = record.ResultId
                AND coordinatorFile.RecordKey COLLATE Latin1_General_100_CI_AS = record.id COLLATE Latin1_General_100_CI_AS
            WHERE NOT EXISTS (SELECT 1 FROM dbo.production_file_link link
                WHERE link.empresa_id = coordinatorFile.EmpresaId AND link.result_file_id = coordinatorFile.FileId);
            SELECT FileId, MAX(Pages) AS Pages,
                   MAX(CASE WHEN work_completed_at IS NOT NULL THEN 1 ELSE 0 END) AS Processed,
                   MAX(CASE WHEN ExternalStatus = N'COMPLETED' THEN 1 ELSE 0 END) AS ExternallyCompleted
            INTO #CoordinatorUniqueFiles FROM #CoordinatorFileRows GROUP BY FileId;
            SELECT BoxCode, MAX(CASE WHEN work_completed_at IS NULL THEN 1 ELSE 0 END) AS HasPending
            INTO #CoordinatorBoxStates FROM #CoordinatorRecords
            WHERE BoxCode <> N'' GROUP BY BoxCode;
            SELECT (SELECT COUNT(*) FROM #CoordinatorBoxStates) AS TotalBoxes,
                   (SELECT COUNT(*) FROM #CoordinatorBoxStates WHERE HasPending = 0) AS CompletedBoxes,
                   (SELECT COUNT(*) FROM #CoordinatorBoxStates WHERE HasPending = 1) AS PendingBoxes,
                   (SELECT COUNT(*) FROM #CoordinatorUniqueFiles) AS TotalFiles,
                   (SELECT COUNT(*) FROM #CoordinatorUniqueFiles WHERE Processed = 1) AS ProcessedFiles,
                   (SELECT COUNT(*) FROM #CoordinatorUniqueFiles WHERE Processed = 0) AS PendingFiles,
                   COALESCE((SELECT SUM(Pages) FROM #CoordinatorUniqueFiles WHERE Processed = 1), 0) AS ProcessedPages,
                   COALESCE((SELECT SUM(Pages) FROM #CoordinatorUniqueFiles), 0) AS TotalPages,
                   (SELECT COUNT(*) FROM #CoordinatorUniqueFiles WHERE ExternallyCompleted = 1) AS ExternallyCompletedFiles;
            DROP TABLE #CoordinatorEvidence, #CoordinatorFiles, #CoordinatorRecords, #CoordinatorFileRows, #CoordinatorUniqueFiles, #CoordinatorBoxStates;
            """;
        var rows = await db.Database.SqlQueryRaw<CoordinatorDashboardMetrics>(sql,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@leaderUserId", SqlDbType.Int) { Value = leaderUserId is int leader ? leader : DBNull.Value },
            new SqlParameter("@assignedUserId", SqlDbType.Int) { Value = assignedUserId is int assigned ? assigned : DBNull.Value },
            new SqlParameter("@fromUtc", SqlDbType.DateTimeOffset) { Value = fromUtc is DateTimeOffset from ? from : DBNull.Value },
            new SqlParameter("@toUtc", SqlDbType.DateTimeOffset) { Value = toUtc is DateTimeOffset to ? to : DBNull.Value })
            .ToListAsync(cancellationToken);
        return rows.Single();
    }

    public async Task<IReadOnlyList<CoordinatorBoxSummary>> GetCoordinatorBoxesAsync(IReadOnlyCollection<string>? leaderKeys,
        int? assignedUserId, string assignmentState, string? query, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        CancellationToken cancellationToken, bool pendingOnly = false)
    {
        var records = db.Entries.AsNoTracking();
        if (leaderKeys is not null)
        {
            if (leaderKeys.Count == 0) return [];
            var normalizedKeys = leaderKeys.Select(key => key.Trim().ToUpperInvariant()).Distinct().ToArray();
            records = records.Where(entry => normalizedKeys.Contains(entry.LeaderName.Trim().ToUpper()));
        }
        if (assignedUserId is int userId) records = records.Where(entry => entry.AssignedUserId == userId);
        if (pendingOnly) records = records.Where(entry => entry.WorkCompletedAt == null);
        if (assignmentState == "assigned") records = records.Where(entry => entry.AssignedUserId != null);
        else if (assignmentState == "unassigned") records = records.Where(entry => entry.AssignedUserId == null);
        if (!string.IsNullOrWhiteSpace(query)) records = records.Where(entry => entry.ProcessingBox.Contains(query));
        if (fromUtc is not null) records = records.Where(entry => entry.AssignedAt >= fromUtc);
        if (toUtc is not null) records = records.Where(entry => entry.AssignedAt < toUtc);
        var rows = await records.Where(entry => entry.ProcessingBox.Trim() != "")
            .Select(entry => new { entry.ProcessingBox, entry.AssignedUserId, entry.AssignedAt, entry.LeaderName,
                entry.WorkOpenedAt, entry.WorkStartedAt, entry.WorkCompletedAt })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(entry => entry.ProcessingBox.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var boxRows = group.ToArray();
                var completed = boxRows.Count(row => row.WorkCompletedAt is not null);
                return new CoordinatorBoxSummary(group.Key, boxRows.Length, completed, boxRows.Length - completed,
                    boxRows.Count(row => row.AssignedUserId is null), boxRows.Where(row => row.AssignedUserId is not null)
                        .Select(row => row.AssignedUserId!.Value).Distinct().Order().ToArray(),
                    boxRows.Select(row => row.LeaderName.Trim()).Where(name => name.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                    boxRows.Max(row => row.AssignedAt), boxRows.Where(row => row.WorkOpenedAt is not null).Min(row => row.WorkOpenedAt),
                    boxRows.Where(row => row.WorkStartedAt is not null).Min(row => row.WorkStartedAt),
                    boxRows.Where(row => row.WorkCompletedAt is not null).Max(row => row.WorkCompletedAt),
                    completed == boxRows.Length ? "completed" : completed > 0 ? "in-progress" : "pending");
            }).OrderBy(box => box.State == "completed" ? 2 : box.State == "in-progress" ? 1 : 0)
            .ThenBy(box => box.BoxCode, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<QualityRecordValidation?> GetQualityValidationAsync(string recordId, int? assignedUserId,
        CancellationToken cancellationToken)
    {
        var record = await db.Entries.Include(entry => entry.Evidence)
            .SingleOrDefaultAsync(entry => entry.Id == recordId
                && (assignedUserId == null || entry.AssignedUserId == assignedUserId), cancellationToken);
        if (record is null) return null;
        var minDpi = await GetCurrentMinDpiAsync(cancellationToken);
        return (await BuildQualityValidationsAsync([record], minDpi, cancellationToken)).Single();
    }

    private Task<int?> GetCurrentMinDpiAsync(CancellationToken cancellationToken) =>
        db.Empresas.AsNoTracking().Where(company => company.Id == db.CurrentEmpresaId)
            .Select(company => company.MinDpi).SingleOrDefaultAsync(cancellationToken);

    /// <summary>Validates several records with a single min_dpi value and a single username lookup.</summary>
    private async Task<IReadOnlyList<QualityRecordValidation>> BuildQualityValidationsAsync(
        IReadOnlyList<ProductionEntry> records, int? minDpi, CancellationToken cancellationToken)
    {
        var actorIds = records.SelectMany(record => new[] { record.WorkOpenedByUserId, record.AssignedUserId, record.WorkCompletedByUserId })
            .Where(id => id is not null).Select(id => id!.Value).Distinct().ToArray();
        var usernames = actorIds.Length == 0 ? new Dictionary<int, string>() : await db.Users.IgnoreQueryFilters()
            .Where(user => actorIds.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => user.Username, cancellationToken);
        var validator = new QualityValidationService();
        var result = new List<QualityRecordValidation>(records.Count);
        foreach (var record in records)
        {
            var files = await GetQualityFilesForEntryAsync(record, cancellationToken);
            var validations = files.Select(file => (File: file, Validation: validator.ValidateFile(ToAuditResultFile(file), minDpi)))
                .Select(item => new QualityFileValidationResponse(item.File.Id, item.File.ResultId,
                    item.File.FileName ?? "", item.File.Pages, item.Validation.NormalizedFormat, item.Validation.DetectedDpiX,
                    item.Validation.DetectedDpiY, item.Validation.RequiredMinDpi, item.Validation.HasInvalidFormat,
                    item.Validation.HasLowDpi, item.Validation.HasUnknownDpi, item.Validation.HasApprovedDpiOverride,
                    item.Validation.BlockingCode, item.File.SizeBytes, item.File.HasOcr, item.File.Compression)).ToArray();
            var hasInvalidFormat = validations.Any(file => file.HasInvalidFormat);
            var blockedByDpi = validations.Any(file => file.HasLowDpi && !file.HasApprovedDpiOverride);
            result.Add(new QualityRecordValidation(record.Id, hasInvalidFormat,
                validations.Count(file => file.HasLowDpi), validations.Count(file => file.HasUnknownDpi),
                validations.Count(file => file.HasApprovedDpiOverride), !hasInvalidFormat,
                !hasInvalidFormat && !blockedByDpi, validations,
                new QualityRecordTracking(record.WorkOpenedAt, record.WorkOpenedByUserId,
                    record.WorkOpenedByUserId is int openedBy ? usernames.GetValueOrDefault(openedBy) : null,
                    record.WorkStartedAt, record.AssignedUserId,
                    record.AssignedUserId is int startedBy ? usernames.GetValueOrDefault(startedBy) : null,
                    record.WorkCompletedAt, record.WorkCompletedByUserId,
                    record.WorkCompletedByUserId is int completedBy ? usernames.GetValueOrDefault(completedBy) : null)));
        }
        return result;
    }

    public async Task<string> RecordQualityOpenAsync(string recordId, int userId, DateTimeOffset openedAt,
        CancellationToken cancellationToken)
    {
        var record = await db.Entries.SingleOrDefaultAsync(entry => entry.Id == recordId
            && entry.AssignedUserId == userId, cancellationToken);
        if (record is null) return "unavailable";
        if (record.WorkOpenedAt is not null) return "unchanged";
        var boxCode = record.ProcessingBox.Trim();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        record.WorkOpenedAt = openedAt;
        record.WorkOpenedByUserId = userId;
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            await db.Entry(record).ReloadAsync(cancellationToken);
            return record.WorkOpenedAt is not null ? "unchanged" : "conflict";
        }

        if (db.Database.IsRelational())
        {
            var username = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
                .Select(user => user.Username).SingleAsync(cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                    event_source, empresa_id, box_code, production_record_id)
                VALUES ({openedAt.UtcDateTime}, {userId}, {username}, 'BOX_OPENED', {recordId}, 200,
                    'HTTP', {db.CurrentEmpresaId}, {boxCode}, {recordId})
                """, cancellationToken);
        }
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return "opened";
    }

    public async Task<string> RecordQualityBoxOpenAsync(string boxCode, int userId, DateTimeOffset openedAt,
        CancellationToken cancellationToken)
    {
        var entries = await db.Entries.Where(entry => entry.AssignedUserId == userId
                && entry.ProcessingBox.Trim() == boxCode.Trim())
            .OrderBy(entry => entry.Id).ToListAsync(cancellationToken);
        if (entries.Count == 0) return "unavailable";
        if (entries.All(entry => entry.WorkOpenedAt is not null)) return "unchanged";
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        foreach (var entry in entries.Where(entry => entry.WorkOpenedAt is null))
        {
            entry.WorkOpenedAt = openedAt;
            entry.WorkOpenedByUserId = userId;
        }
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            return "conflict";
        }
        if (db.Database.IsRelational())
        {
            var username = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
                .Select(user => user.Username).SingleAsync(cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                    event_source, empresa_id, box_code, production_record_id)
                VALUES ({openedAt.UtcDateTime}, {userId}, {username}, 'BOX_OPENED', {boxCode}, 200,
                    'HTTP', {db.CurrentEmpresaId}, {boxCode}, {entries[0].Id})
                """, cancellationToken);
        }
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return "opened";
    }

    public async Task<string> SaveQualityBoxReviewAsync(string boxCode, int userId, bool complete, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var entries = await db.Entries.Where(entry => entry.AssignedUserId == userId
                && entry.ProcessingBox.Trim() == boxCode.Trim())
            .OrderBy(entry => entry.Id).ToListAsync(cancellationToken);
        if (entries.Count == 0) return "unavailable";
        var validations = await BuildQualityValidationsAsync(entries, await GetCurrentMinDpiAsync(cancellationToken),
            cancellationToken);
        if (validations.Any(validation => validation.HasInvalidFormat)) return "invalid-format";
        if (complete && validations.Any(validation => !validation.CanClose)) return "low-dpi";
        if (complete && entries.Any(entry => entry.WorkStartedAt is null && entry.WorkCompletedAt is null)) return "not-started";
        if (!complete && entries.All(entry => entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null)) return "unchanged";

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        var changed = new List<ProductionEntry>();
        foreach (var entry in entries)
        {
            if (complete && entry.WorkCompletedAt is not null || !complete && entry.WorkStartedAt is not null) continue;
            if (complete)
            {
                entry.WorkCompletedAt = now < entry.WorkStartedAt ? entry.WorkStartedAt : now;
                entry.WorkCompletedByUserId = userId;
            }
            else entry.WorkStartedAt = now;
            changed.Add(entry);
        }
        if (changed.Count == 0) return "unchanged";
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            foreach (var entry in changed) await db.Entry(entry).ReloadAsync(cancellationToken);
            return "conflict";
        }
        var action = complete ? "BOX_COMPLETED" : "BOX_STARTED";
        var actorRecordId = changed[0].Id;
        var pendingInBox = complete ? await db.Entries.CountAsync(entry => entry.ProcessingBox.Trim() == boxCode.Trim()
            && entry.WorkCompletedAt == null, cancellationToken) : 1;
        if ((!complete || pendingInBox == 0) && db.Database.IsRelational())
        {
            var username = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
                .Select(user => user.Username).SingleAsync(cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                    event_source, empresa_id, box_code, production_record_id)
                VALUES ({now.UtcDateTime}, {userId}, {username}, {action}, {boxCode}, 200,
                    'HTTP', {db.CurrentEmpresaId}, {boxCode}, {actorRecordId})
                """, cancellationToken);
        }
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return "saved";
    }

    public async Task<ProductionDashboardOverview> GetProductionOverviewAsync(ProductionDashboardQuery query,
        IReadOnlySet<int> scope, bool allUsers, int peoplePage, int activityPage, CancellationToken cancellationToken)
    {
        const int batchSize = 25;
        var sql = InventoryFilesCte + """

            SELECT assigned_user_id, result_id, collection_id, created_at, result_user_id, EvidenceStatus,
                   FileId, Pages, PredictedPages, PendingReview, PendingPages, HasResult
            INTO #production_scope
            FROM DashboardScope;

            SELECT DISTINCT result_id, FileId, Pages, PredictedPages
            INTO #production_files
            FROM #production_scope WHERE FileId IS NOT NULL AND HasResult = 1;

            CREATE UNIQUE CLUSTERED INDEX IX_production_files ON #production_files(FileId);

            WITH ProcessedFiles AS
            (
                SELECT scopedFile.FileId, COUNT(DISTINCT CASE WHEN page.Number BETWEEN 1 AND scopedFile.Pages
                                                        THEN page.Number END) AS Processed,
                       COUNT(duplicate.id) AS Duplicates
                FROM #production_files scopedFile
                JOIN dbo.result_item item ON item.empresa_id = @empresaId AND item.result_file_id = scopedFile.FileId
                CROSS APPLY (VALUES (TRY_CONVERT(int, JSON_VALUE(
                    CASE WHEN ISJSON(item.[data]) = 1 THEN item.[data] END, '$.pagina')))) page(Number)
                LEFT JOIN dbo.result_duplicate duplicate
                    ON duplicate.empresa_id = item.empresa_id AND duplicate.result_item_id = item.id
                GROUP BY scopedFile.FileId
            ), FileProgress AS
            (
                SELECT scopedFile.*, COALESCE(p.Processed, 0) AS Processed, COALESCE(p.Duplicates, 0) AS Duplicates
                FROM #production_files scopedFile
                LEFT JOIN ProcessedFiles p ON p.FileId = scopedFile.FileId
            ), CollectionFiles AS
            (
                SELECT result_id, COUNT(*) AS Files,
                       SUM(CASE WHEN Pages > 0 AND Processed >= Pages THEN 1 ELSE 0 END) AS FilesProcessed,
                       SUM(Pages) AS Pages, SUM(Processed) AS ItemsProcessed,
                       SUM(PredictedPages) AS PredictedPages, SUM(Duplicates) AS Duplicates
                FROM FileProgress GROUP BY result_id
            ), Collections AS
            (
                SELECT DISTINCT result_id AS ResultId, collection_id AS CollectionId, created_at AS CreatedAt,
                       result_user_id AS UserId, COALESCE(EvidenceStatus, 'SIN ESTADO') AS Status
                FROM #production_scope WHERE HasResult = 1
            )
            SELECT c.*, COALESCE(u.username, N'Usuario no disponible') AS Username,
                   COALESCE(f.Files, 0) AS Files, COALESCE(f.FilesProcessed, 0) AS FilesProcessed,
                   COALESCE(f.Pages, 0) AS Pages, COALESCE(f.Pages, 0) AS Items,
                   COALESCE(f.ItemsProcessed, 0) AS ItemsProcessed, COALESCE(f.PredictedPages, 0) AS PredictedPages,
                   COALESCE(f.Duplicates, 0) AS Duplicates
            INTO #production_activity
            FROM Collections c
            LEFT JOIN CollectionFiles f ON f.result_id = c.ResultId
            LEFT JOIN dbo.[user] u ON u.id = c.UserId;

            WITH People AS
            (
                SELECT assigned_user_id, COUNT(*) AS AssignedFiles,
                       SUM(CASE WHEN EvidenceStatus = 'COMPLETED' THEN 1 ELSE 0 END) AS AttendedFiles,
                       SUM(CASE WHEN PendingReview = 1 THEN 1 ELSE 0 END) AS PendingFiles,
                       SUM(CONVERT(bigint, COALESCE(PendingPages, 0))) AS PendingPages,
                       SUM(CASE WHEN FileId IS NULL THEN 1 ELSE 0 END) AS UnknownPageFiles,
                       COUNT(DISTINCT CASE WHEN EvidenceStatus = 'COMPLETED' THEN result_id END) AS Loads
                FROM #production_scope
                WHERE assigned_user_id IS NOT NULL
                GROUP BY assigned_user_id
            )
            SELECT (SELECT COUNT(*) AS Collections,
                   COUNT(CASE WHEN Status IN ('UPLOADING','PENDING','RUNNING') THEN 1 END) AS ActiveCollections,
                   COUNT(CASE WHEN Status = 'FAILED' THEN 1 END) AS FailedCollections,
                   COALESCE(SUM(CONVERT(bigint, Files)), 0) AS Files,
                   COALESCE(SUM(CONVERT(bigint, FilesProcessed)), 0) AS FilesProcessed,
                   COALESCE(SUM(CONVERT(bigint, Items)), 0) AS Items,
                   COALESCE(SUM(CONVERT(bigint, ItemsProcessed)), 0) AS ItemsProcessed,
                   COALESCE(SUM(CONVERT(bigint, PredictedPages)), 0) AS PredictedPages,
                   COALESCE(SUM(CONVERT(bigint, Duplicates)), 0) AS DuplicateItems,
                   (SELECT COUNT(*) FROM People) AS PeopleTotal,
                   JSON_QUERY(COALESCE((SELECT p.assigned_user_id AS UserId, COALESCE(u.username, CONCAT(N'Cuenta ', p.assigned_user_id)) AS Person,
                                      p.AssignedFiles, p.AttendedFiles, p.PendingFiles, p.PendingPages, p.UnknownPageFiles, p.Loads
                               FROM People p LEFT JOIN dbo.[user] u ON u.id = p.assigned_user_id
                               ORDER BY p.PendingFiles DESC, p.assigned_user_id
                               OFFSET @peopleOffset ROWS FETCH NEXT @pageSize ROWS ONLY FOR JSON PATH), N'[]')) AS People,
                   JSON_QUERY(COALESCE((SELECT * FROM #production_activity ORDER BY CreatedAt DESC, ResultId DESC
                               OFFSET @pageOffset ROWS FETCH NEXT @pageSize ROWS ONLY FOR JSON PATH), N'[]')) AS Recent
            FROM #production_activity
            FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS [Value];

            DROP TABLE #production_activity, #production_files, #production_scope, #inventory_evidence;
            """;
        static DateTimeOffset? Date(DateOnly? value) => value is DateOnly day
            ? new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
        var parameters = InventoryParameters(query.Query, query.UserId, scope, allUsers, allUsers,
            Date(query.From), Date(query.To?.AddDays(1)), query.AssignmentState, query.ReviewState,
            query.ProcessingBox, null, query.CollectionId, query.LoadStatus, activityPage, batchSize, query.BoxState);
        var rows = await db.Database.SqlQueryRaw<string>(sql, [..parameters,
            new SqlParameter("@peopleOffset", SqlDbType.Int) { Value = (peoplePage - 1) * batchSize }])
            .ToListAsync(cancellationToken);
        return JsonSerializer.Deserialize<ProductionDashboardOverview>(string.Concat(rows))
            ?? throw new InvalidOperationException("No fue posible leer el resumen de producción.");
    }

    public async Task<(IReadOnlyList<ProductionInventoryBoxAggregate> Items, int Total)> GetInventoryBoxesAsync(
        string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds, bool allUsers,
        bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, string assignmentState,
        string reviewState, string? processingBox, string? collectionId, string? loadStatus, int page, int pageSize,
        CancellationToken cancellationToken, string? boxState = null)
    {
        if (db.CurrentEmpresaId <= 0) return ([], 0);
        var sql = InventoryFilesCte + """
            , ScopedRows AS
            (
                SELECT * FROM DashboardScope
                WHERE (@assignmentState = N'all' OR (@assignmentState = N'unassigned' AND assigned_user_id IS NULL)
                       OR (@assignmentState = N'assigned' AND assigned_user_id IS NOT NULL))
                  AND (@reviewState = N'all' OR (@reviewState = N'pending' AND PendingReview = 1)
                       OR (@reviewState = N'reviewed' AND PendingReview = 0))
            ), ScopedFiles AS
            (
                -- Same definition as the coordinator dashboard: result_file.pages counted once per FileId;
                -- "processed" when at least one linked record has work_completed_at.
                SELECT FileId, MAX(CONVERT(bigint, COALESCE(Pages, 0))) AS Pages,
                       MAX(CASE WHEN work_completed_at IS NOT NULL THEN 1 ELSE 0 END) AS Processed
                FROM ScopedRows
                WHERE FileId IS NOT NULL
                GROUP BY FileId
            ), FilteredBoxes AS
            (
                SELECT ProcessingBoxKey, CONVERT(int, COUNT(*)) AS FileCount,
                       SUM(CASE WHEN assigned_user_id IS NULL THEN 1 ELSE 0 END) AS UnassignedFiles,
                       SUM(CASE WHEN PendingReview = 1 THEN 1 ELSE 0 END) AS PendingFiles,
                       SUM(CASE WHEN PendingPages IS NULL THEN 0 ELSE PendingPages END) AS PendingPages,
                       SUM(CASE WHEN FileId IS NULL THEN 1 ELSE 0 END) AS UnknownPageFiles,
                       CONVERT(bit, CASE WHEN MAX(BoxPending) = 0 THEN 1 ELSE 0 END) AS Completed,
                       SUM(CASE WHEN EvidenceStatus = 'COMPLETED' THEN 1 ELSE 0 END) AS BoxProcessedFiles
                FROM ScopedRows
                GROUP BY ProcessingBoxKey
            )
            SELECT ProcessingBoxKey AS ProcessingBox, FileCount, UnassignedFiles, PendingFiles, PendingPages, UnknownPageFiles,
                   CONVERT(int, COUNT(*) OVER()) AS TotalCount,
                   CONVERT(int, SUM(FileCount) OVER()) AS TotalFiles,
                   CONVERT(int, SUM(UnassignedFiles) OVER()) AS TotalUnassignedFiles,
                   CONVERT(int, SUM(PendingFiles) OVER()) AS TotalPendingFiles,
                   CONVERT(int, SUM(PendingPages) OVER()) AS TotalPendingPages,
                   CONVERT(int, SUM(UnknownPageFiles) OVER()) AS TotalUnknownPageFiles,
                   CONVERT(bigint, (SELECT COALESCE(SUM(Pages), 0) FROM ScopedFiles)) AS TotalPages,
                   CONVERT(bigint, (SELECT COALESCE(SUM(Pages), 0) FROM ScopedFiles WHERE Processed = 1)) AS ProcessedPages,
                   Completed, SUM(BoxProcessedFiles) OVER() AS ProcessedFiles,
                   SUM(CONVERT(int, Completed)) OVER() AS CompletedBoxes
            FROM FilteredBoxes
            ORDER BY ProcessingBoxKey
            OFFSET @pageOffset ROWS FETCH NEXT @pageSize ROWS ONLY;

            DROP TABLE #inventory_evidence;
            """;
        var rows = await db.Database.SqlQueryRaw<ProductionInventoryBoxAggregate>(sql,
            InventoryParameters(query, selectedUserId, visibleUserIds, allUsers, includeUnassigned, fromUtc, toUtc,
                assignmentState, reviewState, processingBox, null, collectionId, loadStatus, page, pageSize, boxState)).ToListAsync(cancellationToken);
        return (rows, rows.FirstOrDefault()?.TotalCount ?? 0);
    }

    public async Task<(IReadOnlyList<ProductionInventoryFileQueryRow> Items, int Total)> GetInventoryFilesForBoxAsync(
        string processingBox, string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds,
        bool allUsers, bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        string assignmentState, string reviewState, string? collectionId, string? loadStatus,
        int page, int pageSize, CancellationToken cancellationToken, string? boxState = null, string? boxSearch = null)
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
                   PendingPages, PendingReview, CONVERT(int, COUNT(*) OVER()) AS TotalCount,
                   CONVERT(bit, CASE WHEN EvidenceStatus = 'COMPLETED' THEN 1 ELSE 0 END) AS Processed
            FROM DashboardScope
            WHERE ProcessingBoxKey = @processingBox
              AND (@assignmentState = N'all' OR (@assignmentState = N'unassigned' AND assigned_user_id IS NULL)
                   OR (@assignmentState = N'assigned' AND assigned_user_id IS NOT NULL))
              AND (@reviewState = N'all' OR (@reviewState = N'pending' AND PendingReview = 1)
                   OR (@reviewState = N'reviewed' AND PendingReview = 0))
            ORDER BY id
            OFFSET @pageOffset ROWS FETCH NEXT @pageSize ROWS ONLY;

            DROP TABLE #inventory_evidence;
            """;
        var parameters = InventoryParameters(query, selectedUserId, visibleUserIds, allUsers, includeUnassigned,
            fromUtc, toUtc, assignmentState, reviewState, boxSearch, processingBox, collectionId, loadStatus, page, pageSize, boxState);
        var rows = await db.Database.SqlQueryRaw<ProductionInventoryFileQueryRow>(sql, parameters).ToListAsync(cancellationToken);
        return (rows, rows.FirstOrDefault()?.TotalCount ?? 0);
    }

    private SqlParameter[] InventoryParameters(string? query, int? selectedUserId, IReadOnlyCollection<int> visibleUserIds,
        bool allUsers, bool includeUnassigned, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        string assignmentState, string reviewState, string? boxSearch, string? processingBox, string? collectionId, string? loadStatus,
        int page, int pageSize, string? boxState = null) =>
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
        new("@boxSearch", SqlDbType.NVarChar, 4000) { Value = string.IsNullOrWhiteSpace(boxSearch) ? DBNull.Value : boxSearch.Trim() },
        new("@processingBox", SqlDbType.NVarChar, 4000) { Value = string.IsNullOrWhiteSpace(processingBox) ? DBNull.Value : processingBox.Trim() },
        new("@collectionId", SqlDbType.NVarChar, 4000) { Value = string.IsNullOrWhiteSpace(collectionId) ? DBNull.Value : collectionId.Trim() },
        new("@loadStatus", SqlDbType.NVarChar, 32) { Value = (object?)loadStatus ?? DBNull.Value },
        new("@boxState", SqlDbType.NVarChar, 16) { Value = (object?)boxState ?? DBNull.Value },
        new("@pageOffset", SqlDbType.Int) { Value = (page - 1) * pageSize },
        new("@pageSize", SqlDbType.Int) { Value = pageSize }
    ];

    public IAsyncEnumerable<InventoryExportRow> ReadInventoryExportAsync(IReadOnlySet<int> scope, bool allUsers)
    {
        var sql = InventoryFilesCte + """

            SELECT CONVERT(bit, CASE WHEN entry.BoxPending = 0 THEN 1 ELSE 0 END) AS BoxCompleted,
                   CONVERT(bit, CASE WHEN entry.EvidenceStatus = 'COMPLETED' THEN 1 ELSE 0 END) AS FileProcessed,
                   entry.ProcessingBoxKey AS ProcessingBox, p.pys_box AS PysBox, p.id AS RecordId,
                   p.reception_date_raw AS ReceptionDate, p.series_or_subseries AS Series, p.storage_unit AS StorageUnit,
                   p.record_type AS RecordType, p.record_number AS RecordNumber, p.observations AS Observations,
                   p.additional AS Additional, p.leader_name AS Leader, u.username AS AssignedTo,
                   entry.result_id AS ResultId, entry.collection_id AS CollectionId, entry.EvidenceStatus AS LoadStatus,
                   f.filename AS FileName, f.file_path AS FilePath, f.source AS Source, f.pages AS Pages,
                   f.size_bytes AS SizeBytes, f.created_at AS FileCreatedAt, f.file_format AS FileFormat,
                   f.dpi_x AS DpiX, f.dpi_y AS DpiY, f.has_ocr AS HasOcr, f.compression AS Compression,
                   f.id AS FileId, f.task_id AS TaskId, entry.empresa_id AS EmpresaId
            FROM DashboardScope entry
            JOIN dbo.production_record p ON p.empresa_id = entry.empresa_id AND p.id = entry.id
            LEFT JOIN dbo.[user] u ON u.id = entry.assigned_user_id
            LEFT JOIN dbo.result_file f ON f.empresa_id = entry.empresa_id AND f.result_id = entry.result_id AND f.id = entry.FileId
            ORDER BY entry.BoxPending, entry.ProcessingBoxKey, p.id;

            DROP TABLE #inventory_evidence;
            """;
        var parameters = InventoryParameters(null, null, scope, allUsers, allUsers, null, null,
            "all", "all", null, null, null, null, 1, 1);
        return db.Database.SqlQueryRaw<InventoryExportRow>(sql, parameters).AsAsyncEnumerable();
    }

    public async Task<ProductionFileMetadata?> GetProductionFileMetadataAsync(string recordId, int resultId, CancellationToken cancellationToken)
    {
        var sql = $"""

            SELECT TOP (1) f.id AS Id, f.result_id AS ResultId, CONVERT(nvarchar(250), f.task_id) AS TaskId,
                   f.filename AS FileName, f.file_path AS FilePath, f.source AS Source,
                   CONVERT(int, f.pages) AS Pages, CONVERT(bigint, f.size_bytes) AS SizeBytes,
                   CONVERT(datetime2, f.created_at) AS CreatedAt, f.file_format AS FileFormat,
                   TRY_CONVERT(float, f.dpi_x) AS DpiX, TRY_CONVERT(float, f.dpi_y) AS DpiY,
                   TRY_CONVERT(bit, f.has_ocr) AS HasOcr, CONVERT(nvarchar(250), f.compression) AS Compression,
                   CASE WHEN overrideEvent.action = 'DPI_OVERRIDE_APPROVED' THEN f.dpi_approved_by_user_id END AS DpiApprovedByUserId,
                   CASE WHEN overrideEvent.action = 'DPI_OVERRIDE_APPROVED' THEN f.dpi_approved_at_utc END AS DpiApprovedAtUtc,
                   CASE WHEN overrideEvent.action = 'DPI_OVERRIDE_APPROVED' THEN f.dpi_approval_reason END AS DpiApprovalReason,
                   f.empresa_id AS EmpresaId
            FROM dbo.result_file f
            {AuditFileKeySql}
            LEFT JOIN dbo.production_file_link link ON link.empresa_id = f.empresa_id AND link.result_file_id = f.id
            OUTER APPLY (
                SELECT TOP (1) e.action
                FROM dbo.activity_event e
                WHERE e.empresa_id = f.empresa_id AND e.result_file_id = f.id
                  AND e.production_record_id = @recordId
                  AND e.action IN ('DPI_OVERRIDE_APPROVED', 'DPI_OVERRIDE_REVOKED')
                ORDER BY e.occurred_at DESC, e.id DESC
            ) overrideEvent
            WHERE f.empresa_id = @empresaId AND f.result_id = @resultId
              AND (link.production_record_id = @recordId OR (link.result_file_id IS NULL
                   AND TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = @recordId COLLATE Latin1_General_100_CI_AS))
            ORDER BY CASE WHEN link.result_file_id IS NULL THEN 1 ELSE 0 END, f.id DESC
            """;
        var rows = await db.Database.SqlQueryRaw<ProductionFileMetadata>(sql,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@resultId", SqlDbType.Int) { Value = resultId },
            new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = recordId })
            .ToListAsync(cancellationToken);
        return rows.SingleOrDefault();
    }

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
        int resultId, int fileId, int pageCount, bool pendingOnly, CancellationToken cancellationToken, int? page = null, int pageSize = 50)
    {
        if (pageCount <= 0 || db.CurrentEmpresaId <= 0) return [];
        if (page is int batch)
        {
            var offset = (batch - 1) * pageSize;
            var count = Math.Min(pageSize, pageCount - offset);
            if (count <= 0) return [];
            var predictions = await db.AuditResultPredictions.AsNoTracking()
                .Where(p => p.ResultId == resultId && p.ResultFileId == fileId && p.Page > offset && p.Page <= offset + count)
                .GroupBy(p => p.Page)
                .Select(g => g.OrderByDescending(p => p.Id).First())
                .ToListAsync(cancellationToken);
            var byPage = predictions.ToDictionary(p => p.Page, p => new AuditResultPageRow(p.Page,
                p.Rotation, p.RotationConfidence, p.Inclination, p.InclinationConfidence, p.Crop, p.CropConfidence,
                p.Legibility, p.LegibilityConfidence, p.Blank, p.BlankConfidence, p.InferenceTime));
            return Enumerable.Range(offset + 1, count).Select(number =>
            {
                var prediction = byPage.GetValueOrDefault(number);
                return new ProductionInventoryPageStatus(number,
                    prediction is null ? "Pendiente de revisión" : "Revisada", prediction);
            }).Where(row => !pendingOnly || row.Prediction is null).ToArray();
        }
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
        var mappings = await db.LeaderMappings.AsNoTracking().ToListAsync(cancellationToken);
        var activeQualityUsers = await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive
                && !user.IsSuperAdmin && (membership.Role == "user" || membership.Role == "operator")
            select user.Id).ToHashSetAsync(cancellationToken);
        var leaders = mappings.Where(mapping => activeQualityUsers.Contains(mapping.UserId))
            .ToDictionary(mapping => mapping.LeaderKey.Trim().ToUpperInvariant(), mapping => mapping.UserId,
                StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!leaders.TryGetValue(entry.LeaderName.Trim().ToUpperInvariant(), out var leaderUserId)) continue;
            entry.AssignedUserId = leaderUserId;
            entry.AssignedAt = batch.ImportedAt;
        }
        db.Imports.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var entry in entries) entry.ImportBatchId = batch.Id;
        db.Entries.AddRange(entries);
        await db.SaveChangesAsync(cancellationToken);
        db.AssignmentChanges.AddRange(entries.Where(entry => entry.AssignedUserId is not null).Select(entry =>
            new ProductionAssignmentChange
            {
                EmpresaId = entry.EmpresaId, ProductionRecordId = entry.Id,
                ChangedByUserId = batch.ImportedByUserId, NewAssignedUserId = entry.AssignedUserId!.Value,
                ChangedAtUtc = batch.ImportedAt
            }));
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

    public async Task<AssignmentBatchResult> AssignEntriesAsync(IReadOnlyList<string> ids, int userId,
        int changedByUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var result = new List<AssignmentOutcome>(ids.Count);
        foreach (var id in ids)
        {
            var entry = await db.Entries.SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
            if (entry is null) { result.Add(new(id, "unavailable")); continue; }
            if (entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null) { result.Add(new(id, "locked")); continue; }
            if (entry.AssignedUserId == userId) { result.Add(new(id, "unchanged")); continue; }

            var change = new ProductionAssignmentChange
            {
                EmpresaId = entry.EmpresaId, ProductionRecordId = entry.Id, ChangedByUserId = changedByUserId,
                PreviousAssignedUserId = entry.AssignedUserId, PreviousAssignedAt = entry.AssignedAt,
                NewAssignedUserId = userId, ChangedAtUtc = now
            };
            entry.AssignedUserId = userId;
            entry.AssignedAt = now;
            db.AssignmentChanges.Add(change);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                result.Add(new(id, "assigned"));
            }
            catch (DbUpdateConcurrencyException)
            {
                db.Entry(change).State = EntityState.Detached;
                result.Add(new(id, "conflict"));
            }
            finally
            {
                db.Entry(entry).State = EntityState.Detached;
            }
        }
        return new AssignmentBatchResult(result);
    }

    public async Task<AssignmentImportSummary> ImportAssignmentsAsync(string fileName,
        IReadOnlyList<AssignmentSpreadsheetRow> rows, int changedByUserId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var errors = new List<ImportRowError>();
        var boxNames = rows.Select(row => row.Box.Trim()).Where(box => box.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var entries = boxNames.Length == 0 ? [] : await db.Entries
            .Where(entry => boxNames.Contains(entry.ProcessingBox.Trim()))
            .ToListAsync(cancellationToken);
        var users = await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive
                && !user.IsSuperAdmin && (membership.Role == "user" || membership.Role == "operator")
            select new { user.Id, user.Username }).ToListAsync(cancellationToken);
        var claimedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var accepted = new List<(AssignmentSpreadsheetRow Row, List<ProductionEntry> Entries, int UserId)>();

        foreach (var row in rows)
        {
            string? error = null;
            if (row.HasFormula) error = "No se admiten fórmulas; pega los valores antes de cargar el archivo.";
            else if (row.Box.Trim().Length is 0 or > 4000 || row.User.Trim().Length is 0 or > 250)
                error = "Indica una Caja PROC y un usuario válidos.";
            else if (row.Observation?.Length > 500) error = "La observación no puede superar 500 caracteres.";
            var userText = row.User.Trim();
            var destination = error is null
                ? users.FirstOrDefault(user => int.TryParse(userText, out var id) ? user.Id == id
                    : user.Username.Equals(userText, StringComparison.OrdinalIgnoreCase))
                : null;
            if (error is null && destination is null) error = "El usuario no está activo como Usuario de calidad en esta empresa.";

            var inBox = entries.Where(entry => entry.ProcessingBox.Trim().Equals(row.Box.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (error is null && inBox.Count == 0) error = "La caja no existe en esta empresa.";
            var targets = string.IsNullOrWhiteSpace(row.Id) ? inBox
                : inBox.Where(entry => entry.Id.Equals(row.Id.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (error is null && targets.Count == 0) error = "El ID no pertenece a la Caja PROC indicada en esta empresa.";
            if (error is null && targets.Any(entry => entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null))
                error = "La fila incluye expedientes con revisión iniciada o finalizada.";
            if (error is not null)
            {
                errors.Add(new(row.RowNumber, row.Id, error));
                continue;
            }
            if (targets.Any(entry => claimedIds.Contains(entry.Id)))
            {
                var overlappingRows = accepted.Where(item => item.Entries.Any(previous =>
                    targets.Any(target => target.Id.Equals(previous.Id, StringComparison.OrdinalIgnoreCase)))).ToArray();
                foreach (var previous in overlappingRows)
                {
                    accepted.Remove(previous);
                    errors.Add(new(previous.Row.RowNumber, previous.Row.Id,
                        "La fila se solapa con otra asignación del archivo; ninguna de las filas solapadas se aplicó."));
                }
                foreach (var target in targets) claimedIds.Add(target.Id);
                errors.Add(new(row.RowNumber, row.Id,
                    "La fila se solapa con otra asignación del archivo; ninguna de las filas solapadas se aplicó."));
                continue;
            }
            foreach (var target in targets) claimedIds.Add(target.Id);
            accepted.Add((row, targets, destination!.Id));
        }

        var batch = new ProductionImport
        {
            EmpresaId = db.CurrentEmpresaId, Kind = "assignment", FileName = SafeImportFileName(fileName),
            ImportedAt = now, ImportedByUserId = changedByUserId, AcceptedRows = accepted.Count,
            RejectedRows = errors.Count
        };
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        foreach (var (row, records, destinationId) in accepted)
        foreach (var entry in records)
        {
            if (entry.AssignedUserId == destinationId) continue;
            db.AssignmentChanges.Add(new ProductionAssignmentChange
            {
                EmpresaId = entry.EmpresaId, ProductionRecordId = entry.Id, ChangedByUserId = changedByUserId,
                PreviousAssignedUserId = entry.AssignedUserId, PreviousAssignedAt = entry.AssignedAt,
                NewAssignedUserId = destinationId, ChangedAtUtc = now,
                Observation = string.IsNullOrWhiteSpace(row.Observation) ? null : row.Observation.Trim()
            });
            entry.AssignedUserId = destinationId;
            entry.AssignedAt = now;
        }
        db.Imports.Add(batch);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return new(accepted.Count, errors.Count, errors);
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
                await transaction.DisposeAsync();
            }
            db.ChangeTracker.Clear();
            errors.AddRange(accepted.Select(item => new ImportRowError(item.Row.RowNumber, item.Row.Id,
                "Conflicto de concurrencia: no se aplicó ninguna asignación del lote. Actualiza y vuelve a cargar el archivo.")));
            var failedBatch = new ProductionImport
            {
                EmpresaId = db.CurrentEmpresaId, Kind = "assignment", FileName = SafeImportFileName(fileName),
                ImportedAt = now, ImportedByUserId = changedByUserId, AcceptedRows = 0,
                RejectedRows = rows.Count
            };
            db.Imports.Add(failedBatch);
            await db.SaveChangesAsync(cancellationToken);
            return new(0, rows.Count, errors);
        }
    }

    private static string SafeImportFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        return name.Length <= 260 ? name : name[..260];
    }

    public async Task<string> SaveReviewAsync(string id, int userId, bool complete, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var entry = await db.Entries.SingleOrDefaultAsync(row => row.Id == id && row.AssignedUserId == userId,
            cancellationToken);
        if (entry is null) return "unavailable";
        var minDpi = await GetCurrentMinDpiAsync(cancellationToken);
        var qualityFiles = await GetQualityFilesForEntryAsync(entry, cancellationToken);
        var qualityValidation = new QualityValidationService();
        var validations = qualityFiles.Select(file => qualityValidation.ValidateFile(ToAuditResultFile(file), minDpi)).ToArray();
        if (validations.Any(validation => validation.HasInvalidFormat)) return "invalid-format";
        if (complete && validations.Any(validation => validation.HasLowDpi && !validation.HasApprovedDpiOverride)) return "low-dpi";
        if (complete)
        {
            if (entry.WorkCompletedAt is not null) return "unchanged";
            if (entry.WorkStartedAt is not DateTimeOffset startedAt) return "not-started";
            entry.WorkCompletedAt = now < startedAt ? startedAt : now;
            entry.WorkCompletedByUserId = userId;
        }
        else
        {
            if (entry.WorkStartedAt is not null || entry.WorkCompletedAt is not null) return "unchanged";
            entry.WorkStartedAt = now;
        }

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            var boxCode = entry.ProcessingBox.Trim();
            var shouldAudit = !complete || await db.Entries.CountAsync(row => row.ProcessingBox.Trim() == boxCode
                && row.WorkCompletedAt == null, cancellationToken) == 0;
            if (shouldAudit && db.Database.IsRelational())
            {
                var username = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
                    .Select(user => user.Username).SingleAsync(cancellationToken);
                var action = complete ? "BOX_COMPLETED" : "BOX_STARTED";
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                        event_source, empresa_id, box_code, production_record_id)
                    VALUES ({now.UtcDateTime}, {userId}, {username}, {action}, {boxCode}, 200,
                        'HTTP', {db.CurrentEmpresaId}, {boxCode}, {entry.Id})
                    """, cancellationToken);
            }
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return "saved";
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            await db.Entry(entry).ReloadAsync(cancellationToken);
            var persisted = db.Entry(entry).State != EntityState.Detached && entry.AssignedUserId == userId
                && (complete ? entry.WorkCompletedAt is not null : entry.WorkStartedAt is not null);
            return persisted ? "unchanged" : "conflict";
        }
    }

    private async Task<IReadOnlyList<ProductionFileMetadata>> GetQualityFilesForEntryAsync(
        ProductionEntry entry, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            // Non-relational providers (tests): resolve the load by key and match files by normalized name.
            var loadResultId = entry.Evidence?.ResultId ?? await db.Set<LoadEvidence>().AsNoTracking()
                .Where(load => load.RecordId == entry.Id).Select(load => (int?)load.ResultId)
                .FirstOrDefaultAsync(cancellationToken);
            if (loadResultId is null) return [];
            var candidates = await db.AuditResultFiles.AsNoTracking().Where(file => file.ResultId == loadResultId)
                .OrderByDescending(file => file.Id).ToListAsync(cancellationToken);
            return candidates.Where(file => AuditFileKey(file.FileName).Equals(entry.Id, StringComparison.OrdinalIgnoreCase))
                .Select(file => new ProductionFileMetadata(file.Id, file.ResultId, file.TaskId, file.FileName, null, null,
                    file.Pages, file.SizeBytes, null, file.FileFormat, file.DpiX, file.DpiY, file.HasOcr, null,
                    file.EmpresaId, file.DpiApprovedByUserId, file.DpiApprovedAtUtc, file.DpiApprovalReason))
                .ToArray();
        }
        int? resultId = entry.Evidence?.ResultId;
        if (resultId is null)
        {
            var evidenceRows = await db.Database.SqlQueryRaw<int?>("""
                SELECT TOP (1) ResultId AS Value FROM dbo.production_load_evidence
                WHERE EmpresaId = @empresaId AND RecordId = @recordId
                """, new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
                new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = entry.Id })
                .ToListAsync(cancellationToken);
            resultId = evidenceRows.SingleOrDefault();
        }
        var files = await db.Database.SqlQueryRaw<ProductionFileMetadata>($"""
            SELECT f.id AS Id, f.result_id AS ResultId, CONVERT(nvarchar(250), f.task_id) AS TaskId,
                   f.filename AS FileName, f.file_path AS FilePath, f.source AS Source,
                   CONVERT(int, f.pages) AS Pages, CONVERT(bigint, f.size_bytes) AS SizeBytes,
                   CONVERT(datetime2, f.created_at) AS CreatedAt, f.file_format AS FileFormat,
                   TRY_CONVERT(float, f.dpi_x) AS DpiX, TRY_CONVERT(float, f.dpi_y) AS DpiY,
                   TRY_CONVERT(bit, f.has_ocr) AS HasOcr, CONVERT(nvarchar(250), f.compression) AS Compression,
                   CASE WHEN overrideEvent.action = 'DPI_OVERRIDE_APPROVED' THEN f.dpi_approved_by_user_id END AS DpiApprovedByUserId,
                   CASE WHEN overrideEvent.action = 'DPI_OVERRIDE_APPROVED' THEN f.dpi_approved_at_utc END AS DpiApprovedAtUtc,
                   CASE WHEN overrideEvent.action = 'DPI_OVERRIDE_APPROVED' THEN f.dpi_approval_reason END AS DpiApprovalReason,
                   f.empresa_id AS EmpresaId
            FROM dbo.result_file f
            {AuditFileKeySql}
            LEFT JOIN dbo.production_file_link link ON link.empresa_id = f.empresa_id AND link.result_file_id = f.id
            OUTER APPLY (
                SELECT TOP (1) e.action
                FROM dbo.activity_event e
                WHERE e.empresa_id = f.empresa_id AND e.result_file_id = f.id
                  AND e.production_record_id = @recordId
                  AND e.action IN ('DPI_OVERRIDE_APPROVED', 'DPI_OVERRIDE_REVOKED')
                ORDER BY e.occurred_at DESC, e.id DESC
            ) overrideEvent
            WHERE f.empresa_id = @empresaId
              AND (link.production_record_id = @recordId OR
                   (link.result_file_id IS NULL AND @resultId IS NOT NULL AND f.result_id = @resultId
                    AND TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = @recordId COLLATE Latin1_General_100_CI_AS))
            ORDER BY CASE WHEN link.result_file_id IS NULL THEN 1 ELSE 0 END, f.id DESC
            """,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = entry.Id },
            new SqlParameter("@resultId", SqlDbType.Int) { Value = resultId is int id ? id : DBNull.Value })
            .ToListAsync(cancellationToken);
        return files;
    }

    private static AuditResultFile ToAuditResultFile(ProductionFileMetadata file) => new()
    {
        EmpresaId = file.EmpresaId, Id = file.Id, ResultId = file.ResultId, FileName = file.FileName ?? "",
        FileFormat = file.FileFormat, DpiX = file.DpiX, DpiY = file.DpiY,
        Pages = file.Pages ?? 0, SizeBytes = file.SizeBytes ?? 0, HasOcr = file.HasOcr,
        DpiApprovedByUserId = file.DpiApprovedByUserId, DpiApprovedAtUtc = file.DpiApprovedAtUtc,
        DpiApprovalReason = file.DpiApprovalReason
    };

    public async Task<ProductionHistory?> GetProductionHistoryAsync(string id, CancellationToken cancellationToken)
    {
        var entry = await db.Entries.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (entry is null) return null;
        var fileName = await db.Imports.Where(batch => batch.Id == entry.ImportBatchId)
            .Select(batch => batch.FileName).SingleOrDefaultAsync(cancellationToken);
        var changes = await db.AssignmentChanges.AsNoTracking().Where(change => change.ProductionRecordId == entry.Id)
            .OrderBy(change => change.Id).ToListAsync(cancellationToken);
        var events = new List<ProductionHistoryEvent>
        {
            new("imported", entry.ImportedAt, entry.ImportedByUserId, FileName: fileName, ImportBatchId: entry.ImportBatchId)
        };
        var first = changes.FirstOrDefault();
        var legacyUserId = first is null ? entry.AssignedUserId : first.PreviousAssignedUserId;
        if (legacyUserId is not null)
            events.Add(new("historical-assignment", first is null ? entry.AssignedAt : first.PreviousAssignedAt, null,
                AssignedUserId: legacyUserId));
        events.AddRange(changes.Select(change => new ProductionHistoryEvent(
            change.PreviousAssignedUserId is null ? "assigned" : "reassigned", change.ChangedAtUtc,
            change.ChangedByUserId, change.PreviousAssignedUserId, change.NewAssignedUserId,
            Observation: change.Observation)));
        if (entry.WorkStartedAt is not null)
            events.Add(new("review-started", entry.WorkStartedAt, entry.AssignedUserId));
        if (entry.WorkCompletedAt is not null)
            events.Add(new("review-completed", entry.WorkCompletedAt, entry.WorkCompletedByUserId));

        var ids = events.SelectMany(item => new[] { item.ActorId, item.PreviousUserId, item.AssignedUserId })
            .OfType<int>().Distinct().ToArray();
        var usernames = await db.Users.IgnoreQueryFilters().Where(user => ids.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.Username, cancellationToken);
        return new ProductionHistory(events, usernames);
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

    public async Task<bool> LinkAuditFileAsync(int fileId, string recordId, int userId, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return false;
        var sql = $$"""
            INSERT dbo.production_file_link (empresa_id, result_file_id, production_record_id, linked_by_user_id)
            SELECT f.empresa_id, f.id, p.id, @userId
            FROM dbo.result_file f
            JOIN dbo.[result] r ON r.empresa_id = f.empresa_id AND r.id = f.result_id AND r.deleted_at IS NULL
            JOIN dbo.production_record p ON p.empresa_id = f.empresa_id AND p.id = @recordId
            {{AuditFileKeySql}}
            WHERE f.empresa_id = @empresaId AND f.id = @fileId
              AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WITH (UPDLOCK, HOLDLOCK)
                  WHERE l.empresa_id = f.empresa_id AND l.result_file_id = f.id)
              AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link l WITH (UPDLOCK, HOLDLOCK)
                  WHERE l.empresa_id = f.empresa_id AND l.production_record_id = p.id)
              AND NOT EXISTS (SELECT 1 FROM dbo.production_record existing
                  WHERE existing.empresa_id = f.empresa_id
                  AND existing.id COLLATE Latin1_General_100_CI_AS = TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS)
            """;
        var affected = await db.Database.ExecuteSqlRawAsync(sql,
        [
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@fileId", SqlDbType.Int) { Value = fileId },
            new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = recordId },
            new SqlParameter("@userId", SqlDbType.Int) { Value = userId }
        ], cancellationToken);
        return affected == 1;
    }

    public async Task<bool> ApproveDpiOverrideAsync(int fileId, string recordId, int userId, string reason,
        DateTimeOffset approvedAt, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return false;
        if (!db.Database.IsRelational())
            return await SetDpiOverrideInMemoryAsync(fileId, recordId, userId, approvedAt, reason, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var recordExists = await db.Entries.AnyAsync(record => record.Id == recordId, cancellationToken);
        var file = await db.AuditResultFiles.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == fileId, cancellationToken);
        if (!recordExists || file is null) return false;
        var isLinked = await db.Database.SqlQueryRaw<int>($"""
            SELECT COUNT(*) AS Value
            FROM dbo.result_file f
            {AuditFileKeySql}
            LEFT JOIN dbo.production_file_link link ON link.empresa_id = f.empresa_id AND link.result_file_id = f.id
            WHERE f.empresa_id = @empresaId AND f.id = @fileId AND
                (link.production_record_id = @recordId OR
                 (link.result_file_id IS NULL AND f.result_id = @resultId
                  AND TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = @recordId COLLATE Latin1_General_100_CI_AS))
            """,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@fileId", SqlDbType.Int) { Value = fileId },
            new SqlParameter("@resultId", SqlDbType.Int) { Value = file.ResultId },
            new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = recordId })
            .SingleAsync(cancellationToken);
        if (isLinked == 0) return false;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.result_file SET dpi_approved_by_user_id = {userId}, dpi_approved_at_utc = {approvedAt},
                dpi_approval_reason = {reason}
            WHERE empresa_id = {db.CurrentEmpresaId} AND id = {fileId}
            """, cancellationToken);
        var username = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
            .Select(user => user.Username).SingleAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                event_source, result_id, result_file_id, empresa_id, box_code, production_record_id)
            SELECT {approvedAt.UtcDateTime}, {userId}, {username}, 'DPI_OVERRIDE_APPROVED', {recordId}, 200,
                'HTTP', f.result_id, f.id, {db.CurrentEmpresaId}, TRIM(p.processing_box), {recordId}
            FROM dbo.result_file f
            JOIN dbo.production_record p ON p.empresa_id = f.empresa_id AND p.id = {recordId}
            WHERE f.empresa_id = {db.CurrentEmpresaId} AND f.id = {fileId}
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> RevokeDpiOverrideAsync(int fileId, string recordId, int userId,
        DateTimeOffset revokedAt, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return false;
        if (!db.Database.IsRelational())
            return await SetDpiOverrideInMemoryAsync(fileId, recordId, null, null, null, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var username = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
            .Select(user => user.Username).SingleOrDefaultAsync(cancellationToken);
        var file = await db.AuditResultFiles.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == fileId, cancellationToken);
        if (username is null || file is null) return false;
        var isLinked = await db.Database.SqlQueryRaw<int>($"""
            SELECT COUNT(*) AS Value
            FROM dbo.result_file f
            {AuditFileKeySql}
            LEFT JOIN dbo.production_file_link link ON link.empresa_id = f.empresa_id AND link.result_file_id = f.id
            WHERE f.empresa_id = @empresaId AND f.id = @fileId AND
                (link.production_record_id = @recordId OR
                 (link.result_file_id IS NULL AND f.result_id = @resultId
                  AND TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS = @recordId COLLATE Latin1_General_100_CI_AS))
            """,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@fileId", SqlDbType.Int) { Value = fileId },
            new SqlParameter("@resultId", SqlDbType.Int) { Value = file.ResultId },
            new SqlParameter("@recordId", SqlDbType.NVarChar, 250) { Value = recordId })
            .SingleAsync(cancellationToken);
        if (isLinked == 0) return false;
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE f SET dpi_approved_by_user_id = NULL, dpi_approved_at_utc = NULL, dpi_approval_reason = NULL
            FROM dbo.result_file f
            WHERE f.empresa_id = {db.CurrentEmpresaId} AND f.id = {fileId}
              AND f.dpi_approved_by_user_id IS NOT NULL
            """, cancellationToken);
        if (updated == 0) return false;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.activity_event(occurred_at, actor_id, actor_name, action, target_id, http_status,
                event_source, result_id, result_file_id, empresa_id, box_code, production_record_id)
            SELECT {revokedAt.UtcDateTime}, {userId}, {username}, 'DPI_OVERRIDE_REVOKED', {recordId}, 200,
                'HTTP', f.result_id, f.id, {db.CurrentEmpresaId}, TRIM(p.processing_box), {recordId}
            FROM dbo.result_file f
            JOIN dbo.production_record p ON p.empresa_id = f.empresa_id AND p.id = {recordId}
            WHERE f.empresa_id = {db.CurrentEmpresaId} AND f.id = {fileId}
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>Non-relational twin of the DPI override approve/revoke (no activity_event table there).</summary>
    private async Task<bool> SetDpiOverrideInMemoryAsync(int fileId, string recordId, int? userId,
        DateTimeOffset? at, string? reason, CancellationToken cancellationToken)
    {
        var record = await db.Entries.AsNoTracking().Include(entry => entry.Evidence)
            .SingleOrDefaultAsync(entry => entry.Id == recordId, cancellationToken);
        var file = await db.AuditResultFiles.SingleOrDefaultAsync(candidate => candidate.Id == fileId, cancellationToken);
        if (record is null || file is null) return false;
        var linked = await GetQualityFilesForEntryAsync(record, cancellationToken);
        if (linked.All(candidate => candidate.Id != fileId)) return false;
        if (userId is null && file.DpiApprovedByUserId is null) return false;
        file.DpiApprovedByUserId = userId;
        file.DpiApprovedAtUtc = at;
        file.DpiApprovalReason = reason;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<UnlinkedAuditFilePage> GetUnlinkedAuditFilesAsync(int? owner, string? query, int page,
        CancellationToken cancellationToken)
    {
        const int pageSize = 25;
        if (db.CurrentEmpresaId <= 0) return new([], page, pageSize, 0);
        var sql = $$"""
            SELECT f.id AS FileId, f.result_id AS ResultId, f.filename AS FileName,
                   r.collection_id AS CollectionId, f.pages AS Pages, f.created_at AS CreatedAt, COUNT(*) OVER() AS TotalCount
            FROM dbo.result_file f
            JOIN dbo.[result] r ON r.empresa_id = f.empresa_id AND r.id = f.result_id AND r.deleted_at IS NULL
            {{AuditFileKeySql}}
            WHERE f.empresa_id = @empresaId AND (@owner IS NULL OR r.user_id = @owner)
              AND (@query IS NULL OR CHARINDEX(@query, f.filename) > 0 OR CHARINDEX(@query, r.collection_id) > 0)
              AND NOT EXISTS (SELECT 1 FROM dbo.production_file_link l
                             WHERE l.empresa_id = f.empresa_id AND l.result_file_id = f.id)
              AND NOT EXISTS (
                  SELECT 1 FROM dbo.production_record p WHERE p.empresa_id = f.empresa_id
                    AND p.id COLLATE Latin1_General_100_CI_AS = TRIM(fileKey.Value) COLLATE Latin1_General_100_CI_AS
              )
            ORDER BY f.created_at DESC, f.id DESC
            OFFSET @offset ROWS FETCH NEXT 25 ROWS ONLY
            """;
        var items = await db.Database.SqlQueryRaw<UnlinkedAuditFile>(sql,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@owner", SqlDbType.Int) { Value = (object?)owner ?? DBNull.Value },
            new SqlParameter("@query", SqlDbType.NVarChar, 250) { Value = string.IsNullOrEmpty(query) ? DBNull.Value : query },
            new SqlParameter("@offset", SqlDbType.Int) { Value = (page - 1) * pageSize })
            .ToListAsync(cancellationToken);
        return new(items, page, pageSize, items.FirstOrDefault()?.TotalCount ?? 0);
    }

    public async Task<AuditResultsDashboard> GetAuditResultsDashboardAsync(
        IReadOnlyCollection<int> visibleUserIds, int? selectedUserId, DateOnly? from, DateOnly? to,
        string? collectionId, CancellationToken cancellationToken)
    {
        var results = db.AuditResults.AsNoTracking()
            .Where(result => result.DeletedAt == null && visibleUserIds.Contains(result.UserId));
        if (selectedUserId is int userId) results = results.Where(result => result.UserId == userId);
        if (from is DateOnly start) results = results.Where(result => result.CreatedAt >= start.ToDateTime(TimeOnly.MinValue));
        if (to is DateOnly end) results = results.Where(result => result.CreatedAt < end.AddDays(1).ToDateTime(TimeOnly.MinValue));
        if (!string.IsNullOrWhiteSpace(collectionId)) results = results.Where(result => result.CollectionId.Contains(collectionId));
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
        var activeCollections = latestStatuses.Count(status => status.Status != "FAILED" && status.Status != "COMPLETED");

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

        return new AuditResultsDashboard(collections, activeCollections, files, filesProcessed, items, itemsProcessed,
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
