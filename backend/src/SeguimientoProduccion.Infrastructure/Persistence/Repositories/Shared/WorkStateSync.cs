using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;

namespace SeguimientoProduccion.Infrastructure.Persistence;

/// <summary>
/// El procesamiento ocurre en la otra aplicación y queda en la carpeta result (result_status). Esta sincronización copia ese
/// estado a production_record: inicio = el expediente ya tiene una carga; fin = su carga está COMPLETED. La caja termina
/// cuando todos sus expedientes terminaron. Es idempotente y solo escribe filas que cambian.
/// </summary>
internal static class WorkStateSync
{
    private static readonly ConcurrentDictionary<int, DateTime> LastRun = new();
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(15);

    internal static async Task RunAsync(ProductionDbContext db, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational() || db.CurrentEmpresaId <= 0) return;
        var now = DateTime.UtcNow;
        if (LastRun.TryGetValue(db.CurrentEmpresaId, out var last) && now - last < MinInterval) return;
        LastRun[db.CurrentEmpresaId] = now;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE p
            SET work_started_at = start.At,
                work_completed_at = CASE WHEN e.[Status] = N'COMPLETED' AND p.work_completed_at IS NULL
                                         THEN CASE WHEN start.At > e.RecordedAt THEN start.At ELSE e.RecordedAt END
                                         ELSE p.work_completed_at END
            FROM dbo.production_record p
            JOIN dbo.production_load_evidence e ON e.EmpresaId = p.empresa_id AND e.RecordId = p.codigo
            CROSS APPLY (SELECT COALESCE(p.work_started_at, e.RecordedAt) AS At) start
            WHERE p.empresa_id = {db.CurrentEmpresaId} AND p.assigned_user_id IS NOT NULL
              AND (p.work_started_at IS NULL OR (e.[Status] = N'COMPLETED' AND p.work_completed_at IS NULL))
            """, cancellationToken);
    }
}
