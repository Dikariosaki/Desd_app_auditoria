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
    internal static Task RunAsync(ProductionDbContext db, CancellationToken cancellationToken, bool relink = false) =>
        !db.Database.IsRelational() || db.CurrentEmpresaId <= 0
            ? Task.CompletedTask
            : db.Database.ExecuteSqlInterpolatedAsync(
                $"EXEC dbo.production_sync_evidence @empresa_id = {db.CurrentEmpresaId}, @relink = {relink}", cancellationToken);

    /// <summary>Sincroniza todas las empresas (archivos nuevos desde la última pasada). Lo usa el servicio en segundo plano.</summary>
    public static Task RunAllAsync(ProductionDbContext db, CancellationToken cancellationToken) =>
        !db.Database.IsRelational()
            ? Task.CompletedTask
            : db.Database.ExecuteSqlRawAsync("EXEC dbo.production_sync_evidence", cancellationToken);
}
