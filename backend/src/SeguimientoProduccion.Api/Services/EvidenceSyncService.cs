using Microsoft.EntityFrameworkCore;
using SeguimientoProduccion.Infrastructure.Persistence;

namespace SeguimientoProduccion.Api.Services;

/// <summary>
/// Cada pocos segundos ejecuta dbo.production_sync_evidence: vincula las cargas nuevas de la API a su expediente o caja,
/// actualiza la carga y el estado de cada expediente y el inicio/fin de trabajo. Así las consultas del tablero leen datos
/// ya calculados en vez de recalcularlos en cada petición. Intervalo: EVIDENCE_SYNC_SECONDS (por defecto 10; 0 lo apaga).
/// </summary>
public sealed class EvidenceSyncService(IServiceScopeFactory scopes, IConfiguration configuration,
    ILogger<EvidenceSyncService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = configuration.GetValue("EVIDENCE_SYNC_SECONDS", 10);
        if (seconds <= 0) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
        var failures = 0;
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ProductionDbContext>();
                if (!db.Database.IsRelational()) return;
                db.Database.SetCommandTimeout(TimeSpan.FromMinutes(2));
                await WorkStateSync.RunAllAsync(db, stoppingToken);
                if (failures > 0) logger.LogInformation("Sincronización de evidencia restablecida.");
                failures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // Se registra la primera falla y luego una de cada 30 para no llenar el log (p. ej. falta el paso 3).
                if (failures++ % 30 == 0)
                    logger.LogWarning(exception, "No se pudo ejecutar dbo.production_sync_evidence (¿se corrió paso3_rendimiento.sql?).");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
