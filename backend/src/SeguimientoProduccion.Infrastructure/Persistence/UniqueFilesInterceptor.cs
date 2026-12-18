using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace SeguimientoProduccion.Infrastructure.Persistence;

/// <summary>
/// Una caja y un archivo cuentan una sola vez, aunque la carga se suba varias veces: las consultas escriben
/// <c>dbo.result_file_vigente</c> y aquí se reemplaza por la copia vigente de cada (caja, archivo). No toca la base:
/// gana el vínculo manual, luego la copia con más páginas procesadas (solo cargas COMPLETED), la completada y la más reciente.
/// Las cargas borradas no cuentan.
/// </summary>
public sealed class UniqueFilesInterceptor : DbCommandInterceptor
{
    internal const string Name = "dbo.result_file_vigente";

    internal const string Sql = """
        (SELECT id, result_id, task_id, filename, file_path, source, pages, size_bytes, created_at, file_format, dpi_x, dpi_y,
                has_ocr, compression, empresa_id, dup_revisado, carpeta, api_version, total_pages, sampled_pages, BoxKey, FileKey
         FROM (SELECT c.*, ROW_NUMBER() OVER (PARTITION BY c.empresa_id, c.BoxKey, c.FileKey
                    ORDER BY c.EsManual DESC, c.PaginasProcesadas DESC, c.Completada DESC, c.FechaCarga DESC, c.result_id DESC, c.id DESC) AS Posicion
               FROM (SELECT f.id, f.result_id, f.task_id, f.filename, f.file_path, f.source, f.pages, f.size_bytes, f.created_at,
                            f.file_format, f.dpi_x, f.dpi_y, f.has_ocr, f.compression, f.empresa_id, f.dup_revisado, f.carpeta,
                            f.api_version, f.total_pages, f.sampled_pages, caja.BoxKey,
                            CONVERT(nvarchar(500), CASE WHEN f.filename NOT LIKE N'%[\/]%' AND f.filename NOT LIKE N'%[_]%'
                                         AND CHARINDEX(N'.', f.filename) > 1 AND RIGHT(f.filename, 1) <> N'.'
                                THEN TRIM(LEFT(f.filename, LEN(f.filename) - CHARINDEX(N'.', REVERSE(f.filename))))
                                ELSE archivo.FileKey END) COLLATE Latin1_General_100_CI_AS AS FileKey,
                            CASE WHEN l.es_manual = 1 THEN 1 ELSE 0 END AS EsManual,
                            CASE WHEN s.[status] = 'COMPLETED' THEN f.pages ELSE 0 END AS PaginasProcesadas,
                            CASE WHEN s.[status] = 'COMPLETED' THEN 1 ELSE 0 END AS Completada,
                            COALESCE(s.last_updated, r.created_at) AS FechaCarga
                     FROM dbo.result_file f
                     JOIN dbo.[result] r ON r.id = f.result_id AND r.empresa_id = f.empresa_id AND r.deleted_at IS NULL
                     LEFT JOIN dbo.result_status s ON s.result_id = r.id AND s.empresa_id = r.empresa_id
                     LEFT JOIN dbo.production_file_link l ON l.result_file_id = f.id
                     LEFT JOIN dbo.production_record lr ON lr.id = l.record_id
                     LEFT JOIN dbo.production_box lb ON lb.id = COALESCE(lr.box_id, l.box_id)
                     CROSS APPLY (VALUES (NULLIF(TRIM(CONVERT(nvarchar(50), f.carpeta)), N''))) c0(v)
                     CROSS APPLY (VALUES (CASE WHEN UPPER(LEFT(c0.v, 5)) = N'CAJA ' THEN NULLIF(TRIM(SUBSTRING(c0.v, 6, 50)), N'')
                                               ELSE c0.v END)) carpeta(v)
                     CROSS APPLY (VALUES (CASE
                             WHEN l.es_manual = 1 AND lb.id IS NOT NULL THEN CONVERT(nvarchar(50), TRIM(lb.codigo)) COLLATE Latin1_General_100_CI_AS
                             WHEN carpeta.v IS NOT NULL THEN carpeta.v COLLATE Latin1_General_100_CI_AS
                             WHEN lb.id IS NOT NULL THEN CONVERT(nvarchar(50), TRIM(lb.codigo)) COLLATE Latin1_General_100_CI_AS
                             ELSE CONVERT(nvarchar(50), CONCAT(N'#', f.id)) COLLATE Latin1_General_100_CI_AS END)) caja(BoxKey)
                     CROSS APPLY (VALUES (TRIM(REPLACE(f.filename, N'\', N'/')))) ruta(v)
                     CROSS APPLY (VALUES (RIGHT(ruta.v, CHARINDEX(N'/', REVERSE(ruta.v) + N'/') - 1))) hoja(v)
                     CROSS APPLY (VALUES (CHARINDEX(N'.', REVERSE(hoja.v)))) ext(p)
                     CROSS APPLY (VALUES (CASE WHEN ext.p > 1 AND ext.p < LEN(hoja.v) THEN LEFT(hoja.v, LEN(hoja.v) - ext.p) ELSE hoja.v END)) base(v)
                     CROSS APPLY (VALUES (PATINDEX(N'%[_][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][_][0-9][0-9][0-9][0-9][0-9][0-9]%',
                                          base.v COLLATE Latin1_General_100_BIN2))) suf(p)
                     CROSS APPLY (VALUES (CONVERT(nvarchar(500), COALESCE(NULLIF(TRIM(CASE WHEN suf.p > 0 THEN LEFT(base.v, suf.p - 1) ELSE base.v END), N''),
                                          CONCAT(N'#', f.id))) COLLATE Latin1_General_100_CI_AS)) archivo(FileKey)) c) x
         WHERE x.Posicion = 1 OR x.EsManual = 1)
        """;

    static void Rewrite(DbCommand command)
    {
        if (command.CommandText.Contains(Name, StringComparison.Ordinal))
            command.CommandText = command.CommandText.Replace(Name, Sql, StringComparison.Ordinal);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result) { Rewrite(command); return result; }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) { Rewrite(command); return ValueTask.FromResult(result); }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result) { Rewrite(command); return result; }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default) { Rewrite(command); return ValueTask.FromResult(result); }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<object> result) { Rewrite(command); return result; }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<object> result, CancellationToken cancellationToken = default) { Rewrite(command); return ValueTask.FromResult(result); }
}
