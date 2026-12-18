using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Services;

/// <summary>
/// Single definition of the production KPIs shared by the coordinator dashboard, the inventory,
/// "Mi Trabajo" and the per-analyst summary. A file counts once (DISTINCT by FileId) even when it is
/// linked to several records; its pages are "processed" when at least one linked record is completed.
/// </summary>
public static class ProductionKpis
{
    public static long TotalPages(IEnumerable<RecordFileLink> files) =>
        files.GroupBy(file => file.FileId).Sum(group => group.Max(file => file.Pages ?? 0));

    public static long ProcessedPages(IEnumerable<RecordFileLink> files, ISet<long> completedRecordIds) =>
        files.Where(file => completedRecordIds.Contains(file.RecordId)).GroupBy(file => file.FileId)
            .Sum(group => group.Max(file => file.Pages ?? 0));

    public static string BoxKey(string? box) => (box ?? "").Trim();

    static bool IsDone(KpiRecordRow record) => record.WorkCompletedAt is not null || record.ExternalStatus == "COMPLETED";

    public static CoordinatorDashboardMetrics BuildCoordinatorMetrics(IReadOnlyCollection<KpiRecordRow> records,
        IReadOnlyCollection<RecordFileLink> files, IReadOnlyCollection<string> catalog)
    {
        var byId = records.ToDictionary(record => record.RecordId);
        var completed = records.Where(record => record.WorkCompletedAt is not null)
            .Select(record => record.RecordId).ToHashSet();
        var scopedFiles = files.Where(file => byId.ContainsKey(file.RecordId)).ToArray();
        var completedBoxes = records.Where(record => BoxKey(record.BoxCode).Length > 0)
            .GroupBy(record => BoxKey(record.BoxCode), StringComparer.OrdinalIgnoreCase)
            // Realizada: algún expediente terminado y ninguno con carga sin terminar; el que no tiene archivo no la bloquea.
            .Where(group => group.Any(record => IsDone(record)) && group.All(record => IsDone(record) || record.ExternalStatus is null))
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var uniqueFiles = scopedFiles.GroupBy(file => file.FileId).Select(group => new
        {
            Processed = group.Any(file => completed.Contains(file.RecordId)),
            External = group.Any(file => byId[file.RecordId].ExternalStatus == "COMPLETED")
        }).ToArray();
        var inBoxes = records.Where(record => BoxKey(record.BoxCode).Length > 0).ToArray();
        var externallyDone = inBoxes.Where(record => record.ExternalStatus == "COMPLETED")
            .Select(record => record.RecordId).ToHashSet();
        return new CoordinatorDashboardMetrics(catalog.Count, completedBoxes.Count,
            catalog.Count(code => !completedBoxes.Contains(BoxKey(code))),
            uniqueFiles.Length, uniqueFiles.Count(file => file.Processed), uniqueFiles.Count(file => !file.Processed),
            ProcessedPages(scopedFiles, completed), TotalPages(scopedFiles), uniqueFiles.Count(file => file.External),
            inBoxes.Length, externallyDone.Count, inBoxes.Length - externallyDone.Count,
            ProcessedPages(scopedFiles, externallyDone));
    }

    public static IReadOnlyList<CoordinatorAnalystLoad> BuildAnalystLoads(IReadOnlyCollection<KpiRecordRow> records,
        IReadOnlyCollection<RecordFileLink> files, IReadOnlyDictionary<int, string> usernames)
    {
        var filesByRecord = files.ToLookup(file => file.RecordId);
        return records.Where(record => record.AssignedUserId is not null)
            .GroupBy(record => record.AssignedUserId!.Value)
            .Select(group =>
            {
                var rows = group.ToArray();
                var boxStates = rows.Where(record => BoxKey(record.BoxCode).Length > 0)
                    .GroupBy(record => BoxKey(record.BoxCode), StringComparer.OrdinalIgnoreCase)
                    .Select(box => box.All(record => record.WorkCompletedAt is not null) ? "completed"
                        : box.Any(record => record.WorkStartedAt is not null || record.WorkCompletedAt is not null)
                            ? "in-progress" : "pending")
                    .ToArray();
                var completed = rows.Where(record => record.WorkCompletedAt is not null)
                    .Select(record => record.RecordId).ToHashSet();
                var userFiles = rows.SelectMany(record => filesByRecord[record.RecordId]).ToArray();
                return new CoordinatorAnalystLoad(group.Key, usernames.GetValueOrDefault(group.Key) ?? $"Cuenta {group.Key}",
                    boxStates.Length, boxStates.Count(state => state == "completed"),
                    boxStates.Count(state => state == "in-progress"), boxStates.Count(state => state == "pending"),
                    rows.Length, completed.Count, userFiles.Select(file => file.FileId).Distinct().Count(),
                    userFiles.Where(file => completed.Contains(file.RecordId)).Select(file => file.FileId).Distinct().Count(),
                    TotalPages(userFiles), ProcessedPages(userFiles, completed));
            })
            .OrderByDescending(load => load.AssignedRecords - load.CompletedRecords)
            .ThenBy(load => load.Username, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>"Mi Trabajo" metrics. Assigned counts are scoped to the user's own assignments.</summary>
    public static QualityWorkMetrics BuildQualityWorkMetrics(IReadOnlyCollection<KpiRecordRow> companyRecords,
        IReadOnlyCollection<RecordFileLink> files, int userId, DateTimeOffset? fromUtc, DateTimeOffset? toUtc)
    {
        bool InRange(DateTimeOffset? value) => value is not null
            && (fromUtc is null || value >= fromUtc) && (toUtc is null || value < toUtc);
        var filesByRecord = files.ToLookup(file => file.RecordId);
        var assigned = companyRecords.Where(record => record.AssignedUserId == userId && InRange(record.AssignedAt)).ToArray();
        var processed = companyRecords.Where(record => (record.WorkCompletedByUserId ?? record.AssignedUserId) == userId
            && InRange(record.WorkCompletedAt)).ToArray();
        var processedFiles = processed.SelectMany(record => filesByRecord[record.RecordId]).ToArray();
        var processedBoxes = companyRecords.Where(record => BoxKey(record.BoxCode).Length > 0)
            .GroupBy(record => BoxKey(record.BoxCode), StringComparer.OrdinalIgnoreCase)
            .Where(box => box.All(record => record.WorkCompletedAt is not null))
            .Select(box => box.OrderByDescending(record => record.WorkCompletedAt)
                .ThenByDescending(record => record.RecordId).First())
            .Count(last => (last.WorkCompletedByUserId ?? last.AssignedUserId) == userId && InRange(last.WorkCompletedAt));
        return new QualityWorkMetrics(
            assigned.Select(record => BoxKey(record.BoxCode)).Where(box => box.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            // Expedientes asignados = los expedientes que traen las cajas asignadas (registros), no los archivos de auditoría.
            assigned.Select(record => record.RecordId).Distinct().Count(),
            processedBoxes,
            processedFiles.Select(file => file.FileId).Distinct().Count(),
            TotalPages(assigned.SelectMany(record => filesByRecord[record.RecordId]).ToArray()));
    }
}
