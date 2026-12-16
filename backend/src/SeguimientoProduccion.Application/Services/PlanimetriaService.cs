using System.Text.RegularExpressions;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Application.Services;

/// <summary>
/// Planimetría: lista oficial de cajas (PYS ↔ ARCHIVO CENTRAL) que solo se consulta para saber si una caja existe, y
/// asociación al inventario de las cajas que llegan en una carga sin estar en él. Solo la usa el administrador.
/// </summary>
public sealed partial class PlanimetriaService(IPlanimetriaRepository repository, ProductionService production)
{
    private const int MaximumRows = 10_000;
    private const int MaximumCodeLength = 50;
    private const int MaximumLeaderLength = 200;

    public async Task<ServiceResult<PlanimetriaPage>> ListAsync(string? query, int page, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.CanImportInventory) return ServiceResult<PlanimetriaPage>.Fail("Solo el administrador puede ver la planimetría.", 403);
        if (query is { Length: > 100 } || page < 1)
            return ServiceResult<PlanimetriaPage>.Fail("La búsqueda o la página no es válida.", 400);
        return ServiceResult<PlanimetriaPage>.Ok(await repository.ListAsync(query?.Trim(), page, 50, cancellationToken));
    }

    /// <summary>Toda la planimetría (con la búsqueda aplicada) para descargarla en Excel.</summary>
    public async Task<ServiceResult<IReadOnlyList<PlanimetriaRow>>> ExportAsync(string? query, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.CanImportInventory)
            return ServiceResult<IReadOnlyList<PlanimetriaRow>>.Fail("Solo el administrador puede descargar la planimetría.", 403);
        if (query is { Length: > 100 })
            return ServiceResult<IReadOnlyList<PlanimetriaRow>>.Fail("La búsqueda no es válida.", 400);
        var page = await repository.ListAsync(query?.Trim(), 1, MaximumRows * 10, cancellationToken);
        return ServiceResult<IReadOnlyList<PlanimetriaRow>>.Ok(page.Items);
    }

    /// <summary>
    /// Agrega cajas a la planimetría. Carga parcial: las nuevas se agregan, las idénticas se omiten y los conflictos se
    /// rechazan con su motivo. Con LIDER ASIGNADO la caja queda creada (aunque sin anexos) con su líder.
    /// </summary>
    public async Task<ServiceResult<ImportSummary>> ImportAsync(IReadOnlyList<PlanimetriaSpreadsheetRow> rows, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!actor.CanImportInventory) return ServiceResult<ImportSummary>.Fail("Solo el administrador puede cargar la planimetría.", 403);
        if (rows.Count == 0) return ServiceResult<ImportSummary>.Fail("La hoja no contiene filas de datos.", 400);
        if (rows.Count > MaximumRows)
            return ServiceResult<ImportSummary>.Fail($"El archivo supera el límite de {MaximumRows} filas.", 400);

        var existing = await repository.GetPairsAsync(cancellationToken);
        var byCentral = existing.ToDictionary(pair => pair.CentralArchive, pair => pair.PysBox, StringComparer.OrdinalIgnoreCase);
        var byPys = existing.ToDictionary(pair => pair.PysBox, pair => pair.CentralArchive, StringComparer.OrdinalIgnoreCase);
        var toAdd = new List<PlanimetriaPair>();
        var results = new List<ImportRowResult>(rows.Count);
        var leaders = new Dictionary<string, BoxLeader>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<ImportRowError>();
        foreach (var row in rows)
        {
            var pys = row.PysBox.Trim();
            var central = row.CentralArchive.Trim();
            var leader = row.Leader.Trim();
            var (status, reason) = leader.Length == 0 ? ("Rechazado", "LIDER ASIGNADO es obligatorio.")
                : leader.Length > MaximumLeaderLength
                ? ("Rechazado", $"El líder no puede superar {MaximumLeaderLength} caracteres.")
                : Classify(pys, central, byCentral, byPys);
            if (status != "Rechazado" && leader.Length > 0 && !leaders.TryAdd(central, new BoxLeader(pys, central, leader))
                && !leaders[central].Leader.Equals(leader, StringComparison.OrdinalIgnoreCase))
                warnings.Add(new(row.RowNumber, central, $"Caja {central}: aparece con otro líder en el archivo; se usó el primero."));
            if (status == "Cargado")
            {
                byCentral[central] = pys;
                byPys[pys] = central;
                toAdd.Add(new PlanimetriaPair(pys, central));
            }
            results.Add(new ImportRowResult(row.RowNumber, central, status, reason, pys));
        }
        if (toAdd.Count > 0) await repository.AddAsync(toAdd, actor.UserId, cancellationToken);
        if (leaders.Count > 0)
        {
            var outcomes = await repository.AssignLeadersAsync(leaders.Values.ToArray(), actor.UserId, cancellationToken);
            var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < results.Count; index++)
            {
                var item = results[index];
                if (item.Status == "Rechazado" || rows[index].Leader.Trim().Length == 0
                    || !outcomes.TryGetValue(item.Id ?? "", out var outcome) || !reported.Add(item.Id!)) continue;
                if (outcome.Warning is not null) warnings.Add(new(item.RowNumber, item.Id, outcome.Warning));
                if (outcome.Changed)
                    results[index] = item with
                    {
                        Status = "Cargado",
                        Reason = item.Status == "Cargado" ? "" : "Ya existía en la planimetría; se guardó el líder en la caja."
                    };
            }
        }
        var errors = results.Where(item => item.Status == "Rechazado")
            .Select(item => new ImportRowError(item.RowNumber, item.Id, item.Reason)).ToArray();
        return ServiceResult<ImportSummary>.Ok(new(errors.Length == 0, "Planimetría", rows.Count,
            results.Count(item => item.Status == "Cargado"), errors.Length, errors, null, results,
            warnings.OrderBy(item => item.RowNumber).ToArray()));
    }

    private static (string Status, string Reason) Classify(string pys, string central,
        Dictionary<string, string> byCentral, Dictionary<string, string> byPys)
    {
        if (pys.Length == 0 || central.Length == 0) return ("Rechazado", "PYS y ARCHIVO CENTRAL son obligatorios.");
        if (pys.Length > MaximumCodeLength || central.Length > MaximumCodeLength)
            return ("Rechazado", $"Los códigos no pueden superar {MaximumCodeLength} caracteres.");
        if (byCentral.TryGetValue(central, out var knownPys))
            return knownPys.Equals(pys, StringComparison.OrdinalIgnoreCase)
                ? ("Omitido", "Ya existe en la planimetría.")
                : ("Rechazado", $"El archivo central {central} ya está asociado a la caja PYS {knownPys}.");
        if (byPys.TryGetValue(pys, out var knownCentral))
            return ("Rechazado", $"La caja PYS {pys} ya está asociada al archivo central {knownCentral}.");
        return ("Cargado", "");
    }

    /// <summary>Cajas completadas (todos sus expedientes procesados), estén o no asignadas a un usuario.</summary>
    public Task<ServiceResult<IReadOnlyList<BoxReportRow>>> GetCompletedBoxesAsync(Actor actor, CancellationToken cancellationToken) =>
        production.GetBoxReportAsync("procesadas", null, null, null, actor, cancellationToken);

    public async Task<ServiceResult<IReadOnlyList<PendingBox>>> GetPendingBoxesAsync(Actor actor, CancellationToken cancellationToken) =>
        !actor.CanImportInventory
            ? ServiceResult<IReadOnlyList<PendingBox>>.Fail("Solo el administrador puede ver las cajas sin asociar.", 403)
            : ServiceResult<IReadOnlyList<PendingBox>>.Ok(await repository.GetPendingBoxesAsync(cancellationToken));

    /// <summary>Caja de la planimetría que llegó en una carga y aún no está en el inventario; si no, el motivo.</summary>
    private async Task<(PlanimetriaPair? Pair, ServiceResult<T>? Failure)> RequirePendingBoxAsync<T>(string code, CancellationToken cancellationToken)
    {
        if (code.Length == 0 || code.Length > MaximumCodeLength)
            return (null, ServiceResult<T>.Fail("La caja no es válida.", 400));
        var pair = await repository.FindByCentralAsync(code, cancellationToken);
        if (pair is null)
            return (null, ServiceResult<T>.Fail($"La caja {code} no está en la planimetría; agrégala primero.", 422));
        if (await repository.BoxExistsAsync(code, cancellationToken))
            return (null, ServiceResult<T>.Fail($"La caja {code} ya está en el inventario.", 409));
        return (pair, null);
    }

    /// <summary>Plantilla de inventario (8 columnas) precargada con la caja y los IDs de los archivos cargados.</summary>
    public async Task<ServiceResult<PendingBoxTemplate>> GetBoxTemplateAsync(string code, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.CanImportInventory) return ServiceResult<PendingBoxTemplate>.Fail("Solo el administrador puede asociar cajas.", 403);
        code = code.Trim();
        var (pair, failure) = await RequirePendingBoxAsync<PendingBoxTemplate>(code, cancellationToken);
        if (failure is not null) return failure;
        var ids = (await repository.GetBoxFileNamesAsync(code, cancellationToken))
            .Select(FileRecordId).Where(id => id is not null).Select(id => id!)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
        return ServiceResult<PendingBoxTemplate>.Ok(new(pair!.CentralArchive, pair.PysBox, ids));
    }

    /// <summary>Asocia una caja pendiente con los expedientes escritos a mano; CAJA PROC y CAJA PYS salen de la planimetría.</summary>
    public async Task<ServiceResult<ImportSummary>> AssociateBoxManuallyAsync(string code, IReadOnlyList<BoxRecordInput> records,
        Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.CanImportInventory) return ServiceResult<ImportSummary>.Fail("Solo el administrador puede asociar cajas.", 403);
        code = code.Trim();
        var (pair, failure) = await RequirePendingBoxAsync<ImportSummary>(code, cancellationToken);
        if (failure is not null) return failure;
        if (records.Count == 0) return ServiceResult<ImportSummary>.Fail("Agrega al menos un expediente.", 400);
        if (records.Count > MaximumRows) return ServiceResult<ImportSummary>.Fail($"Máximo {MaximumRows} expedientes por caja.", 400);
        var rows = records.Select((record, index) => new ProductionSpreadsheetRow(index + 1, record.ReceptionDate?.Trim() ?? "",
            pair!.PysBox, pair.CentralArchive, record.Id?.Trim() ?? "", record.SeriesOrSubseries?.Trim() ?? "",
            record.StorageUnit?.Trim() ?? "", record.Type?.Trim() ?? "", record.Number?.Trim() ?? "", record.Observations?.Trim() ?? "", "", "")).ToArray();
        // Reglas de la carga de inventario: ID obligatorio, no repetido y no existente; las filas con error no se cargan.
        return ServiceResult<ImportSummary>.Ok(await production.ImportInventoryAsync("Registro manual", rows, actor, cancellationToken));
    }

    /// <summary>
    /// Asocia al inventario una caja de la planimetría con la información que aporta el administrador. Es todo o nada:
    /// si una fila no corresponde a la caja (CAJA PROC o CAJA PYS distintas a la planimetría) no se carga ninguna.
    /// </summary>
    public async Task<ServiceResult<ImportSummary>> AssociateBoxAsync(string code, string fileName,
        IReadOnlyList<ProductionSpreadsheetRow> rows, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.CanImportInventory) return ServiceResult<ImportSummary>.Fail("Solo el administrador puede asociar cajas.", 403);
        code = code.Trim();
        var (pair, failure) = await RequirePendingBoxAsync<ImportSummary>(code, cancellationToken);
        if (failure is not null) return failure;
        if (rows.Count == 0) return ServiceResult<ImportSummary>.Fail("La hoja no contiene filas de datos.", 400);

        var errors = new List<ImportRowError>();
        foreach (var row in rows)
        {
            if (!row.ProcessingBox.Trim().Equals(pair!.CentralArchive, StringComparison.OrdinalIgnoreCase))
                errors.Add(new ImportRowError(row.RowNumber, row.Id, $"CAJA PROC debe ser {pair.CentralArchive}."));
            else if (!row.PysBox.Trim().Equals(pair.PysBox, StringComparison.OrdinalIgnoreCase))
                errors.Add(new ImportRowError(row.RowNumber, row.Id, $"CAJA PYS debe ser {pair.PysBox} (según la planimetría)."));
        }
        if (errors.Count > 0) return ServiceResult<ImportSummary>.Ok(new(false, "Asociación", rows.Count, 0, errors.Count, errors));
        // El resto de reglas (ID obligatorio, repetido o ya existente) son las de la carga de inventario.
        return ServiceResult<ImportSummary>.Ok(await production.ImportInventoryAsync(fileName, rows, actor, cancellationToken));
    }

    /// <summary>ID del expediente que indica el nombre del archivo (último segmento, sin extensión ni sufijo _aaaammdd_hhmmss); solo IDs numéricos.</summary>
    public static string? FileRecordId(string fileName)
    {
        var name = fileName.Replace('\\', '/').Trim();
        name = name[(name.LastIndexOf('/') + 1)..];
        var dot = name.LastIndexOf('.');
        if (dot > 0 && dot < name.Length - 1) name = name[..dot];
        name = TimestampSuffix().Replace(name, "").Trim();
        return name.Length is > 0 and <= 100 && name.All(char.IsAsciiDigit) ? name : null;
    }

    [GeneratedRegex(@"_\d{8}_\d{6}.*$")]
    private static partial Regex TimestampSuffix();
}
