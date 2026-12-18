using Microsoft.EntityFrameworkCore;

namespace SeguimientoProduccion.Infrastructure.Persistence;

/// <summary>
/// El procesamiento ocurre en la otra aplicación (result, result_file, result_status). El procedimiento
/// dbo.production_sync_evidence (paso3_rendimiento.sql) vincula los archivos nuevos a su expediente o caja,
/// recalcula production_record_evidence (lo que lee la vista production_load_evidence) y marca inicio/fin de trabajo
/// de los expedientes asignados. Lo ejecuta <c>EvidenceSyncService</c> cada pocos segundos y, de forma inmediata,
/// las operaciones que cambian vínculos, inventario o asignaciones.
/// </summary>
public static class WorkStateSync
{
    /// <summary>Sincroniza la empresa activa. <paramref name="relink"/> revisa todos los archivos sin vínculo (tras importar inventario).</summary>
    internal static async Task RunAsync(ProductionDbContext db, CancellationToken cancellationToken, bool relink = false)
    {
        if (!db.Database.IsRelational() || db.CurrentEmpresaId <= 0) return;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"EXEC dbo.production_sync_evidence @empresa_id = {db.CurrentEmpresaId}, @relink = {relink}", cancellationToken);
        if (await AddExtraRecordsAsync(db, db.CurrentEmpresaId, cancellationToken))
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"EXEC dbo.production_sync_evidence @empresa_id = {db.CurrentEmpresaId}, @relink = 0", cancellationToken);
        await BoxLoadTracking.SyncAsync(db, db.CurrentEmpresaId, cancellationToken);
    }

    /// <summary>Sincroniza todas las empresas (archivos nuevos desde la última pasada). Lo usa el servicio en segundo plano.</summary>
    public static async Task RunAllAsync(ProductionDbContext db, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational()) return;
        await RefreshUniqueFilesAsync(db, cancellationToken);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.production_sync_evidence", cancellationToken);
        if (await AddExtraRecordsAsync(db, null, cancellationToken))
            await db.Database.ExecuteSqlRawAsync("EXEC dbo.production_sync_evidence", cancellationToken);
        await BoxLoadTracking.SyncAsync(db, null, cancellationToken);
    }

    /// <summary>
    /// Recalcula qué copia de cada (caja, archivo) es la vigente (dbo.refresh_result_file_vigente, 25_archivos_vigentes.sql);
    /// la vista dbo.result_file_vigente lee ese resultado. Si el script 25 aún no se aplicó, se ignora.
    /// </summary>
    private static async Task RefreshUniqueFilesAsync(ProductionDbContext db, CancellationToken cancellationToken)
    {
        try { await db.Database.ExecuteSqlRawAsync("EXEC dbo.refresh_result_file_vigente", cancellationToken); }
        catch (Microsoft.Data.SqlClient.SqlException exception) when (exception.Number == 2812) { }
    }

    /// <summary>
    /// Crea en su caja los expedientes que llegan de más en una carga (dbo.production_associate_extra_records, 18_planimetria.sql).
    /// Devuelve true si creó alguno. Si el script 18 aún no se aplicó, la sincronización normal sigue funcionando.
    /// </summary>
    private static async Task<bool> AddExtraRecordsAsync(ProductionDbContext db, int? empresaId, CancellationToken cancellationToken)
    {
        try
        {
            var created = await db.Database.SqlQuery<int>(
                $"EXEC dbo.production_associate_extra_records @empresa_id = {empresaId}").ToListAsync(cancellationToken);
            return created.Count > 0 && created[0] > 0;
        }
        catch (Microsoft.Data.SqlClient.SqlException exception) when (exception.Number == 2812)
        {
            return false;
        }
    }
}
