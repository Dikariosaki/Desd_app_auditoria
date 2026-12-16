using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

/// <summary>Traza de cajas abiertas antes de recibir su primer expediente. Cada cierre conserva su fecha.</summary>
internal static class BoxLoadTracking
{
    internal sealed record Timeline(DateTimeOffset Opened, DateTimeOffset? Started, DateTimeOffset? Completed)
    {
        public string State => Completed.HasValue ? "completed" : Started.HasValue ? "in-progress" : "open";
    }

    internal static async Task<Dictionary<int, Timeline>> ReadAsync(ProductionDbContext db, int userId,
        CancellationToken cancellationToken)
    {
        var events = await (from e in db.Events.AsNoTracking()
                            join box in db.Boxes on e.BoxId equals box.Id
                            where box.AssignedUserId == userId && e.UserId == userId && e.RecordId == null
                                && (box.AssignedAt == null || e.At >= box.AssignedAt)
                                && (e.Action == ProductionEventActions.BoxOpened || e.Action == ProductionEventActions.BoxStarted
                                    || e.Action == ProductionEventActions.BoxReopened || e.Action == ProductionEventActions.BoxCompleted)
                            orderby e.Id
                            select new { box.Id, e.Action, e.At }).ToListAsync(cancellationToken);
        return events.GroupBy(e => e.Id).Where(g => g.Any(e => e.Action == ProductionEventActions.BoxOpened))
            .ToDictionary(g => g.Key, g => new Timeline(
                g.First(e => e.Action == ProductionEventActions.BoxOpened).At,
                g.FirstOrDefault(e => e.Action == ProductionEventActions.BoxStarted)?.At,
                g.Last().Action == ProductionEventActions.BoxCompleted ? g.Last().At : null));
    }

    internal static Task SyncAsync(ProductionDbContext db, int? empresaId, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlRawAsync(Sql,
            [new SqlParameter("@empresaId", SqlDbType.Int) { Value = (object?)empresaId ?? DBNull.Value }], cancellationToken);

    private const string Sql = """
        SET NOCOUNT ON;
        SELECT b.empresa_id, b.id AS box_id, b.assigned_user_id AS user_id, MIN(e.[at]) AS opened_at
        INTO #opened_boxes
        FROM dbo.production_event e
        JOIN dbo.production_box b ON b.id = e.box_id AND b.empresa_id = e.empresa_id AND b.assigned_user_id = e.user_id
        WHERE e.accion = 'BOX_OPENED' AND e.record_id IS NULL
          AND (@empresaId IS NULL OR b.empresa_id = @empresaId)
          AND (b.assigned_at IS NULL OR e.[at] >= b.assigned_at)
        GROUP BY b.empresa_id, b.id, b.assigned_user_id;

        -- Un vínculo de caja puede abarcar varios expedientes. Un archivo solo cuenta una vez por caja.
        WITH Links AS (
            SELECT o.box_id, o.empresa_id, l.result_file_id
            FROM #opened_boxes o
            JOIN dbo.production_record r ON r.box_id = o.box_id AND r.empresa_id = o.empresa_id
            JOIN dbo.production_file_link l ON l.record_id = r.id
            UNION ALL
            SELECT o.box_id, o.empresa_id, l.result_file_id
            FROM #opened_boxes o JOIN dbo.production_file_link l ON l.box_id = o.box_id
        ), Files AS (
            SELECT l.box_id, f.id, f.created_at, s.last_updated,
                   CASE WHEN s.[status] = 'COMPLETED' AND f.pages > 0
                             AND (s.total_files IS NULL OR s.total_files_processed >= s.total_files)
                             AND (s.total_items_expected IS NULL OR s.total_items_processed >= s.total_items_expected)
                             AND (SELECT COUNT(*) FROM dbo.result_page pg WHERE pg.result_file_id = f.id
                                  AND pg.pagina BETWEEN 1 AND f.pages AND pg.fallo = 0) = f.pages
                        THEN 1 ELSE 0 END AS done
            FROM Links l
            JOIN dbo.result_file f ON f.id = l.result_file_id AND f.empresa_id = l.empresa_id
            JOIN dbo.[result] rs ON rs.id = f.result_id AND rs.empresa_id = l.empresa_id AND rs.deleted_at IS NULL
            LEFT JOIN dbo.result_status s ON s.result_id = rs.id AND s.empresa_id = rs.empresa_id
        )
        SELECT box_id, TODATETIMEOFFSET(MIN(created_at), '+00:00') AS started_at,
               CONVERT(datetimeoffset(3), TODATETIMEOFFSET(MAX(created_at), '+00:00')) AS last_file_at,
               CASE WHEN MIN(done) = 1 THEN TODATETIMEOFFSET(MAX(last_updated), '+00:00') END AS completed_at
        INTO #box_progress FROM Files GROUP BY box_id;

        -- Conservar la apertura original incluso si el inventario llega antes de los PDF.
        UPDATE r SET work_opened_at = o.opened_at, work_opened_by_user_id = o.user_id
        FROM dbo.production_record r JOIN #opened_boxes o ON o.box_id = r.box_id AND o.empresa_id = r.empresa_id
        WHERE r.assigned_user_id = o.user_id AND (r.work_opened_at IS NULL OR r.work_opened_at > o.opened_at);

        -- Registrar los cambios una vez incluso si coinciden el temporizador y una importación.
        WITH Changes AS (
            SELECT o.*, p.started_at, p.last_file_at, p.completed_at, previous.accion, previous.[at] AS previous_at
            FROM #opened_boxes o JOIN #box_progress p ON p.box_id = o.box_id
            JOIN dbo.production_box b WITH (UPDLOCK, HOLDLOCK) ON b.id = o.box_id AND b.assigned_user_id = o.user_id
            OUTER APPLY (
                SELECT TOP (1) e.accion, e.[at] FROM dbo.production_event e WITH (UPDLOCK, HOLDLOCK)
                WHERE e.empresa_id = o.empresa_id AND e.box_id = o.box_id AND e.user_id = o.user_id
                  AND e.record_id IS NULL AND e.accion IN ('BOX_STARTED','BOX_COMPLETED','BOX_REOPENED')
                  AND e.[at] >= o.opened_at
                ORDER BY e.id DESC
            ) previous
        )
        INSERT dbo.production_event (empresa_id, box_id, user_id, accion, [at])
        SELECT c.empresa_id, c.box_id, c.user_id, step.accion,
               CASE WHEN step.moment < c.opened_at THEN c.opened_at ELSE step.moment END
        FROM Changes c
        CROSS APPLY (VALUES
            (1, 'BOX_STARTED', CASE WHEN c.accion IS NULL THEN c.started_at END),
            (2, 'BOX_REOPENED', CASE WHEN c.accion = 'BOX_COMPLETED' AND (c.completed_at IS NULL OR c.last_file_at > c.previous_at)
                                    THEN CASE WHEN c.last_file_at > c.previous_at THEN c.last_file_at ELSE SYSDATETIMEOFFSET() END END),
            (3, 'BOX_COMPLETED', CASE WHEN c.accion IS NULL OR c.accion <> 'BOX_COMPLETED' OR c.last_file_at > c.previous_at
                                     THEN CASE WHEN c.completed_at < c.last_file_at THEN c.last_file_at ELSE c.completed_at END END)
        ) step(seq, accion, moment)
        WHERE step.moment IS NOT NULL
        ORDER BY c.box_id, step.seq;
        DROP TABLE #opened_boxes, #box_progress;
        """;
}
