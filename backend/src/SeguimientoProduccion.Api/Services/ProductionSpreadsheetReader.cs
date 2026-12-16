using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Api.Services;

public sealed record SpreadsheetParseResult<T>(IReadOnlyList<T> Rows, IReadOnlyList<ImportRowError> Errors);

public sealed class ProductionSpreadsheetReader
{
    public const int MaximumFileBytes = 10 * 1024 * 1024;
    private const int MaximumImportRows = 10_000;
    private static readonly string[] InventoryHeaders =
    [
        "RECEPCION PYS", "CAJA PYS", "CAJA PROC", "ID", "SERIE O SUBSERIE",
        "IDENTIFICACION DE LA UNIDAD DE ALMACENAMIENTO (EXPEDIENTE, CARPETA, LIBRO)",
        "TIPO", "NUMERO", "OBSERVACIONES", "ADICIONALES", "LIDER"
    ];

    private static readonly string[] BoxInventoryHeaders =
    [
        "RECEPCION PYS", "CAJA PYS", "CAJA PROC", "ID", "SERIE O SUBSERIE",
        "IDENTIFICACION DE LA UNIDAD DE ALMACENAMIENTO (EXPEDIENTE, CARPETA, LIBRO)", "TIPO", "NUMERO"
    ];
    private static readonly string[] PlanimetriaHeaders = ["PYS", "ARCHIVO CENTRAL"];
    private const string PlanimetriaLeaderHeader = "LIDER ASIGNADO";
    private static readonly string[] ObservationHeaders = ["ID", "OBSERVACION"];
    /// <summary>Columna opcional del Excel de observaciones: indica la caja cuando el ID está en varias.</summary>
    private const string ObservationBoxHeader = "CAJA PROC";

    public SpreadsheetParseResult<ProductionSpreadsheetRow> ReadInventory(Stream stream)
    {
        using var workbook = new XLWorkbook(stream);
        return ReadInventory(workbook);
    }

    public SpreadsheetParseResult<ProductionSpreadsheetRow> ReadInventory(XLWorkbook workbook)
    {
        var processableSheets = workbook.Worksheets.Where(worksheet => worksheet.RangeUsed() is not null).ToArray();
        if (processableSheets.Length != 1)
            return new([], [new ImportRowError(0, null, "El archivo debe contener exactamente una hoja de datos.")]);
        var matchingSheets = processableSheets.Where(worksheet => HasHeaders(worksheet, InventoryHeaders)).ToArray();
        if (matchingSheets.Length > 1)
            return new([], [new ImportRowError(0, null, "Se encontrÃ³ mÃ¡s de una hoja con encabezados de inventario. Deja una sola hoja de inventario para evitar importar la incorrecta.")]);
        if (matchingSheets.Length == 0)
            return new([], [new ImportRowError(0, null, processableSheets.Length > 1
                ? "No se encontrÃ³ una hoja con los encabezados de inventario. Verifica que una de las hojas use la plantilla descargada."
                : "La hoja no contiene los encabezados de inventario esperados.")]);
        var sheet = matchingSheets[0];
        if (sheet is null) return new([], [new ImportRowError(0, null, "El archivo no contiene hojas de cÃ¡lculo.")]);
        var used = sheet.RangeUsed();
        if (used is null) return new([], [new ImportRowError(1, null, "La hoja estÃ¡ vacÃ­a.")]);
        var headerRow = used.FirstRow().RowNumber();
        var lastRow = used.LastRow().RowNumber();
        if (lastRow - headerRow > MaximumImportRows)
            return new([], [new ImportRowError(0, null, $"El archivo supera el lÃ­mite de {MaximumImportRows} filas.")]);
        var headers = ReadHeaders(sheet.Row(headerRow), InventoryHeaders);
        if (headers.Errors.Count > 0) return new([], headers.Errors);

        var rows = new List<ProductionSpreadsheetRow>();
        for (var rowNumber = headerRow + 1; rowNumber <= lastRow; rowNumber++)
        {
            var row = sheet.Row(rowNumber);
            if (row.Cells(1, headers.LastColumn).All(cell => cell.IsEmpty())) continue;
            if (row.Cells(1, headers.LastColumn).Any(cell => cell.HasFormula))
                return new([], [new ImportRowError(rowNumber, Cell(row, headers.Positions["ID"]), "No se admiten fÃ³rmulas; pega los valores antes de cargar el archivo.")]);
            string Value(string name) => Cell(row, headers.Positions[Normalize(name)]);
            rows.Add(new ProductionSpreadsheetRow(rowNumber, Value("RECEPCION PYS"), Value("CAJA PYS"), Value("CAJA PROC"),
                Value("ID"), Value("SERIE O SUBSERIE"), Value("IDENTIFICACION DE LA UNIDAD DE ALMACENAMIENTO (EXPEDIENTE, CARPETA, LIBRO)"),
                Value("TIPO"), Value("NUMERO"), Value("OBSERVACIONES"), Value("ADICIONALES"), Value("LIDER")));
        }
        return new(rows, []);
    }

