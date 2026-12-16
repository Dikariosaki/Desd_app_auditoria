using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Api.Services;

public sealed class AssignmentSpreadsheetReader
{
    public SpreadsheetParseResult<AssignmentSpreadsheetRow> ReadCoordinatorAssignments(XLWorkbook workbook) =>
        ReadAssignments(workbook, coordinator: true);

    public SpreadsheetParseResult<AssignmentSpreadsheetRow> ReadAssignments(XLWorkbook workbook, bool coordinator = false)
    {
        var sheets = workbook.Worksheets.Where(sheet => sheet.RangeUsed() is not null).ToArray();
        if (sheets.Length != 1) return new([], [new ImportRowError(0, null, "El archivo debe contener una sola hoja con datos.")]);
        var sheet = sheets[0];
        var used = sheet.RangeUsed()!;
        var headerRow = used.FirstRow().RowNumber();
        var lastRow = used.LastRow().RowNumber();
        if (lastRow - headerRow > 10_000)
            return new([], [new ImportRowError(0, null, "El archivo supera el límite de 10 000 filas.")]);
        if (sheet.Row(headerRow).Cells().Any(cell => cell.HasFormula))
            return new([], [new ImportRowError(headerRow, null, "No se admiten fórmulas en los encabezados.")]);

        var lastColumn = sheet.Row(headerRow).LastCellUsed()?.Address.ColumnNumber ?? 0;
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        var errors = new List<ImportRowError>();
        for (var column = 1; column <= lastColumn; column++)
        {
            var header = Normalize(Cell(sheet.Row(headerRow), column));
            if (header.Length == 0) continue;
            var canonical = header is "CAJA" or "CAJA PROC" ? "CAJA PROC" : coordinator && header == "COORDINADOR" ? "USUARIO" : header;
            if (canonical is not ("CAJA PROC" or "USUARIO" or "OBSERVACION") && (coordinator || canonical != "ID"))
                errors.Add(new(headerRow, null, $"La columna '{Cell(sheet.Row(headerRow), column)}' no pertenece al formato esperado."));
            else if (!positions.TryAdd(canonical, column))
                errors.Add(new(headerRow, null, $"La columna '{Cell(sheet.Row(headerRow), column)}' está repetida."));
        }
        foreach (var required in new[] { "CAJA PROC", "USUARIO" })
            if (!positions.ContainsKey(required))
                errors.Add(new(headerRow, null, $"Falta la columna obligatoria '{(coordinator && required == "USUARIO" ? "COORDINADOR" : required)}'."));
        if (errors.Count != 0) return new([], errors);

        var rows = new List<AssignmentSpreadsheetRow>();
        for (var rowNumber = headerRow + 1; rowNumber <= lastRow; rowNumber++)
        {
            var row = sheet.Row(rowNumber);
            if (row.Cells(1, lastColumn).All(cell => cell.IsEmpty())) continue;
            string? Value(string name) => positions.TryGetValue(name, out var column) ? Cell(row, column) : null;
            var id = Value("ID");
            rows.Add(new(rowNumber, Value("CAJA PROC") ?? "", string.IsNullOrWhiteSpace(id) ? null : id,
                Value("USUARIO") ?? "", Value("OBSERVACION"), row.Cells(1, lastColumn).Any(cell => cell.HasFormula)));
        }
        return new(rows, []);
    }

    private static readonly string[] LoadedBoxHeaders = ["CAJA PROC", "CAJA PYS", "NOMBRE", "DOCUMENTO", "FECHA ENTREGA", "LIDER"];

