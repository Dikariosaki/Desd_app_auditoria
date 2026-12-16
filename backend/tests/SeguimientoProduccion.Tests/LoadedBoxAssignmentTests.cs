using ClosedXML.Excel;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Services;

namespace SeguimientoProduccion.Tests;

public sealed class LoadedBoxAssignmentTests
{
    [Theory]
    [InlineData("000003", "000003", true)]
    [InlineData("3", "000003", true)]
    [InlineData(" 000351 ", "351", true)]
    [InlineData("A12", "a12", true)]
    [InlineData("000003", "000004", false)]
    [InlineData("", "0", false)]
    public void SamePys_IgnoresCaseAndLeadingZeros(string left, string right, bool expected) =>
        Assert.Equal(expected, BoxCodes.SamePys(left, right));

    [Fact]
    public void LoadedBoxTemplate_ReadsBackWithLeadingZerosAndOptionalColumns()
    {
        var reader = new AssignmentSpreadsheetReader();
        using var workbook = new XLWorkbook(new MemoryStream(reader.CreateLoadedBoxTemplate()));
        var sheet = workbook.Worksheets.Single();
        sheet.Cell(2, 1).Value = "C2909";
        sheet.Cell(2, 2).Value = "000003";
        sheet.Cell(2, 3).Value = "Gutierrez Espinel Lina Maria";
        sheet.Cell(2, 4).Value = "1031173825";
        sheet.Cell(2, 6).Value = "AMANDA SANCHEZ";
        sheet.Cell(3, 1).Value = "I1993";
        sheet.Cell(3, 2).Value = "000351";
        sheet.Cell(3, 4).Value = "1031173825";

        var result = reader.ReadLoadedBoxes(workbook);

        Assert.Empty(result.Errors);
        Assert.Collection(result.Rows,
            first => Assert.Equal(("C2909", "000003", "1031173825", "AMANDA SANCHEZ"), (first.Box, first.PysBox, first.Document, first.Leader)),
            second => Assert.Equal(("I1993", "000351", ""), (second.Box, second.PysBox, second.Leader)));
    }

    [Fact]
    public void LoadedBoxSpreadsheet_RejectsMissingRequiredAndUnknownColumns()
    {
        var reader = new AssignmentSpreadsheetReader();
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Hoja");
        sheet.Cell(1, 1).Value = "Caja Proc";
        sheet.Cell(1, 2).Value = "OTRA";
        sheet.Cell(2, 1).Value = "C2909";

        var errors = reader.ReadLoadedBoxes(workbook).Errors.Select(error => error.Message).ToArray();

        Assert.Contains(errors, message => message.Contains("OTRA"));
        Assert.Contains(errors, message => message.Contains("CAJA PYS"));
        Assert.Contains(errors, message => message.Contains("DOCUMENTO"));
    }
}
