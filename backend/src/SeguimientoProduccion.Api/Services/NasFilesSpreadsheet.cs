using ClosedXML.Excel;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Api.Services;

/// <summary>Excel "Cajas con archivos": una fila por archivo del NAS, con su caja, líder y digitalizador.</summary>
internal static class NasFilesSpreadsheet
{
    private static readonly string[] Headers = ["Caja PROC", "Caja PYS", "Archivo", "Páginas", "Fecha del archivo", "Líder", "Digitalizador", "Usuario de red", "NAS"];

    public static byte[] Create(IReadOnlyList<NasFileRow> rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Cajas con archivos");
        for (var index = 0; index < Headers.Length; index++)
        {
            var cell = sheet.Cell(1, index + 1);
            cell.Value = Headers[index];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#dbeafe");
        }
        sheet.Column(2).Style.NumberFormat.Format = "@";
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var line = index + 2;
            sheet.Cell(line, 1).SetValue(row.BoxKey);
            sheet.Cell(line, 2).SetValue(row.PysBox ?? "");
            sheet.Cell(line, 3).SetValue(row.FileName);
            if (row.Pages is { } pages) sheet.Cell(line, 4).SetValue(pages);
            if (row.FileMtime is { } modified)
            {
                sheet.Cell(line, 5).SetValue(modified);
                sheet.Cell(line, 5).Style.DateFormat.Format = "yyyy-MM-dd HH:mm";
            }
            sheet.Cell(line, 6).SetValue(row.Leader ?? "");
            sheet.Cell(line, 7).SetValue(row.Digitizer ?? "");
            sheet.Cell(line, 8).SetValue(row.NetworkUser ?? "");
            sheet.Cell(line, 9).SetValue(row.InNas);
        }
        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents(8, 45);
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }
}
