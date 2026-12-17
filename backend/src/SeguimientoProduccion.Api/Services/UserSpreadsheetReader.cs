using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Api.Services;

/// <summary>Fila del Excel de usuarios: USUARIO (la cédula) y ROL (Digitalizador o Líder).</summary>
public sealed record UserSpreadsheetRow(int RowNumber, string Username, string Role, bool HasFormula = false);

/// <summary>Excel para crear cuentas masivamente. La contraseña inicial es el rol seguido del usuario (digitalizador1007106371).</summary>
public sealed class UserSpreadsheetReader
{
    private static readonly string[] Headers = ["USUARIO", "ROL"];

    public byte[] CreateTemplate()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Usuarios");
        for (var index = 0; index < Headers.Length; index++)
        {
            var cell = sheet.Cell(1, index + 1);
            cell.Value = Headers[index];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#dbeafe");
        }
        sheet.Column(1).Style.NumberFormat.Format = "@";   // texto: conserva ceros a la izquierda
        sheet.SheetView.FreezeRows(1);
        sheet.Column(1).Width = 20;
        sheet.Column(2).Width = 16;
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    public SpreadsheetParseResult<UserSpreadsheetRow> Read(XLWorkbook workbook)
    {
        var sheets = workbook.Worksheets.Where(sheet => sheet.RangeUsed() is not null).ToArray();
        if (sheets.Length != 1) return new([], [new ImportRowError(0, null, "El archivo debe contener una sola hoja con datos.")]);
        var sheet = sheets[0];
        var used = sheet.RangeUsed()!;
        var headerRow = used.FirstRow().RowNumber();
        var lastRow = used.LastRow().RowNumber();
        if (lastRow - headerRow > 2_000) return new([], [new ImportRowError(0, null, "El archivo supera el límite de 2 000 filas.")]);
        if (sheet.Row(headerRow).Cells().Any(cell => cell.HasFormula))
            return new([], [new ImportRowError(headerRow, null, "No se admiten fórmulas en los encabezados.")]);

        var lastColumn = sheet.Row(headerRow).LastCellUsed()?.Address.ColumnNumber ?? 0;
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        var errors = new List<ImportRowError>();
        for (var column = 1; column <= lastColumn; column++)
        {
            var header = Normalize(Cell(sheet.Row(headerRow), column));
            if (header.Length == 0) continue;
            if (!Headers.Contains(header)) errors.Add(new(headerRow, null, $"La columna '{Cell(sheet.Row(headerRow), column)}' no pertenece al formato esperado."));
            else if (!positions.TryAdd(header, column)) errors.Add(new(headerRow, null, $"La columna '{Cell(sheet.Row(headerRow), column)}' está repetida."));
        }
        foreach (var required in Headers)
            if (!positions.ContainsKey(required)) errors.Add(new(headerRow, null, $"Falta la columna obligatoria '{required}'."));
        if (errors.Count != 0) return new([], errors);

        var rows = new List<UserSpreadsheetRow>();
        for (var rowNumber = headerRow + 1; rowNumber <= lastRow; rowNumber++)
        {
            var row = sheet.Row(rowNumber);
            if (row.Cells(1, lastColumn).All(cell => cell.IsEmpty())) continue;
            rows.Add(new(rowNumber, Cell(row, positions["USUARIO"]), Cell(row, positions["ROL"]),
                row.Cells(1, lastColumn).Any(cell => cell.HasFormula)));
        }
        return new(rows, []);
    }

    /// <summary>Rol de la cuenta ("user" o "admin") y prefijo de su contraseña inicial; null si el rol no se reconoce.</summary>
    public static (string Role, string PasswordPrefix)? ParseRole(string value) => Normalize(value) switch
    {
        "DIGITADOR" or "DIGITALIZADOR" or "USUARIO" or "USER" => ("user", "digitalizador"),
        "LIDER" or "LIDER OPERATIVO" or "ADMIN" or "COORDINADOR" => ("admin", "lider"),
        _ => null
    };

    private static string Cell(IXLRow row, int column) => row.Cell(column).GetFormattedString(CultureInfo.InvariantCulture).Trim();

    private static string Normalize(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var plain = new string(decomposed.Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark).ToArray());
        return string.Join(' ', plain.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
    }
}
