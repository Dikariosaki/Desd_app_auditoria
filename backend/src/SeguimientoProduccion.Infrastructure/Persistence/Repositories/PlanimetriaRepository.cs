using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

/// <summary>dbo.planimetria (18_planimetria.sql) y las cajas que llegan en cargas sin estar en el inventario.</summary>
public sealed class PlanimetriaRepository(ProductionDbContext db, TimeProvider clock) : IPlanimetriaRepository
{
    private const int InsertChunk = 500;
    private const string Ci = "COLLATE Latin1_General_100_CI_AS";
    /// <summary>Una caja sin anexos todavía no está «en el inventario»: se puede seguir asociando.</summary>
    private const string HasRecords = "EXISTS (SELECT 1 FROM dbo.production_record pr WHERE pr.box_id = b.id)";

    /// <summary>Código de caja de la carpeta de un archivo cargado; algunas cargas traen el prefijo «CAJA » (CAJA I2204 = I2204).</summary>
    private const string FolderCode = """
        CASE WHEN TRIM(CONVERT(nvarchar(50), f.carpeta)) LIKE N'CAJA %'
             THEN TRIM(SUBSTRING(TRIM(CONVERT(nvarchar(50), f.carpeta)), 6, 50))
             ELSE TRIM(CONVERT(nvarchar(50), f.carpeta)) END
        """;

    private SqlParameter Empresa => new("@empresaId", SqlDbType.Int) { Value = db.CurrentEmpresaId };