    public SpreadsheetParseResult<ObservationSpreadsheetRow> ReadObservations(Stream stream)
    {
        using var workbook = new XLWorkbook(stream);
        return ReadObservations(workbook);
    }

    public SpreadsheetParseResult<ObservationSpreadsheetRow> ReadObservations(XLWorkbook workbook)
    {
        var processableSheets = workbook.Worksheets.Where(worksheet => worksheet.RangeUsed() is not null).ToArray();
        var matching = processableSheets.Where(sheet => HasHeaders(sheet, ObservationHeaders)).ToArray();
        if (matching.Length > 1)
            return new([], [new ImportRowError(0, null, "Hay varias hojas de observaciones. Carga una por archivo.")]);
        var sheet = matching.FirstOrDefault() ?? processableSheets.FirstOrDefault();
        if (sheet is null) return new([], [new ImportRowError(0, null, "El archivo no contiene hojas de cálculo.")]);
        var used = sheet.RangeUsed();
        if (used is null) return new([], [new ImportRowError(1, null, "La hoja está vacía.")]);
        var headerRow = used.FirstRow().RowNumber();
        var lastRow = used.LastRow().RowNumber();
        if (lastRow - headerRow > MaximumImportRows)
            return new([], [new ImportRowError(0, null, $"El archivo supera el límite de {MaximumImportRows} filas.")]);
        // CAJA PROC es opcional: solo hace falta cuando el ID está en varias cajas.
        var headers = ReadHeaders(sheet.Row(headerRow), ObservationHeaders, [ObservationBoxHeader]);
        if (headers.Errors.Count > 0) return new([], headers.Errors);
        string Box(IXLRow row) => headers.Positions.TryGetValue(ObservationBoxHeader, out var column) ? Cell(row, column) : "";

        var rows = new List<ObservationSpreadsheetRow>();
        for (var rowNumber = headerRow + 1; rowNumber <= lastRow; rowNumber++)
        {
            var row = sheet.Row(rowNumber);
            if (row.Cells(1, headers.LastColumn).All(cell => cell.IsEmpty())) continue;
            if (row.Cells(1, headers.LastColumn).Any(cell => cell.HasFormula))
            {
                rows.Add(new(rowNumber, Cell(row, headers.Positions["ID"]), "", true, Box(row)));
                continue;
            }
            rows.Add(new(rowNumber, Cell(row, headers.Positions["ID"]), Cell(row, headers.Positions["OBSERVACION"]), false, Box(row)));
        }
        return new(rows, []);
    }

    /// <summary>Información de inventario de una sola caja que aporta el administrador al asociarla (8 columnas).</summary>
    public SpreadsheetParseResult<ProductionSpreadsheetRow> ReadBoxInventory(XLWorkbook workbook)
    {
        var sheet = SingleDataSheet(workbook, BoxInventoryHeaders, out var error);
        if (sheet is null) return new([], [error!]);
        var used = sheet.RangeUsed()!;
        var headerRow = used.FirstRow().RowNumber();
        var lastRow = used.LastRow().RowNumber();
        if (lastRow - headerRow > MaximumImportRows)
            return new([], [new ImportRowError(0, null, $"El archivo supera el límite de {MaximumImportRows} filas.")]);
        var headers = ReadHeaders(sheet.Row(headerRow), BoxInventoryHeaders);
        if (headers.Errors.Count > 0) return new([], headers.Errors);

        var rows = new List<ProductionSpreadsheetRow>();
        for (var rowNumber = headerRow + 1; rowNumber <= lastRow; rowNumber++)
        {
            var row = sheet.Row(rowNumber);
            if (row.Cells(1, headers.LastColumn).All(cell => cell.IsEmpty())) continue;
            if (row.Cells(1, headers.LastColumn).Any(cell => cell.HasFormula))
                return new([], [new ImportRowError(rowNumber, Cell(row, headers.Positions["ID"]), "No se admiten fórmulas; pega los valores antes de cargar el archivo.")]);
            string Value(string name) => Cell(row, headers.Positions[Normalize(name)]);
            rows.Add(new ProductionSpreadsheetRow(rowNumber, Value("RECEPCION PYS"), Value("CAJA PYS"), Value("CAJA PROC"),
                Value("ID"), Value("SERIE O SUBSERIE"), Value(BoxInventoryHeaders[5]), Value("TIPO"), Value("NUMERO"), "", "", ""));
        }
        return new(rows, []);
    }

