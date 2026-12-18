using ClosedXML.Excel;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Tests;

public sealed class UserNamesTests
{
    [Theory]
    [InlineData("1007106371", "Juan", "Pérez", "Juan Pérez (1007106371)")]
    [InlineData("1007106371", " Juan ", null, "Juan (1007106371)")]
    [InlineData("1007106371", null, "Pérez", "Pérez (1007106371)")]
    [InlineData("1007106371", null, null, "1007106371")]
    [InlineData("1007106371", "  ", "", "1007106371")]
    public void Display_ShowsNameWithDocumentOrOnlyDocument(string username, string? first, string? last, string expected) =>
        Assert.Equal(expected, UserNames.Display(username, first, last));

    [Fact]
    public void AppUser_DisplayName_UsesNames() =>
        Assert.Equal("Ana Gómez (123)", new AppUser { Username = "123", FirstName = "Ana", LastName = "Gómez" }.DisplayName);

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("  Ana ", "Ana")]
    public void Clean_TrimsAndTurnsBlankIntoNull(string? value, string? expected) =>
        Assert.Equal(expected, UserNames.Clean(value));

    [Fact]
    public void Reader_ReadsRowsAndKeepsLeadingZeros()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Nombres");
        sheet.Cell(1, 1).Value = "usuario"; sheet.Cell(1, 2).Value = "Nombres"; sheet.Cell(1, 3).Value = "APELLIDOS";
        sheet.Cell(2, 1).SetValue("0012345"); sheet.Cell(2, 2).Value = "Ana María"; sheet.Cell(2, 3).Value = "Gómez";
        var result = new UserNamesSpreadsheetReader().Read(workbook);
        Assert.Empty(result.Errors);
        var row = Assert.Single(result.Rows);
        Assert.Equal(("0012345", "Ana María", "Gómez"), (row.Username, row.FirstName, row.LastName));
    }

    [Fact]
    public void Reader_RejectsMissingColumn()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Nombres");
        sheet.Cell(1, 1).Value = "USUARIO"; sheet.Cell(1, 2).Value = "NOMBRES";
        sheet.Cell(2, 1).Value = "1"; sheet.Cell(2, 2).Value = "Ana";
        var result = new UserNamesSpreadsheetReader().Read(workbook);
        Assert.Contains(result.Errors, error => error.Message.Contains("APELLIDOS"));
    }

    [Fact]
    public void Template_ContainsExpectedHeaders()
    {
        using var stream = new MemoryStream(new UserNamesSpreadsheetReader().CreateTemplate());
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheet(1);
        Assert.Equal(["USUARIO", "NOMBRES", "APELLIDOS"], [sheet.Cell(1, 1).GetString(), sheet.Cell(1, 2).GetString(), sheet.Cell(1, 3).GetString()]);
    }
}
