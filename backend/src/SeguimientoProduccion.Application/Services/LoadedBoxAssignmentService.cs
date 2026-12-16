using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Services;

/// <summary>
/// Asignación por Excel de lo ya cargado y sin asignar (Caja PROC, CAJA PYS, DOCUMENTO del digitalizador, LIDER).
/// Las cajas que solo existen como archivos cargados se dan de alta primero (planimetría + IDs de los archivos), y las
/// de la planimetría sin archivos se crean vacías;
/// después se rellenan líder, líder operativo y digitalizador sin sobrescribir lo ya asignado. Solo el administrador.
/// </summary>
public sealed class LoadedBoxAssignmentService(IPlanimetriaRepository planimetria, IAssignmentRepository assignments,
    ProductionService production, TimeProvider clock)
{
    private const int MaximumRows = 10_000;

    /// <summary>Acumula, fila por fila, lo que este servicio rechaza antes de llegar al repositorio.</summary>
    private sealed class Rejections
    {
        public List<ImportRowError> Errors { get; } = [];
        public List<ImportRowError> Warnings { get; } = [];
        public List<LoadedBoxOutcome> Details { get; } = [];
        public HashSet<int> Skipped { get; } = [];
        public Dictionary<string, (string Name, int Rows, HashSet<string> Boxes)> Missing { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Reject(LoadedBoxRow row, string message)
        {
            Errors.Add(new(row.RowNumber, null, message));
            Details.Add(new(row.RowNumber, row.Box.Trim(), row.PysBox.Trim(), row.Document.Trim(), row.Name.Trim(), row.Leader.Trim(),
                "Rechazada", message));
            Skipped.Add(row.RowNumber);
        }
    }

    public async Task<ServiceResult<AssignmentImportSummary>> ImportAsync(string fileName, IReadOnlyList<LoadedBoxRow> rows,
        Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.CanImportInventory)
            return ServiceResult<AssignmentImportSummary>.Fail("Solo el administrador puede asignar cajas cargadas.", 403);
        if (rows.Count is < 1 or > MaximumRows || fileName.Length > 260)
            return ServiceResult<AssignmentImportSummary>.Fail($"El archivo debe incluir entre 1 y {MaximumRows:N0} filas y un nombre válido.", 400);
        if (rows.Select(row => row.RowNumber).Distinct().Count() != rows.Count)
            return ServiceResult<AssignmentImportSummary>.Fail("El archivo contiene números de fila repetidos.", 400);

        var rejections = new Rejections();
        await CreateMissingBoxesAsync(fileName, rows, actor, rejections, cancellationToken);

        var remaining = rows.Where(row => !rejections.Skipped.Contains(row.RowNumber)).ToArray();
        var applied = remaining.Length == 0
            ? new AssignmentImportSummary(0, 0, [], [], [], [])
            : await assignments.ImportLoadedBoxesAsync(fileName, remaining, actor.UserId, clock.GetUtcNow(), cancellationToken);

        var errors = rejections.Errors.Concat(applied.Errors).OrderBy(item => item.RowNumber).ToArray();
        var warnings = rejections.Warnings.Concat(applied.Warnings ?? []).OrderBy(item => item.RowNumber).ToArray();
        var details = rejections.Details.Concat(applied.Details ?? []).OrderBy(item => item.RowNumber).ToArray();
        var missing = rejections.Missing
            .Select(item => new MissingUser(item.Key, item.Value.Name, item.Value.Rows, item.Value.Boxes.Order().ToArray()))
            .Concat(applied.MissingUsers ?? [])
            .GroupBy(item => item.Document, StringComparer.OrdinalIgnoreCase)
            .Select(group => new MissingUser(group.Key, group.Select(item => item.Name).FirstOrDefault(name => name.Length > 0) ?? "",
                group.Sum(item => item.Rows), group.SelectMany(item => item.Boxes).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray()))
            .OrderBy(item => item.Document, StringComparer.Ordinal).ToArray();
        return ServiceResult<AssignmentImportSummary>.Ok(new(applied.AcceptedRows, errors.Length, errors, warnings, details, missing));
    }

    /// <summary>
    /// Cajas del Excel que no están en el inventario: si están en la planimetría (con la misma CAJA PYS), el digitalizador existe
    /// y tienen archivos cargados, se crean con un expediente por cada ID de archivo; sin archivos se crean vacías para asignarlas.
    /// Las demás filas se rechazan aquí con su motivo.
    /// </summary>
    private async Task CreateMissingBoxesAsync(string fileName, IReadOnlyList<LoadedBoxRow> rows, Actor actor,
        Rejections rejections, CancellationToken cancellationToken)
    {
        var repeated = rows.GroupBy(row => row.Box.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var typists = await assignments.GetTypistUsernamesAsync(cancellationToken);
        var inventoryRows = new List<ProductionSpreadsheetRow>();
        var created = new Dictionary<string, LoadedBoxRow>(StringComparer.OrdinalIgnoreCase);
        var syntheticOwner = new Dictionary<int, LoadedBoxRow>();
        foreach (var row in rows)
        {
            var box = row.Box.Trim();
            if (row.HasFormula || box.Length is 0 or > 50 || repeated.Contains(box) || await planimetria.BoxExistsAsync(box, cancellationToken))
                continue;

            var document = row.Document.Trim();
            if (document.Length > 0 && !typists.Contains(document))
            {
                // No se crea la caja si el digitalizador no existe: primero hay que crear su cuenta.
                rejections.Reject(row, $"No hay un digitalizador activo con documento {document}{(row.Name.Trim().Length > 0 ? $" ({row.Name.Trim()})" : "")}.");
                var known = rejections.Missing.GetValueOrDefault(document, (row.Name.Trim(), 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
                known.Item3.Add(box);
                rejections.Missing[document] = (known.Item1, known.Item2 + 1, known.Item3);
                continue;
            }
            var pair = await planimetria.FindByCentralAsync(box, cancellationToken);
            if (pair is null) { rejections.Reject(row, $"La caja {box} no está en el inventario ni en la planimetría."); continue; }
            if (!BoxCodes.SamePys(pair.PysBox, row.PysBox))
            {
                rejections.Reject(row, $"CAJA PYS no coincide: según la planimetría la caja {box} es la PYS {pair.PysBox}.");
                continue;
            }
            var files = await planimetria.GetBoxFileNamesAsync(box, cancellationToken);
            if (files.Count == 0)
            {
                // Sin anexos: la caja se crea vacía y el repositorio le guarda líder y digitalizador.
                if (document.Length > 0 && row.Leader.Trim().Length <= 200) await planimetria.CreateBoxAsync(pair, cancellationToken);
                continue;
            }
            var ids = files.Select(PlanimetriaService.FileRecordId).Where(id => id is not null).Select(id => id!)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
            if (ids.Length == 0) { rejections.Reject(row, $"La caja {box} no ha procesado ningún expediente: no hay archivos cargados con ID de expediente."); continue; }

            created[box] = row;
            foreach (var id in ids)
            {
                var number = inventoryRows.Count + 1;   // ImportInventoryAsync identifica las filas por número: uno único por expediente.
                syntheticOwner[number] = row;
                inventoryRows.Add(new ProductionSpreadsheetRow(number, "", pair.PysBox, pair.CentralArchive, id, "", "", "", "", "", "",
                    row.Leader.Trim()));
            }
        }
        if (inventoryRows.Count == 0) return;

        var summary = await production.ImportInventoryAsync(fileName, inventoryRows, actor, cancellationToken);
        var rejectedByBox = (summary.Rows ?? []).Where(item => item.Status == "Rechazado")
            .GroupBy(item => syntheticOwner[item.RowNumber].RowNumber).ToDictionary(group => group.Key, group => group.ToArray());
        foreach (var (box, row) in created)
        {
            var total = inventoryRows.Count(item => item.ProcessingBox.Equals(box, StringComparison.OrdinalIgnoreCase));
            var rejected = rejectedByBox.GetValueOrDefault(row.RowNumber) ?? [];
            if (rejected.Length > 0)
                rejections.Warnings.Add(new(row.RowNumber, null, $"Caja {box}: {rejected.Length} de {total} expedientes no se crearon ({rejected[0].Reason})."));
            if (rejected.Length == total) rejections.Reject(row, $"No se pudo crear la caja {box} desde los archivos cargados.");
            else rejections.Warnings.Add(new(row.RowNumber, null, $"Caja {box} creada desde los archivos cargados ({total - rejected.Length} expedientes)."));
        }
    }
}