    /// <summary>Excel de cajas cargadas sin asignar: CAJA PROC, CAJA PYS y DOCUMENTO son obligatorias; NOMBRE, FECHA ENTREGA y LIDER opcionales.</summary>
    public SpreadsheetParseResult<LoadedBoxRow> ReadLoadedBoxes(XLWorkbook workbook)
    {
        var sheets = workbook.Worksheets.Where(sheet => sheet.RangeUsed() is not null).ToArray();
        if (sheets.Length != 1) return new([], [new ImportRowError(0, null, "El archivo debe contener una sola hoja con datos.")]);
        var sheet = sheets[0];
        var used = sheet.RangeUsed()!;
        var headerRow = used.FirstRow().RowNumber();
        var lastRow = used.LastRow().RowNumber();
        if (lastRow - headerRow > 10_000)
            return new([], [new ImportRowError(0, null, "El archivo supera el límite de 10 000 filas.")]);
        if (sheet.Row(headerRow).Cells().Any(cell => cell.HasFormula))
            return new([], [new ImportRowError(headerRow, null, "No se admiten fórmulas en los encabezados.")]);

        var lastColumn = sheet.Row(headerRow).LastCellUsed()?.Address.ColumnNumber ?? 0;
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        var errors = new List<ImportRowError>();
        for (var column = 1; column <= lastColumn; column++)
        {
            var header = Normalize(Cell(sheet.Row(headerRow), column));
            if (header.Length == 0) continue;
            var canonical = header switch { "CAJA" => "CAJA PROC", "CEDULA" => "DOCUMENTO", "JEFE" or "LIDER OPERATIVO" => "LIDER", _ => header };
            if (!LoadedBoxHeaders.Contains(canonical))
                errors.Add(new(headerRow, null, $"La columna '{Cell(sheet.Row(headerRow), column)}' no pertenece al formato esperado."));
            else if (!positions.TryAdd(canonical, column))
                errors.Add(new(headerRow, null, $"La columna '{Cell(sheet.Row(headerRow), column)}' está repetida."));
        }
        foreach (var required in new[] { "CAJA PROC", "CAJA PYS", "DOCUMENTO" })
            if (!positions.ContainsKey(required)) errors.Add(new(headerRow, null, $"Falta la columna obligatoria '{required}'."));
        if (errors.Count != 0) return new([], errors);

        var rows = new List<LoadedBoxRow>();
        for (var rowNumber = headerRow + 1; rowNumber <= lastRow; rowNumber++)
        {
            var row = sheet.Row(rowNumber);
            if (row.Cells(1, lastColumn).All(cell => cell.IsEmpty())) continue;
            string Value(string name) => positions.TryGetValue(name, out var column) ? Cell(row, column) : "";
            rows.Add(new(rowNumber, Value("CAJA PROC"), Value("CAJA PYS"), Value("NOMBRE"), Value("DOCUMENTO"), Value("LIDER"),
                row.Cells(1, lastColumn).Any(cell => cell.HasFormula)));
        }
        return new(rows, []);
    }

    public byte[] CreateLoadedBoxTemplate()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Cajas cargadas");
        for (var index = 0; index < LoadedBoxHeaders.Length; index++)
        {
            var cell = sheet.Cell(1, index + 1);
            cell.Value = LoadedBoxHeaders[index];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#dbeafe");
        }
        // Texto para conservar los ceros de CAJA PYS y la cédula.
        sheet.Column(2).Style.NumberFormat.Format = "@";
        sheet.Column(4).Style.NumberFormat.Format = "@";
        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents(8, 48);
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    /// <summary>Plantilla de asignación prellenada con las cajas y expedientes del líder operativo; solo falta completar USUARIO.</summary>
    public byte[] CreateCoordinatorRecordsTemplate(IReadOnlyList<CoordinatorRecordRow> records)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Asignaciones");
        string[] headers = ["CAJA PROC", "ID", "USUARIO", "OBSERVACION"];
        for (var index = 0; index < headers.Length; index++)
        {
            var cell = sheet.Cell(1, index + 1);
            cell.Value = headers[index];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#dbeafe");
        }
        for (var index = 0; index < records.Count; index++)
        {
            var row = index + 2;
            sheet.Cell(row, 1).SetValue(records[index].Box);
            sheet.Cell(row, 2).SetValue(records[index].Id);
            sheet.Cell(row, 3).SetValue(records[index].AssignedUsername ?? "");
        }
        sheet.Column(3).Style.Fill.BackgroundColor = XLColor.FromHtml("#fef9c3");
        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents(8, 48);
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    public byte[] CreateCoordinatorTemplate() => CreateAssignmentTemplate(coordinator: true);

    public byte[] CreateAssignmentTemplate(bool coordinator = false)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(coordinator ? "Líderes operativos" : "Asignaciones");
        var headers = coordinator ? new[] { "CAJA PROC", "COORDINADOR", "OBSERVACION" }
            : new[] { "CAJA PROC", "ID", "USUARIO", "OBSERVACION" };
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

    private static string Cell(IXLRow row, int column) => row.Cell(column).GetFormattedString(CultureInfo.InvariantCulture).Trim();

    private static string Normalize(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var withoutAccents = new string(decomposed.Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark).ToArray());
        return Regex.Replace(withoutAccents, @"\s+", " ").Trim().ToUpperInvariant();
    }
}
