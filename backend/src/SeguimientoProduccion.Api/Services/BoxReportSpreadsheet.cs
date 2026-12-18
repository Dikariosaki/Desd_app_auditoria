using ClosedXML.Excel;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Api.Services;

/// <summary>Excel del reporte de cajas procesadas y faltantes: una fila por caja.</summary>
internal static class BoxReportSpreadsheet
{
    private static readonly string[] Headers =
        ["Caja PROC", "Caja PYS", "Estado", "Archivos", "Páginas", "TT imágenes", "Fecha cierre", "Supervisor", "Funcionario", "Origen", "NAS"];

    public static byte[] Create(IReadOnlyList<BoxReportRow> rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Cajas");
        for (var index = 0; index < Headers.Length; index++)
        {
            var cell = sheet.Cell(1, index + 1);
            cell.Value = Headers[index];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#dbeafe");
        }
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var line = index + 2;
            sheet.Cell(line, 1).SetValue(row.ProcessingBox);
            sheet.Cell(line, 2).SetValue(row.PysBox);   // texto: conserva los ceros a la izquierda (000020)
            sheet.Cell(line, 3).SetValue(row.Status);
            sheet.Cell(line, 4).SetValue(row.NasFiles);
            sheet.Cell(line, 5).SetValue(row.NasPages);
            sheet.Cell(line, 6).SetValue(row.NasPages);
            if (row.ClosedOn is { } closedOn)
            {
                var date = sheet.Cell(line, 7);
                date.SetValue(closedOn.ToDateTime(TimeOnly.MinValue));
                date.Style.DateFormat.Format = "dd-MMM";
            }
            sheet.Cell(line, 8).SetValue(row.Supervisor);
            sheet.Cell(line, 9).SetValue(row.Officials);
            sheet.Cell(line, 10).SetValue(row.Origin);
            sheet.Cell(line, 11).SetValue(row.InNas);
        }
        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents(8, 48);
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }
}
