using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class CoordinatorRepository(ProductionDbContext db) : ICoordinatorRepository
{
    private readonly CoordinatorData coordinatorData = new(db);

    public async Task<CoordinatorDashboardMetrics> GetCoordinatorDashboardAsync(int? coordinatorUserId, int? assignedUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            var records = await coordinatorData.GetKpiRecordsAsync(coordinatorUserId, assignedUserId, fromUtc, toUtc, false, cancellationToken);
            var files = await coordinatorData.GetRecordFileLinksAsync(records.Select(item => (item.Record.RecordId, item.Code, item.ResultId)).ToArray(),
                cancellationToken);
            List<string> catalog;
            if (coordinatorUserId is null && assignedUserId is null)
                catalog = await db.Set<PlanimetriaBox>().AsNoTracking()
                    .Where(box => box.EmpresaId == db.CurrentEmpresaId)
                    .Select(box => box.CentralArchive)
                    .ToListAsync(cancellationToken);
            else
            {
                // Con filtro solo cuentan las cajas propias: con expedientes y sin anexos.
                var empty = db.EmptyBoxes().AsNoTracking();
                if (coordinatorUserId is int owner) empty = empty.Where(box => box.CoordinatorUserId == owner);
                if (assignedUserId is int selected) empty = empty.Where(box => box.AssignedUserId == selected);
                if (fromUtc is not null) empty = empty.Where(box => box.AssignedAt >= fromUtc);
                if (toUtc is not null) empty = empty.Where(box => box.AssignedAt < toUtc);
                catalog = records.Select(item => item.Record.BoxCode)
                    .Concat(await empty.Select(box => box.Code).ToListAsync(cancellationToken))
                    .Select(code => code.Trim()).Where(code => code.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            return ProductionKpis.BuildCoordinatorMetrics(records.Select(item => item.Record).ToArray(), files, catalog);
        }
        var sql = $"""
            SET NOCOUNT ON;
            SELECT RecordId, ResultId, [Status]
            INTO #CoordinatorEvidence
            FROM dbo.production_load_evidence
            WHERE EmpresaId = @empresaId;
            CREATE UNIQUE CLUSTERED INDEX IX_CoordinatorEvidence ON #CoordinatorEvidence (RecordId);
            -- Solo archivos de cargas que son evidencia de algún expediente o vinculados a uno (no todo el histórico).
            SELECT f.empresa_id AS EmpresaId, f.id AS FileId, f.result_id AS ResultId,
                   TRY_CONVERT(bigint, f.pages) AS Pages, fileKey.Value AS RecordKey, f.carpeta
            INTO #CoordinatorFiles
            FROM dbo.result_file_vigente f
            {AuditFileKeys.Sql}
            WHERE f.empresa_id = @empresaId
              AND (f.result_id IN (SELECT ResultId FROM #CoordinatorEvidence)
                   OR EXISTS (SELECT 1 FROM dbo.production_file_link l WHERE l.result_file_id = f.id AND l.record_id IS NOT NULL));
            CREATE INDEX IX_CoordinatorFiles_Record ON #CoordinatorFiles(empresaId, ResultId, RecordKey) INCLUDE(FileId, Pages);
            CREATE UNIQUE INDEX IX_CoordinatorFiles_File ON #CoordinatorFiles(FileId);
            SELECT p.empresa_id, p.id AS RecordPk, p.codigo AS id, TRIM(b.codigo) AS BoxCode, p.assigned_user_id,
                   p.work_completed_at, e.ResultId, e.[Status] AS ExternalStatus,
                   -- Completado = el trabajo del usuario terminó O la carga del expediente está COMPLETED (aunque no tenga usuario asignado).
                   CAST(CASE WHEN p.work_completed_at IS NOT NULL OR e.[Status] = N'COMPLETED' THEN 1 ELSE 0 END AS int) AS Done
            INTO #CoordinatorRecords
            FROM dbo.production_record p
            JOIN dbo.production_box b ON b.id = p.box_id
            LEFT JOIN #CoordinatorEvidence e ON e.RecordId = p.id
            WHERE p.empresa_id = @empresaId
              AND (@assignedUserId IS NULL OR p.assigned_user_id = @assignedUserId)
              AND (@fromUtc IS NULL OR p.assigned_at >= @fromUtc)
              AND (@toUtc IS NULL OR p.assigned_at < @toUtc)
              AND (@coordinatorUserId IS NULL OR p.coordinator_user_id = @coordinatorUserId);
            CREATE INDEX IX_CoordinatorRecords_Id ON #CoordinatorRecords(empresa_id, id);
            SELECT record.id AS RecordId, record.BoxCode, record.Done,
                   record.ExternalStatus, coordinatorFile.FileId, coordinatorFile.Pages
            INTO #CoordinatorFileRows
            FROM #CoordinatorRecords record
            JOIN dbo.production_file_link link ON link.record_id = record.RecordPk
            JOIN #CoordinatorFiles coordinatorFile ON coordinatorFile.EmpresaId = record.empresa_id
                AND coordinatorFile.FileId = link.result_file_id
            WHERE {LinkedFileScope.Matches("coordinatorFile", "link", "record.BoxCode")}
            UNION ALL
            SELECT record.id, record.BoxCode, record.Done, record.ExternalStatus,
                   coordinatorFile.FileId, coordinatorFile.Pages
            FROM #CoordinatorRecords record
            JOIN #CoordinatorFiles coordinatorFile ON coordinatorFile.EmpresaId = record.empresa_id
                AND coordinatorFile.ResultId = record.ResultId
                AND coordinatorFile.RecordKey COLLATE Latin1_General_100_CI_AS = record.id COLLATE Latin1_General_100_CI_AS
            WHERE NOT EXISTS (SELECT 1 FROM dbo.production_file_link link
                WHERE link.result_file_id = coordinatorFile.FileId);
            SELECT FileId, MAX(Pages) AS Pages,
                   MAX(Done) AS Processed,
                   MAX(CASE WHEN ExternalStatus = N'COMPLETED' THEN 1 ELSE 0 END) AS ExternallyCompleted
            INTO #CoordinatorUniqueFiles FROM #CoordinatorFileRows GROUP BY FileId;
            -- Caja realizada: algún expediente terminado y ninguno con carga sin terminar (el que no tiene archivo no la bloquea).
            SELECT BoxCode, CASE WHEN MAX(Done) = 1 AND MAX(CASE WHEN Done = 0 AND ExternalStatus IS NOT NULL THEN 1 ELSE 0 END) = 0
                                 THEN 0 ELSE 1 END AS HasPending
            INTO #CoordinatorBoxStates FROM #CoordinatorRecords
            WHERE BoxCode <> N'' GROUP BY BoxCode;
            -- Sin filtros cuenta toda la planimetría (administrador); con líder o digitalizador, solo sus cajas.
            CREATE TABLE #CoordinatorCatalog (BoxCode nvarchar(50) COLLATE Latin1_General_100_CI_AS NOT NULL);
            IF @coordinatorUserId IS NULL AND @assignedUserId IS NULL
                INSERT #CoordinatorCatalog SELECT TRIM(archivo_central) COLLATE Latin1_General_100_CI_AS
                FROM dbo.planimetria WHERE empresa_id = @empresaId;
            ELSE
                INSERT #CoordinatorCatalog
                SELECT BoxCode COLLATE Latin1_General_100_CI_AS FROM #CoordinatorBoxStates
                UNION
                SELECT TRIM(b.codigo) COLLATE Latin1_General_100_CI_AS FROM dbo.production_box b
                WHERE b.empresa_id = @empresaId AND TRIM(b.codigo) <> N''
                  AND NOT EXISTS (SELECT 1 FROM dbo.production_record r WHERE r.box_id = b.id)
                  AND (@coordinatorUserId IS NULL OR b.coordinator_user_id = @coordinatorUserId)
                  AND (@assignedUserId IS NULL OR b.assigned_user_id = @assignedUserId)
                  AND (@fromUtc IS NULL OR b.assigned_at >= @fromUtc)
                  AND (@toUtc IS NULL OR b.assigned_at < @toUtc);
            WITH CompletedCatalogCodes AS (
                SELECT DISTINCT BoxCode COLLATE Latin1_General_100_CI_AS AS BoxCode
                FROM #CoordinatorBoxStates
                WHERE HasPending = 0
            )
            SELECT COUNT(*) AS TotalBoxes,
                   (SELECT COUNT(*) FROM #CoordinatorBoxStates WHERE HasPending = 0) AS CompletedBoxes,
                   COUNT(*) - COUNT(completed.BoxCode) AS PendingBoxes,
                   (SELECT COUNT(*) FROM #CoordinatorUniqueFiles) AS TotalFiles,
                   (SELECT COUNT(*) FROM #CoordinatorUniqueFiles WHERE Processed = 1) AS ProcessedFiles,
                   (SELECT COUNT(*) FROM #CoordinatorUniqueFiles WHERE Processed = 0) AS PendingFiles,
                   COALESCE((SELECT SUM(Pages) FROM #CoordinatorUniqueFiles WHERE Processed = 1), 0) AS ProcessedPages,
                   COALESCE((SELECT SUM(Pages) FROM #CoordinatorUniqueFiles), 0) AS TotalPages,
                   (SELECT COUNT(*) FROM #CoordinatorUniqueFiles WHERE ExternallyCompleted = 1) AS ExternallyCompletedFiles,
                   (SELECT COUNT(*) FROM #CoordinatorRecords WHERE BoxCode <> N'') AS TotalRecords,
                   (SELECT COUNT(*) FROM #CoordinatorRecords WHERE BoxCode <> N'' AND ExternalStatus = N'COMPLETED') AS ProcessedRecords,
                   (SELECT COUNT(*) FROM #CoordinatorRecords WHERE BoxCode <> N'' AND COALESCE(ExternalStatus, N'') <> N'COMPLETED') AS PendingRecords,
                   COALESCE((SELECT SUM(Pages) FROM #CoordinatorUniqueFiles WHERE ExternallyCompleted = 1), 0) AS ExternalProcessedPages
            FROM #CoordinatorCatalog AS catalogo
            LEFT JOIN CompletedCatalogCodes completed ON completed.BoxCode = catalogo.BoxCode;
            DROP TABLE #CoordinatorEvidence, #CoordinatorFiles, #CoordinatorRecords, #CoordinatorFileRows, #CoordinatorUniqueFiles, #CoordinatorBoxStates, #CoordinatorCatalog;
            """;
        var rows = await db.Database.SqlQueryRaw<CoordinatorDashboardMetrics>(sql,
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@coordinatorUserId", SqlDbType.Int) { Value = coordinatorUserId is int coordinator ? coordinator : DBNull.Value },
            new SqlParameter("@assignedUserId", SqlDbType.Int) { Value = assignedUserId is int assigned ? assigned : DBNull.Value },
            new SqlParameter("@fromUtc", SqlDbType.DateTimeOffset) { Value = fromUtc is DateTimeOffset from ? from : DBNull.Value },
            new SqlParameter("@toUtc", SqlDbType.DateTimeOffset) { Value = toUtc is DateTimeOffset to ? to : DBNull.Value })
            .ToListAsync(cancellationToken);
        return rows.Single();
    }

    public async Task<IReadOnlyList<LeaderSummaryRow>> GetLeaderSummaryAsync(DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational() || db.CurrentEmpresaId <= 0) return [];
        return await db.Database.SqlQueryRaw<LeaderSummaryRow>(
            "EXEC dbo.sp_resumen_lideres_operativos @EmpresaId = @empresaId, @DesdeUtc = @fromUtc, @HastaUtc = @toUtc",
            new SqlParameter("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId },
            new SqlParameter("@fromUtc", SqlDbType.DateTimeOffset) { Value = fromUtc is DateTimeOffset from ? from : DBNull.Value },
            new SqlParameter("@toUtc", SqlDbType.DateTimeOffset) { Value = toUtc is DateTimeOffset to ? to : DBNull.Value })
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CoordinatorAnalystLoad>> GetCoordinatorAnalystsAsync(int? coordinatorUserId,
        DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        var records = await coordinatorData.GetKpiRecordsAsync(coordinatorUserId, null, fromUtc, toUtc, true, cancellationToken);
        if (records.Count == 0) return [];
        var files = await coordinatorData.GetRecordFileLinksAsync(records.Select(item => (item.Record.RecordId, item.Code, item.ResultId)).ToArray(),
            cancellationToken);
        var userIds = records.Select(item => item.Record.AssignedUserId!.Value).Distinct().ToArray();
        var usernames = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(user => userIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.DisplayName, cancellationToken);
        return ProductionKpis.BuildAnalystLoads(records.Select(item => item.Record).ToArray(), files, usernames);
    }

    public async Task<IReadOnlyList<CoordinatorBoxSummary>> GetCoordinatorBoxesAsync(int? coordinatorUserId,
        int? assignedUserId, string assignmentState, string? query, DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        CancellationToken cancellationToken, bool pendingOnly = false)
    {
        var records = db.Entries.AsNoTracking();
        if (coordinatorUserId is int coordinator) records = records.Where(entry => entry.CoordinatorUserId == coordinator);
        if (assignedUserId is int userId) records = records.Where(entry => entry.AssignedUserId == userId);
        if (pendingOnly) records = records.Where(entry => entry.WorkCompletedAt == null && (entry.Evidence == null || entry.Evidence.Status != "COMPLETED"));
        if (assignmentState == "assigned") records = records.Where(entry => entry.AssignedUserId != null);
        else if (assignmentState == "unassigned") records = records.Where(entry => entry.AssignedUserId == null);
        if (!string.IsNullOrWhiteSpace(query)) records = records.Where(entry => entry.Box!.Code.Contains(query));
        if (fromUtc is not null) records = records.Where(entry => entry.AssignedAt >= fromUtc);
        if (toUtc is not null) records = records.Where(entry => entry.AssignedAt < toUtc);
        var rows = await records.Where(entry => entry.Box!.Code.Trim() != "")
            .Select(entry => new { ProcessingBox = entry.Box!.Code, entry.AssignedUserId, entry.AssignedAt, entry.LeaderName,
                entry.WorkOpenedAt, entry.WorkStartedAt,
                // Completado = trabajo terminado o carga COMPLETED, tenga o no usuario asignado.
                WorkCompletedAt = entry.WorkCompletedAt ?? (entry.Evidence != null && entry.Evidence.Status == "COMPLETED"
                    ? entry.Evidence.RecordedAt : (DateTimeOffset?)null) })
            .ToListAsync(cancellationToken);
        // Cajas sin anexos del líder operativo: no aparecen en «Mi trabajo» (pendingOnly) ni suman expedientes.
        var emptyRows = new List<ProductionBox>();
        if (coordinatorUserId is int owner && !pendingOnly)
        {
            var empty = db.EmptyBoxes().AsNoTracking().Where(box => box.CoordinatorUserId == owner);
            if (assignedUserId is int selected) empty = empty.Where(box => box.AssignedUserId == selected);
            if (assignmentState == "assigned") empty = empty.Where(box => box.AssignedUserId != null);
            else if (assignmentState == "unassigned") empty = empty.Where(box => box.AssignedUserId == null);
            if (!string.IsNullOrWhiteSpace(query)) empty = empty.Where(box => box.Code.Contains(query));
            if (fromUtc is not null) empty = empty.Where(box => box.AssignedAt >= fromUtc);
            if (toUtc is not null) empty = empty.Where(box => box.AssignedAt < toUtc);
            emptyRows = await empty.ToListAsync(cancellationToken);
        }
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
            }).Concat(emptyRows.Select(box => new CoordinatorBoxSummary(box.Code.Trim(), 0, 0, 0, 0,
                box.AssignedUserId is int assignee ? [assignee] : [],
                box.LeaderName.Trim().Length > 0 ? [box.LeaderName.Trim()] : [],
                box.AssignedAt, null, null, null, "empty"))).OrderBy(box => box.State == "completed" ? 2 : box.State == "in-progress" ? 1 : 0)
            .ThenBy(box => box.BoxCode, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<IReadOnlyList<CoordinatorRecordRow>> GetCoordinatorRecordsAsync(int coordinatorUserId,
        CancellationToken cancellationToken)
    {
        var rows = await db.Entries.AsNoTracking().Where(entry => entry.CoordinatorUserId == coordinatorUserId)
            .Select(entry => new { Box = entry.Box!.Code, Id = entry.Id, entry.AssignedUserId })
            .ToListAsync(cancellationToken);
        // Las cajas sin anexos salen con el ID vacío: en el Excel se asignan completas.
        rows.AddRange((await db.EmptyBoxes().AsNoTracking().Where(box => box.CoordinatorUserId == coordinatorUserId)
            .ToListAsync(cancellationToken)).Select(box => new { Box = box.Code, Id = "", box.AssignedUserId }));
        var userIds = rows.Where(row => row.AssignedUserId != null).Select(row => row.AssignedUserId!.Value).Distinct().ToArray();
        var names = userIds.Length == 0 ? [] : await db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(user => userIds.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => user.DisplayName, cancellationToken);
        return rows.OrderBy(row => row.Box, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Id, StringComparer.OrdinalIgnoreCase)
            .Select(row => new CoordinatorRecordRow(row.Box.Trim(), row.Id,
                row.AssignedUserId is int id ? names.GetValueOrDefault(id) : null)).ToArray();
    }
}