    /// <summary>Planimetría: columnas PYS, ARCHIVO CENTRAL y LIDER ASIGNADO; las demás se ignoran.</summary>
    public SpreadsheetParseResult<PlanimetriaSpreadsheetRow> ReadPlanimetria(XLWorkbook workbook)
    {
        var sheet = SingleDataSheet(workbook, PlanimetriaHeaders, out var error);
        if (sheet is null) return new([], [error!]);
        var used = sheet.RangeUsed()!;
        var headerRow = used.FirstRow().RowNumber();
        var lastRow = used.LastRow().RowNumber();
        if (lastRow - headerRow > MaximumImportRows)
            return new([], [new ImportRowError(0, null, $"El archivo supera el límite de {MaximumImportRows} filas.")]);
        var headers = ReadHeaders(sheet.Row(headerRow), [.. PlanimetriaHeaders, PlanimetriaLeaderHeader], [], ignoreUnknown: true);
        if (headers.Errors.Count > 0) return new([], headers.Errors);

        var rows = new List<PlanimetriaSpreadsheetRow>();
        for (var rowNumber = headerRow + 1; rowNumber <= lastRow; rowNumber++)
        {
            var row = sheet.Row(rowNumber);
            var cells = headers.Positions.Values.Select(column => row.Cell(column)).ToArray();
            if (cells.All(cell => cell.IsEmpty())) continue;
            if (cells.Any(cell => cell.HasFormula))
                return new([], [new ImportRowError(rowNumber, null, "No se admiten fórmulas; pega los valores antes de cargar el archivo.")]);
            rows.Add(new PlanimetriaSpreadsheetRow(rowNumber, Cell(row, headers.Positions["PYS"]),
                Cell(row, headers.Positions["ARCHIVO CENTRAL"]),
                Cell(row, headers.Positions[PlanimetriaLeaderHeader])));
        }
        return new(rows, []);
    }

    /// <summary>Planimetría completa con las mismas columnas de la plantilla, para poder corregirla y volver a subirla.</summary>
    public byte[] CreatePlanimetriaExport(IReadOnlyList<PlanimetriaRow> rows) =>
        BuildTemplate("Planimetría", [.. PlanimetriaHeaders, PlanimetriaLeaderHeader],
            rows.Select(row => new[] { row.PysBox, row.CentralArchive, "" }).ToArray(), textColumns: 2);

    /// <summary>Cajas que llegaron en cargas y aún no están en el inventario.</summary>
    public byte[] CreatePendingBoxesExport(IReadOnlyList<PendingBox> boxes) =>
        BuildTemplate("Cajas sin asociar", ["ARCHIVO CENTRAL", "PYS", "ARCHIVOS CARGADOS", "EN PLANIMETRIA"],
            boxes.Select(box => new[] { box.Code, box.PysBox ?? "", box.Files.ToString(), box.InPlanimetria ? "Sí" : "No" }).ToArray(), textColumns: 2);

    public byte[] CreatePlanimetriaTemplate() => BuildTemplate("Planimetría", [.. PlanimetriaHeaders, PlanimetriaLeaderHeader], [], textColumns: 2);

    /// <summary>Plantilla de asociación de una caja: ya trae CAJA PYS, CAJA PROC y los IDs de los archivos cargados.</summary>
    public byte[] CreateBoxTemplate(string pysBox, string processingBox, IReadOnlyList<string> ids) =>
        BuildTemplate("Inventario", BoxInventoryHeaders, ids.Select(id => new[] { "", pysBox, processingBox, id }).ToArray(), textColumns: 8);

