using ClosedXML.Excel;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Api.Services;

/// <summary>Excel por página de una caja: una fila por cada resultado de modelo que supera el nivel de confianza.</summary>
internal static class BoxPageSpreadsheet
{
    private static readonly string[] Headers = ["Caja", "Líder", "Digitalizador", "Archivo", "Página", "Confianza",
        "Clase", "Modelo", "Tiempo de inferencia", "Ruta"];

    public static byte[] Create(IReadOnlyList<BoxPageRow> rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Detalle");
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
            sheet.Cell(line, 1).SetValue(row.Box);
            sheet.Cell(line, 2).SetValue(row.Leader);
            sheet.Cell(line, 3).SetValue(row.Digitizer);
            sheet.Cell(line, 4).SetValue(row.FileName);
            sheet.Cell(line, 5).SetValue(row.Page);
            sheet.Cell(line, 6).SetValue(row.Confidence / 100);
            sheet.Cell(line, 7).SetValue(row.ClassName);
            sheet.Cell(line, 8).SetValue(row.Model);
            if (row.InferenceSeconds is { } seconds) sheet.Cell(line, 9).SetValue(seconds);
            sheet.Cell(line, 10).SetValue(row.FilePath);
        }
        sheet.Column(6).Style.NumberFormat.Format = "0.00%";
        if (rows.Count > 0)
        {
            var summary = workbook.Worksheets.Add("Resumen NAS");
            string[] labels = ["Caja", "Archivos en NAS", "Páginas en NAS"];
            for (var index = 0; index < labels.Length; index++)
            {
                var cell = summary.Cell(1, index + 1);
                cell.Value = labels[index];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#dbeafe");
            }
            summary.Cell(2, 1).SetValue(rows[0].Box);
            summary.Cell(2, 2).SetValue(rows[0].NasFiles);
            summary.Cell(2, 3).SetValue(rows[0].NasPages);
            summary.Columns().AdjustToContents(8, 30);
        }
        sheet.SheetView.FreezeRows(1);
        double[] widths = [10, 26, 14, 24, 8, 11, 26, 11, 20, 70];
        for (var index = 0; index < widths.Length; index++) sheet.Column(index + 1).Width = widths[index];
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }
}