    public async Task<PlanimetriaPage> ListAsync(string? query, int page, int pageSize, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0) return new([], page, pageSize, 0, 0);
        var like = string.IsNullOrWhiteSpace(query) ? null : "%" + EscapeLike(query) + "%";
        SqlParameter Like() => new("@like", SqlDbType.NVarChar, 120) { Value = (object?)like ?? DBNull.Value };
        var items = await db.Database.SqlQueryRaw<PlanimetriaRow>($"""
            SELECT p.id AS Id, p.pys_box AS PysBox, p.archivo_central AS CentralArchive,
                   CAST(CASE WHEN b.id IS NULL THEN 0 ELSE 1 END AS bit) AS InInventory
            FROM dbo.planimetria p
            LEFT JOIN dbo.production_box b ON b.empresa_id = p.empresa_id AND b.codigo {Ci} = p.archivo_central AND {HasRecords}
            WHERE p.empresa_id = @empresaId
              AND (@like IS NULL OR p.archivo_central LIKE @like ESCAPE '\' OR p.pys_box LIKE @like ESCAPE '\')
            ORDER BY p.archivo_central
            OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY
            """, Empresa, Like(), new SqlParameter("@offset", (page - 1) * pageSize), new SqlParameter("@size", pageSize))
            .ToListAsync(cancellationToken);
        var totals = (await db.Database.SqlQueryRaw<PlanimetriaTotals>($"""
            SELECT COUNT(*) AS Total, COALESCE(SUM(CASE WHEN b.id IS NULL THEN 0 ELSE 1 END), 0) AS InInventory
            FROM dbo.planimetria p
            LEFT JOIN dbo.production_box b ON b.empresa_id = p.empresa_id AND b.codigo {Ci} = p.archivo_central AND {HasRecords}
            WHERE p.empresa_id = @empresaId
            """, Empresa).ToListAsync(cancellationToken)).Single();
        return new(items, page, pageSize, totals.Total, totals.InInventory);
    }

    public async Task<IReadOnlyList<PlanimetriaPair>> GetPairsAsync(CancellationToken cancellationToken) =>
        db.CurrentEmpresaId <= 0 ? [] : await db.Database.SqlQueryRaw<PlanimetriaPair>(
            "SELECT pys_box AS PysBox, archivo_central AS CentralArchive FROM dbo.planimetria WHERE empresa_id = @empresaId",
            Empresa).ToListAsync(cancellationToken);

    public async Task<PlanimetriaPair?> FindByCentralAsync(string centralArchive, CancellationToken cancellationToken) =>
        db.CurrentEmpresaId <= 0 ? null : (await db.Database.SqlQueryRaw<PlanimetriaPair>($"""
            SELECT pys_box AS PysBox, archivo_central AS CentralArchive FROM dbo.planimetria
            WHERE empresa_id = @empresaId AND archivo_central = @code
            """, Empresa, new SqlParameter("@code", SqlDbType.NVarChar, 50) { Value = centralArchive })
            .ToListAsync(cancellationToken)).FirstOrDefault();

    public async Task AddAsync(IReadOnlyList<PlanimetriaPair> pairs, int userId, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0 || pairs.Count == 0) return;
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        foreach (var chunk in pairs.Chunk(InsertChunk))
        {
            var values = string.Join(",", chunk.Select((_, index) => $"(@empresaId, @pys{index}, @central{index}, @userId)"));
            var parameters = new List<SqlParameter> { Empresa, new("@userId", SqlDbType.Int) { Value = userId } };
            for (var index = 0; index < chunk.Length; index++)
            {
                parameters.Add(new SqlParameter($"@pys{index}", SqlDbType.NVarChar, 50) { Value = chunk[index].PysBox });
                parameters.Add(new SqlParameter($"@central{index}", SqlDbType.NVarChar, 50) { Value = chunk[index].CentralArchive });
            }
            await db.Database.ExecuteSqlRawAsync(
                $"INSERT dbo.planimetria (empresa_id, pys_box, archivo_central, created_by_user_id) VALUES {values}",
                parameters, cancellationToken);
        }
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PendingBox>> GetPendingBoxesAsync(CancellationToken cancellationToken) =>
        db.CurrentEmpresaId <= 0 ? [] : await db.Database.SqlQueryRaw<PendingBox>($"""
            SELECT c.Code, MAX(p.pys_box) AS PysBox, CAST(MAX(CASE WHEN p.id IS NULL THEN 0 ELSE 1 END) AS bit) AS InPlanimetria,
                   COUNT(*) AS Files
            FROM (SELECT f.empresa_id, {FolderCode} {Ci} AS Code
                  FROM dbo.result_file_vigente f
                  JOIN dbo.[result] r ON r.id = f.result_id AND r.deleted_at IS NULL
                  WHERE f.empresa_id = @empresaId AND NULLIF({FolderCode}, N'') IS NOT NULL) c
            LEFT JOIN dbo.production_box b ON b.empresa_id = c.empresa_id AND b.codigo {Ci} = c.Code AND {HasRecords}
            LEFT JOIN dbo.planimetria p ON p.empresa_id = c.empresa_id AND p.archivo_central = c.Code
            WHERE b.id IS NULL
            GROUP BY c.Code
            ORDER BY CAST(MAX(CASE WHEN p.id IS NULL THEN 0 ELSE 1 END) AS bit) DESC, c.Code
            """, Empresa).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> GetBoxFileNamesAsync(string code, CancellationToken cancellationToken) =>
        db.CurrentEmpresaId <= 0 ? [] : await db.Database.SqlQueryRaw<string>($"""
            SELECT CONVERT(nvarchar(500), f.filename) AS Value
            FROM dbo.result_file_vigente f
            JOIN dbo.[result] r ON r.id = f.result_id AND r.deleted_at IS NULL
            WHERE f.empresa_id = @empresaId AND {FolderCode} {Ci} = @code
            """, Empresa, new SqlParameter("@code", SqlDbType.NVarChar, 50) { Value = code }).ToListAsync(cancellationToken);

    public async Task<bool> BoxExistsAsync(string code, CancellationToken cancellationToken) =>
        db.CurrentEmpresaId > 0 && await db.Entries.AsNoTracking().AnyAsync(entry => entry.Box!.Code == code, cancellationToken);

    public async Task CreateBoxAsync(PlanimetriaPair pair, CancellationToken cancellationToken)
    {
        if (db.CurrentEmpresaId <= 0 || await db.Boxes.AnyAsync(box => box.Code == pair.CentralArchive, cancellationToken)) return;
        db.Boxes.Add(new ProductionBox { Code = pair.CentralArchive, PysBox = pair.PysBox });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, BoxLeaderOutcome>> AssignLeadersAsync(IReadOnlyList<BoxLeader> leaders,
        int userId, CancellationToken cancellationToken)
    {
        var outcomes = new Dictionary<string, BoxLeaderOutcome>(StringComparer.OrdinalIgnoreCase);
        if (db.CurrentEmpresaId <= 0 || leaders.Count == 0) return outcomes;
        // La planimetría completa (miles de filas) no cabe en los 30 s por defecto.
        if (db.Database.IsRelational()) db.Database.SetCommandTimeout(TimeSpan.FromMinutes(3));
        var coordinators = await db.CoordinatorsByLeaderAsync(cancellationToken);
        var storedBoxes = new List<ProductionBox>();
        var storedRecords = new List<ProductionEntry>();
        foreach (var codes in leaders.Select(item => item.CentralArchive).Chunk(1000))
        {
            storedBoxes.AddRange(await db.Boxes.Where(box => codes.Contains(box.Code)).ToListAsync(cancellationToken));
            storedRecords.AddRange(await db.Entries.Where(entry => codes.Contains(entry.Box!.Code)).ToListAsync(cancellationToken));
        }
        var boxes = storedBoxes
            .GroupBy(box => box.Code.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var records = storedRecords
            .ToLookup(entry => entry.ProcessingBox.Trim(), StringComparer.OrdinalIgnoreCase);
        var now = clock.GetUtcNow();
        var created = false;
        var coordinated = new List<(ProductionBox Box, int CoordinatorId)>();

        foreach (var item in leaders)
        {
            if (!boxes.TryGetValue(item.CentralArchive, out var box))
            {
                box = new ProductionBox { Code = item.CentralArchive, PysBox = item.PysBox };
                boxes[item.CentralArchive] = box;
                db.Boxes.Add(box);
                created = true;
            }
            int? coordinatorId = coordinators.TryGetValue(item.Leader.ToUpperInvariant(), out var found) ? found : null;
            var changed = false;
            var otherLeader = false;
            var otherCoordinator = false;

            if (box.LeaderName.Trim().Length == 0) { box.LeaderName = item.Leader; changed = true; }
            else otherLeader = !box.LeaderName.Trim().Equals(item.Leader, StringComparison.OrdinalIgnoreCase);
            if (coordinatorId is int boxCoordinator)
            {
                if (box.CoordinatorUserId is null)
                {
                    box.CoordinatorUserId = boxCoordinator;
                    box.CoordinatorAssignedAt = now;
                    coordinated.Add((box, boxCoordinator));
                    changed = true;
                }
                else otherCoordinator = box.CoordinatorUserId != boxCoordinator;
            }
            foreach (var entry in records[item.CentralArchive])
            {
                if (entry.LeaderName.Trim().Length == 0) { entry.LeaderName = item.Leader; changed = true; }
                else otherLeader |= !entry.LeaderName.Trim().Equals(item.Leader, StringComparison.OrdinalIgnoreCase);
                if (coordinatorId is not int coordinator) continue;
                if (entry.CoordinatorUserId is null)
                {
                    entry.CoordinatorUserId = coordinator;
                    entry.CoordinatorAssignedAt = now;
                    entry.CoordinatorAssignedByUserId = userId;
                    changed = true;
                }
                else otherCoordinator |= entry.CoordinatorUserId != coordinator;
            }

            var notes = new List<string>();
            if (otherLeader) notes.Add("ya tenía otro líder y se conservó");
            if (otherCoordinator) notes.Add("ya tenía otro líder operativo y se conservó");
            if (coordinatorId is null)
                notes.Add($"«{item.Leader}» no tiene cuenta de líder operativo (créala en «Referencias de líderes del Excel»); solo se guardó como texto");
            outcomes[item.CentralArchive] = new(changed,
                notes.Count == 0 ? null : $"Caja {item.CentralArchive}: {string.Join("; ", notes)}.");
        }

        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            db.Events.AddRange(coordinated.Select(item => ProductionEvents.ForAction(ProductionEventActions.CoordinatorAssigned,
                userId, now, boxId: item.Box.Id, targetUserId: item.CoordinatorId)));
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return leaders.ToDictionary(item => item.CentralArchive, item => new BoxLeaderOutcome(false,
                $"Caja {item.CentralArchive}: cambió mientras se guardaba; vuelve a cargar el archivo."), StringComparer.OrdinalIgnoreCase);
        }
        // Los PDF que llegaron antes de existir la caja se vinculan a ella y crean sus expedientes.
        if (created) await WorkStateSync.RunAsync(db, cancellationToken, relink: true);
        return outcomes;
    }

    private static string EscapeLike(string value) =>
        value.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
}
