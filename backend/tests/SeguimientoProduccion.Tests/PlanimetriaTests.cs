using ClosedXML.Excel;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;

namespace SeguimientoProduccion.Tests;

public sealed class PlanimetriaTests
{
    private static readonly Actor Admin = new(1, "admin", true, 1, true);
    private static readonly Actor Leader = new(2, "admin", true, 1);

    [Theory]
    [InlineData("00000005.pdf", "00000005")]
    [InlineData("I2318/00000007.pdf", "00000007")]
    [InlineData(@"C:\cargas\I2318\123456_20261201_114220.pdf", "123456")]
    [InlineData("12345", "12345")]
    [InlineData("portada.pdf", null)]
    [InlineData("CAJA_C2850.pdf", null)]
    [InlineData("", null)]
    public void FileRecordId_TakesTheNumericIdFromTheFileName(string fileName, string? expected) =>
        Assert.Equal(expected, PlanimetriaService.FileRecordId(fileName));

    [Fact]
    public void PlanimetriaSpreadsheet_KeepsLeadingZerosReadsTheLeaderAndIgnoresOtherColumns()
    {
        var reader = new ProductionSpreadsheetReader();
        using var template = new XLWorkbook(new MemoryStream(reader.CreatePlanimetriaTemplate()));
        var sheet = template.Worksheets.Single();
        sheet.Cell(2, 1).Value = "000001";
        sheet.Cell(2, 2).Value = "C2836";
        sheet.Cell(3, 1).Value = "000002";
        sheet.Cell(3, 2).Value = "C2841";

        var result = reader.ReadPlanimetria(template);

        Assert.Empty(result.Errors);
        Assert.Collection(result.Rows,
            first => Assert.Equal(("000001", "C2836"), (first.PysBox, first.CentralArchive)),
            second => Assert.Equal(("000002", "C2841"), (second.PysBox, second.CentralArchive)));

        sheet.Cell(2, 3).Value = "ANA PEREZ";
        sheet.Cell(1, 4).Value = "OTRA";
        sheet.Cell(3, 4).Value = "se ignora";

        var withLeader = reader.ReadPlanimetria(template);

        Assert.Empty(withLeader.Errors);
        Assert.Equal(["ANA PEREZ", ""], withLeader.Rows.Select(row => row.Leader));
    }

    [Fact]
    public async Task Import_SavesTheLeaderOfNewAndExistingBoxes()
    {
        var repository = new FakePlanimetria([new("000001", "C2836")]);
        var service = new PlanimetriaService(repository, null!);

        var result = await service.ImportAsync(
            [new(2, "000001", "C2836", "ANA PEREZ"), new(3, "000002", "C2841")], Admin, CancellationToken.None);

        Assert.Equal(new BoxLeader("000001", "C2836", "ANA PEREZ"), Assert.Single(repository.Leaders));
        Assert.Equal(["Cargado", "Rechazado"], result.Value!.Rows!.Select(row => row.Status));
    }

