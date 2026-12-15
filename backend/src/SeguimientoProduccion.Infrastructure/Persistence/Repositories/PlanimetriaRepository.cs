using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Infrastructure.Persistence;

/// <summary>dbo.planimetria (18_planimetria.sql) y las cajas que llegan en cargas sin estar en el inventario.</summary>
public sealed class PlanimetriaRepository(ProductionDbContext db) : IPlanimetriaRepository
{
    private const int InsertChunk = 500;
    private const string Ci = "COLLATE Latin1_General_100_CI_AS";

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
            LEFT JOIN dbo.production_box b ON b.empresa_id = p.empresa_id AND b.codigo {Ci} = p.archivo_central
            WHERE p.empresa_id = @empresaId
              AND (@like IS NULL OR p.archivo_central LIKE @like ESCAPE '\' OR p.pys_box LIKE @like ESCAPE '\')
            ORDER BY p.archivo_central
            OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY
            """, Empresa, Like(), new SqlParameter("@offset", (page - 1) * pageSize), new SqlParameter("@size", pageSize))
            .ToListAsync(cancellationToken);
        var totals = (await db.Database.SqlQueryRaw<PlanimetriaTotals>($"""
            SELECT COUNT(*) AS Total, COALESCE(SUM(CASE WHEN b.id IS NULL THEN 0 ELSE 1 END), 0) AS InInventory
            FROM dbo.planimetria p
            LEFT JOIN dbo.production_box b ON b.empresa_id = p.empresa_id AND b.codigo {Ci} = p.archivo_central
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
                  FROM dbo.result_file f
                  JOIN dbo.[result] r ON r.id = f.result_id AND r.deleted_at IS NULL
                  WHERE f.empresa_id = @empresaId AND NULLIF({FolderCode}, N'') IS NOT NULL) c
            LEFT JOIN dbo.production_box b ON b.empresa_id = c.empresa_id AND b.codigo {Ci} = c.Code
            LEFT JOIN dbo.planimetria p ON p.empresa_id = c.empresa_id AND p.archivo_central = c.Code
            WHERE b.id IS NULL
            GROUP BY c.Code
            ORDER BY CAST(MAX(CASE WHEN p.id IS NULL THEN 0 ELSE 1 END) AS bit) DESC, c.Code
            """, Empresa).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> GetBoxFileNamesAsync(string code, CancellationToken cancellationToken) =>
        db.CurrentEmpresaId <= 0 ? [] : await db.Database.SqlQueryRaw<string>($"""
            SELECT CONVERT(nvarchar(500), f.filename) AS Value
            FROM dbo.result_file f
            JOIN dbo.[result] r ON r.id = f.result_id AND r.deleted_at IS NULL
            WHERE f.empresa_id = @empresaId AND {FolderCode} {Ci} = @code
            """, Empresa, new SqlParameter("@code", SqlDbType.NVarChar, 50) { Value = code }).ToListAsync(cancellationToken);

    public async Task<bool> BoxExistsAsync(string code, CancellationToken cancellationToken) =>
        db.CurrentEmpresaId > 0 && await db.Boxes.AsNoTracking().AnyAsync(box => box.Code == code, cancellationToken);

    private static string EscapeLike(string value) =>
        value.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
}