    private static byte[] BuildTemplate(string sheetName, IReadOnlyList<string> headers, IReadOnlyList<string[]> rows, int textColumns)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(sheetName);
        // Texto en todas las columnas de datos: conserva los ceros a la izquierda (000001).
        for (var column = 1; column <= textColumns; column++) sheet.Column(column).Style.NumberFormat.Format = "@";
        for (var index = 0; index < headers.Count; index++)
        {
            var cell = sheet.Cell(1, index + 1);
            cell.Value = headers[index];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#dbeafe");
        }
        for (var line = 0; line < rows.Count; line++)
            for (var column = 0; column < rows[line].Length; column++)
                sheet.Cell(line + 2, column + 1).SetValue(rows[line][column]);
        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents(8, 48);
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static IXLWorksheet? SingleDataSheet(XLWorkbook workbook, IReadOnlyList<string> headers, out ImportRowError? error)
    {
        error = null;
        var sheets = workbook.Worksheets.Where(worksheet => worksheet.RangeUsed() is not null).ToArray();
        if (sheets.Length != 1)
        {
            error = new ImportRowError(0, null, "El archivo debe contener exactamente una hoja de datos.");
            return null;
        }
        if (!HasHeaders(sheets[0], headers))
        {
            error = new ImportRowError(0, null, "La hoja no contiene los encabezados esperados. Usa la plantilla descargada.");
            return null;
        }
        return sheets[0];
    }

    public static string DetectFormat(XLWorkbook workbook)
    {
        var inventory = workbook.Worksheets.Any(sheet => HasHeaders(sheet, InventoryHeaders));
        var observations = workbook.Worksheets.Any(sheet => HasHeaders(sheet, ObservationHeaders));
        return (inventory, observations) switch
        {
            (true, false) => "inventory",
            (false, true) => "observations",
            (true, true) => throw new InvalidDataException("El libro contiene ambas plantillas. Carga un tipo de plantilla por archivo."),
            _ => throw new InvalidDataException("No se reconocieron los encabezados. Usa una de las plantillas disponibles.")
        };
    }

    public byte[] CreateTemplate(bool observationsOnly)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(observationsOnly ? "Observaciones" : "Inventario");
        var headers = observationsOnly ? new[] { ObservationBoxHeader, "ID", "OBSERVACION" } : InventoryHeaders;
        for (var index = 0; index < headers.Length; index++)
        {
            var cell = sheet.Cell(1, index + 1);
            cell.Value = headers[index];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#dbeafe");
        }
        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents(8, 48);
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static (Dictionary<string, int> Positions, int LastColumn, List<ImportRowError> Errors) ReadHeaders(IXLRow row,
        IReadOnlyList<string> expected, IReadOnlyList<string>? optional = null, bool ignoreUnknown = false)
    {
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        var errors = new List<ImportRowError>();
        var lastColumn = row.LastCellUsed()?.Address.ColumnNumber ?? 0;
        var normalizedExpected = expected.Concat(optional ?? []).Select(Normalize).ToHashSet(StringComparer.Ordinal);
        for (var column = 1; column <= lastColumn; column++)
        {
            var title = Normalize(Cell(row, column));
            if (title.Length == 0) continue;
            if (!normalizedExpected.Contains(title))
            {
                if (!ignoreUnknown)
                    errors.Add(new ImportRowError(row.RowNumber(), null, $"La columna '{Cell(row, column)}' no pertenece al formato esperado."));
            }
            else if (!positions.TryAdd(title, column))
                errors.Add(new ImportRowError(row.RowNumber(), null, $"La columna '{Cell(row, column)}' estÃ¡ repetida."));
        }
        foreach (var title in expected.Select(Normalize).Where(title => !positions.ContainsKey(title)))
            errors.Add(new ImportRowError(row.RowNumber(), null, $"Falta la columna obligatoria '{expected.First(item => Normalize(item) == title)}'."));
        return (positions, lastColumn, errors);
    }

    private static bool HasHeaders(IXLWorksheet worksheet, IReadOnlyList<string> expected)
    {
        var used = worksheet.RangeUsed();
        if (used is null) return false;
        var firstRow = used.FirstRow();
        var headers = Enumerable.Range(firstRow.FirstCell().Address.ColumnNumber,
                firstRow.LastCell().Address.ColumnNumber - firstRow.FirstCell().Address.ColumnNumber + 1)
            .Select(column => Normalize(Cell(worksheet.Row(firstRow.RowNumber()), column)))
            .ToHashSet(StringComparer.Ordinal);
        return expected.Select(Normalize).All(headers.Contains);
    }

    private static string Cell(IXLRow row, int column) => row.Cell(column).GetFormattedString(CultureInfo.GetCultureInfo("es-CO")).Trim();

    private static string Normalize(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var withoutAccents = new string(decomposed.Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark).ToArray());
        return Regex.Replace(withoutAccents, @"\s+", " ").Trim().ToUpperInvariant();
    }
}