    [Fact]
    public void BoxTemplate_ComesPrefilledAndReadsBackAsInventoryRows()
    {
        var reader = new ProductionSpreadsheetReader();
        var bytes = reader.CreateBoxTemplate("000020", "C2850", ["00000001", "00000002"]);
        using var workbook = new XLWorkbook(new MemoryStream(bytes));

        var result = reader.ReadBoxInventory(workbook);

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Rows.Count);
        Assert.All(result.Rows, row => Assert.Equal(("000020", "C2850"), (row.PysBox, row.ProcessingBox)));
        Assert.Equal(["00000001", "00000002"], result.Rows.Select(row => row.Id));
    }

    [Fact]
    public async Task Import_AddsNewOmitsIdenticalAndRejectsConflicts()
    {
        var repository = new FakePlanimetria([new("000001", "C2836")]);
        var service = new PlanimetriaService(repository, null!);
        var rows = new PlanimetriaSpreadsheetRow[]
        {
            new(2, "000001", "C2836", "ANA"),   // idéntica: se omite
            new(3, "000002", "C2841", "ANA"),   // nueva
            new(4, "000009", "C2836", "ANA"),   // el archivo central ya tiene otro PYS
            new(5, "000002", "C2999", "ANA"),   // el PYS ya tiene otro archivo central (agregado en la fila 3)
            new(6, "", "C3000", "ANA"),         // incompleta
        };

        var result = await service.ImportAsync(rows, Admin, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var summary = result.Value!;
        Assert.False(summary.Succeeded);
        Assert.Equal((5, 1, 3), (summary.TotalRows, summary.AcceptedRows, summary.RejectedRows));
        Assert.Equal(["Omitido", "Cargado", "Rechazado", "Rechazado", "Rechazado"], summary.Rows!.Select(row => row.Status));
        Assert.Equal(new PlanimetriaPair("000002", "C2841"), Assert.Single(repository.Added));
    }

    [Fact]
    public async Task Import_IsOnlyForTheAdministrator()
    {
        var service = new PlanimetriaService(new FakePlanimetria([]), null!);

        var result = await service.ImportAsync([new(2, "000001", "C2836")], Leader, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(403, result.StatusCode);
    }

    [Fact]
    public async Task AssociateBox_RequiresTheBoxInPlanimetriaAndOutsideTheInventory()
    {
        var repository = new FakePlanimetria([new("000020", "C2850")]);
        var service = new PlanimetriaService(repository, null!);
        var row = new ProductionSpreadsheetRow(2, "", "000020", "C2850", "00000001", "", "", "", "", "", "", "");

        var unknown = await service.AssociateBoxAsync("C9999", "x.xlsx", [row], Admin, CancellationToken.None);
        Assert.Equal(422, unknown.StatusCode);

        repository.InventoryBoxes.Add("C2850");
        var existing = await service.AssociateBoxAsync("C2850", "x.xlsx", [row], Admin, CancellationToken.None);
        Assert.Equal(409, existing.StatusCode);
    }

    [Fact]
    public async Task AssociateBox_LoadsNothingWhenARowDoesNotMatchThePlanimetria()
    {
        var service = new PlanimetriaService(new FakePlanimetria([new("000020", "C2850")]), null!);
        var good = new ProductionSpreadsheetRow(2, "", "000020", "C2850", "00000001", "", "", "", "", "", "", "");
        var wrongPys = good with { RowNumber = 3, PysBox = "000021", Id = "00000002" };
        var wrongBox = good with { RowNumber = 4, ProcessingBox = "C2851", Id = "00000003" };

        var result = await service.AssociateBoxAsync("C2850", "x.xlsx", [good, wrongPys, wrongBox], Admin, CancellationToken.None);

        var summary = result.Value!;
        Assert.False(summary.Succeeded);
        Assert.Equal(0, summary.AcceptedRows);
        Assert.Equal([3, 4], summary.Errors.Select(error => error.RowNumber));
    }

    private sealed class FakePlanimetria(IReadOnlyList<PlanimetriaPair> existing) : IPlanimetriaRepository
    {
        public List<PlanimetriaPair> Added { get; } = [];
        public List<BoxLeader> Leaders { get; } = [];
        public Task CreateBoxAsync(PlanimetriaPair pair, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyDictionary<string, BoxLeaderOutcome>> AssignLeadersAsync(IReadOnlyList<BoxLeader> leaders, int userId,
            CancellationToken cancellationToken)
        {
            Leaders.AddRange(leaders);
            return Task.FromResult<IReadOnlyDictionary<string, BoxLeaderOutcome>>(
                leaders.ToDictionary(item => item.CentralArchive, _ => new BoxLeaderOutcome(true)));
        }
        public HashSet<string> InventoryBoxes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Task<PlanimetriaPage> ListAsync(string? query, int page, int pageSize, CancellationToken cancellationToken) =>
            Task.FromResult(new PlanimetriaPage([], page, pageSize, 0, 0));
        public Task<IReadOnlyList<PlanimetriaPair>> GetPairsAsync(CancellationToken cancellationToken) => Task.FromResult(existing);
        public Task<PlanimetriaPair?> FindByCentralAsync(string centralArchive, CancellationToken cancellationToken) =>
            Task.FromResult(existing.FirstOrDefault(pair => pair.CentralArchive.Equals(centralArchive, StringComparison.OrdinalIgnoreCase)));
        public Task AddAsync(IReadOnlyList<PlanimetriaPair> pairs, int userId, CancellationToken cancellationToken)
        {
            Added.AddRange(pairs);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<PendingBox>> GetPendingBoxesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PendingBox>>([]);
        public Task<IReadOnlyList<string>> GetBoxFileNamesAsync(string code, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([]);
        public Task<bool> BoxExistsAsync(string code, CancellationToken cancellationToken) => Task.FromResult(InventoryBoxes.Contains(code));
    }
}
