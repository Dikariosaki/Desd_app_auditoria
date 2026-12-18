using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using SeguimientoProduccion.Application.Contracts;

namespace SeguimientoProduccion.Api.Services;

internal static class InventorySpreadsheet
{
    private static readonly string[] Headers =
    [
        "Estado de caja", "Estado de archivo", "Caja PROC", "Caja PYS", "ID de producción", "Recepción PYS",
        "Serie o subserie", "Unidad de conservación", "Tipo", "Número", "Observaciones", "Adicional", "Líder",
        "Responsable", "ID de resultado", "Colección", "Estado de carga", "Archivo", "Ruta", "Origen", "Páginas",
        "Tamaño (bytes)", "Creación del archivo (UTC)", "Formato", "DPI horizontal", "DPI vertical", "OCR", "Compresión", "ID de archivo", "ID de tarea", "ID de empresa", "Archivos NAS de la caja", "Páginas NAS de la caja"
    ];

    public static async Task<Stream> CreateAsync(IAsyncEnumerable<InventoryExportRow> rows,
        IReadOnlyDictionary<string, NasBoxTotal> nasByBox, CancellationToken cancellationToken)
    {
        var stream = new FileStream(Path.Combine(Path.GetTempPath(), $"inventario-{Guid.NewGuid():N}.xlsx"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);

        try
        {
            using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
            {
                var workbook = document.AddWorkbookPart();
                workbook.Workbook = new Workbook();
                var sheets = workbook.Workbook.AppendChild(new Sheets());
                uint sheetId = 0;
                await using var reader = rows.GetAsyncEnumerator(cancellationToken);
                var hasRow = await reader.MoveNextAsync();
                foreach (var completed in new[] { true, false })
                {
                    var partNumber = 0;
                    do
                    {
                        var part = workbook.AddNewPart<WorksheetPart>();
                        var label = completed ? "Cajas realizadas" : "Cajas pendientes";
                        sheets.Append(new Sheet
                        {
                            Id = workbook.GetIdOfPart(part), SheetId = ++sheetId,
                            Name = ++partNumber == 1 ? label : $"{label} {partNumber}"
                        });
                        using var writer = OpenXmlWriter.Create(part);
                        writer.WriteStartElement(new Worksheet());
                        writer.WriteStartElement(new SheetData());
                        WriteRow(writer, Headers);
                        var rowNumber = 1;
                        while (hasRow && reader.Current.BoxCompleted == completed && rowNumber < 1_048_576)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var row = reader.Current;
                            nasByBox.TryGetValue(row.ProcessingBox.Trim(), out var nas);
                            WriteRow(writer,
                            [
                                label, row.FileProcessed ? "Procesado" : "Pendiente", row.ProcessingBox, row.PysBox,
                                row.RecordId, row.ReceptionDate, row.Series, row.StorageUnit, row.RecordType, row.RecordNumber,
                                row.Observations, row.Additional, row.Leader, row.AssignedTo, row.ResultId, row.CollectionId,
                                row.LoadStatus, row.FileName, row.FilePath, row.Source, row.Pages, row.SizeBytes,
                                row.FileCreatedAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                                row.FileFormat, row.DpiX, row.DpiY, row.HasOcr.HasValue ? row.HasOcr.Value ? "Sí" : "No" : null,
                                row.Compression, row.FileId, row.TaskId, row.EmpresaId, nas?.Files, nas?.Pages
                            ]);
                            rowNumber++;
                            hasRow = await reader.MoveNextAsync();
                        }
                        writer.WriteEndElement();
                        writer.WriteEndElement();
                    } while (hasRow && reader.Current.BoxCompleted == completed);
                }
                workbook.Workbook.Save();
            }

            stream.Position = 0;
            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    private static void WriteRow(OpenXmlWriter writer, IReadOnlyList<object?> values)
    {
        writer.WriteStartElement(new Row());
        foreach (var value in values)
        {
            if (value is int or long or double)
                writer.WriteElement(new Cell { DataType = CellValues.Number, CellValue = new CellValue(Convert.ToString(value, CultureInfo.InvariantCulture)!) });
            else
            {
                var text = value?.ToString() ?? "";
                writer.WriteElement(new Cell { DataType = CellValues.InlineString,
                    InlineString = new InlineString(new Text(text.Length > 32767 ? text[..32767] : text) { Space = SpaceProcessingModeValues.Preserve }) });
            }
        }
        writer.WriteEndElement();
    }
}
