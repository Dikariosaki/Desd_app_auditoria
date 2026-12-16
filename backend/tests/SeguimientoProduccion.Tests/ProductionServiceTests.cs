using Microsoft.EntityFrameworkCore;
using ClosedXML.Excel;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Infrastructure.Persistence;
using SeguimientoProduccion.Infrastructure.Security;
using BC = BCrypt.Net.BCrypt;

namespace SeguimientoProduccion.Tests;

public sealed class ProductionServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void InventorySpreadsheet_PreservesTextAndAcceptsPartialDateWithoutInferringYear()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Inventario");
        WriteInventoryHeaders(sheet);
        sheet.Cell(2, 1).Value = "26-nov";
        sheet.Cell(2, 2).Value = "000001";
        sheet.Cell(2, 4).Value = "00000042";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var result = new ProductionSpreadsheetReader().ReadInventory(stream);

        Assert.Empty(result.Errors);
        var row = Assert.Single(result.Rows);
        Assert.Equal("26-nov", row.ReceptionDate);
        Assert.Equal("000001", row.PysBox);
        Assert.Equal("00000042", row.Id);
    }

    [Fact]
    public void InventorySpreadsheet_RejectsMultipleDataSheets()
    {
        using var workbook = new XLWorkbook();
        var first = workbook.Worksheets.Add("Inventario");
        WriteInventoryHeaders(first);
        var second = workbook.Worksheets.Add("Otra hoja");
        second.Cell(1, 1).Value = "Datos adicionales";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var result = new ProductionSpreadsheetReader().ReadInventory(stream);

        Assert.Empty(result.Rows);
        Assert.Contains(result.Errors, error => error.Message.Contains("exactamente una hoja", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void InventorySpreadsheet_RejectsFormulaCells()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Inventario");
        WriteInventoryHeaders(sheet);
        sheet.Cell(2, 4).FormulaA1 = "1+1";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var result = new ProductionSpreadsheetReader().ReadInventory(stream);

        Assert.Empty(result.Rows);
        Assert.Contains(result.Errors, error => error.Message.Contains("No se admiten", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ObservationSpreadsheet_ParsesRequiredColumnsAndFlagsFormulaRows()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Observaciones");
        sheet.Cell(1, 1).Value = " id ";
        sheet.Cell(1, 2).Value = " observacion ";
        sheet.Cell(2, 1).Value = "00000042";
        sheet.Cell(2, 2).Value = "Revisar expediente";
        sheet.Cell(3, 1).Value = "formula";
        sheet.Cell(3, 2).FormulaA1 = "\"No guardar\"";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var result = new ProductionSpreadsheetReader().ReadObservations(stream);

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal("00000042", result.Rows[0].Id);
        Assert.Equal("Revisar expediente", result.Rows[0].Observation);
        Assert.True(result.Rows[1].HasFormula);
    }

    [Fact]
    public void AssignmentSpreadsheet_AcceptsCajaAliasOptionalIdAndNormalizedHeaders()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Asignaciones");
        sheet.Cell(1, 1).Value = "caja";
        sheet.Cell(1, 2).Value = "usuario";
        sheet.Cell(1, 3).Value = "observación";
        sheet.Cell(2, 1).Value = " Caja 07 ";
        sheet.Cell(2, 2).Value = "analista";
        sheet.Cell(2, 3).Value = "Revisar permisos";

        var result = new AssignmentSpreadsheetReader().ReadAssignments(workbook);

        Assert.Empty(result.Errors);
        var row = Assert.Single(result.Rows);
        Assert.Equal("Caja 07", row.Box);
        Assert.Null(row.Id);
        Assert.Equal("analista", row.User);
        Assert.Equal("Revisar permisos", row.Observation);
    }

    [Fact]
    public void AssignmentSpreadsheet_TemplateUsesTheSupportedHeaders()
    {
        var bytes = new AssignmentSpreadsheetReader().CreateAssignmentTemplate();
        using var stream = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(stream);

        var result = new AssignmentSpreadsheetReader().ReadAssignments(workbook);

        Assert.Empty(result.Errors);
        Assert.Empty(result.Rows);
    }

    [Fact]
    public void AssignmentSpreadsheet_RejectsFormulasAndUnknownHeaders()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Asignaciones");
        sheet.Cell(1, 1).Value = "CAJA PROC";
        sheet.Cell(1, 2).Value = "USUARIO";
        sheet.Cell(1, 3).Value = "EXTRA";
        sheet.Cell(2, 1).Value = "Caja 07";
        sheet.Cell(2, 2).Value = "analista";
        sheet.Cell(2, 3).FormulaA1 = "1+1";

        var result = new AssignmentSpreadsheetReader().ReadAssignments(workbook);

        Assert.Contains(result.Errors, error => error.Message.Contains("EXTRA", StringComparison.Ordinal));
        Assert.Empty(result.Rows);

        sheet.Cell(1, 3).Value = "OBSERVACION";
        sheet.Cell(2, 3).FormulaA1 = "1+1";
        var formulaResult = new AssignmentSpreadsheetReader().ReadAssignments(workbook);
        Assert.True(Assert.Single(formulaResult.Rows).HasFormula);
    }

    [Fact]
    public async Task ImportInventory_PreservesTextAndDoesNotInventYearForPartialDate()
    {
        await using var db = CreateDb();
        db.Users.Add(User(10, "operator"));
        db.EmpresaUsuarios.Add(new EmpresaUsuario { EmpresaId = -1, UserId = 10, IsActive = true, LeaderKey = "ELKIN A. LOPEZ" });
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var result = await service.ImportInventoryAsync("entrada.xlsx", [Row("99959", reception: "26-nov", box: "000001")],
            new Actor(10, "user", false), CancellationToken.None);

        var record = await db.Entries.Include(entry => entry.Import).SingleAsync();
        Assert.True(result.Succeeded);
        Assert.Equal("000001", record.PysBox);
        Assert.Equal("26-nov", record.ReceptionDateRaw);
        Assert.Null(record.ReceptionDate);
        Assert.Equal(10, record.AssignedUserId);
        Assert.Equal(Now, record.AssignedAt);
        Assert.Equal(10, record.ImportedByUserId);
        Assert.Equal(Now, record.ImportedAt);
        Assert.Equal(1, await db.Events.CountAsync(item => item.TargetUserId != null));
    }

    [Fact]
    public async Task ImportInventory_LoadsNewRowsAndReportsExistingAndRepeatedIdsWithReason()
    {
        await using var db = CreateDb();
        db.Users.Add(User(10, "operator"));
        db.Entries.Add(InBox(Filled(Entry("already-there", 10)), "C2836"));
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var result = await service.ImportInventoryAsync("entrada.xlsx",
            [Row("new-id", row: 2), Row("already-there", row: 3), Row("new-id", row: 4), Row("", row: 5)],
            new Actor(10, "user", false), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal((4, 1, 3), (result.TotalRows, result.AcceptedRows, result.RejectedRows));
        Assert.Equal(2, await db.Entries.CountAsync());
        Assert.Equal(1, await db.Imports.CountAsync());
        Assert.Equal(["Cargado", "Rechazado", "Rechazado", "Rechazado"], result.Rows!.Select(item => item.Status));
        Assert.Contains("Ya existe", result.Rows![1].Reason);
        Assert.Contains("repetido", result.Rows![2].Reason);
        Assert.Contains("obligatorio", result.Rows![3].Reason);
    }

    [Fact]
    public async Task ImportInventory_WhenEveryRowAlreadyExistsLoadsNothingAndSaysWhy()
    {
        await using var db = CreateDb();
        db.Users.Add(User(10, "operator"));
        db.Entries.Add(InBox(Filled(Entry("already-there", 10)), "C2836"));
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var result = await service.ImportInventoryAsync("entrada.xlsx", [Row("already-there", row: 2)],
            new Actor(10, "user", false), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(0, result.AcceptedRows);
        Assert.Equal(1, await db.Entries.CountAsync());
        Assert.Equal(0, await db.Imports.CountAsync());
        Assert.Equal("Ya existe en esa caja del inventario.", result.Rows!.Single().Reason);
    }

    [Fact]
    public async Task ImportInventory_AcceptsTheSameIdInAnotherBoxAsANewExpediente()
    {
        await using var db = CreateDb();
        db.Users.Add(User(10, "operator"));
        db.Entries.Add(InBox(Entry("shared-id", 10), "C1000"));
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var result = await service.ImportInventoryAsync("entrada.xlsx", [Row("shared-id", row: 2)],
            new Actor(10, "user", false), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.AcceptedRows);
        Assert.Equal(["C1000", "C2836"], (await db.Entries.Where(entry => entry.Id == "shared-id").ToListAsync())
            .Select(entry => entry.ProcessingBox).Order().ToArray());
    }

    [Fact]
    public async Task CoordinatorAssignmentsAndQualityReviewPreserveTheTrace()
    {
        await using var db = CreateDb();
        db.Empresas.Add(new Empresa { Id = 1, Nombre = "Proyecto", IsActive = true });
        db.Users.AddRange(User(10, "coordinator", "admin"), User(20, "quality1"), User(30, "quality2"));
        db.EmpresaUsuarios.AddRange(
            new EmpresaUsuario { EmpresaId = 1, UserId = 10, Role = "admin", IsActive = true },
            new EmpresaUsuario { EmpresaId = 1, UserId = 20, Role = "user", IsActive = true },
            new EmpresaUsuario { EmpresaId = 1, UserId = 30, Role = "user", IsActive = true });
        var record = Entry("traced", null);
        record.EmpresaId = 1;
        record.CoordinatorUserId = 10;
        db.Entries.Add(record);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var coordinator = new Actor(10, "admin", true, 1);
        var qualityUser = new Actor(30, "user", false, 1);
        var admin = new Actor(99, "admin", true, 1, true);

        Assert.Equal(403, (await service.AssignEntryAsync(record.RecordId, 20, admin, default)).StatusCode);
        Assert.True((await service.AssignEntryAsync(record.RecordId, 20, coordinator, default)).IsSuccess);
        Assert.True((await service.AssignEntryAsync(record.RecordId, 30, coordinator, default)).IsSuccess);
        Assert.Equal(409, (await service.SaveReviewAsync(record.RecordId, true, qualityUser, default)).StatusCode);
        Assert.Equal(404, (await service.SaveReviewAsync(record.RecordId, false, new Actor(20, "user", false, 1), default)).StatusCode);
        Assert.True((await service.SaveReviewAsync(record.RecordId, false, qualityUser, default)).IsSuccess);
        Assert.Equal(409, (await service.AssignEntryAsync(record.RecordId, 20, coordinator, default)).StatusCode);
        Assert.True((await service.SaveReviewAsync(record.RecordId, true, qualityUser, default)).IsSuccess);
        Assert.True((await service.SaveReviewAsync(record.RecordId, true, qualityUser, default)).IsSuccess);


        var history = (await service.GetProductionHistoryAsync(record.RecordId, coordinator, default)).Value!;
        Assert.Equal(new[] { "imported", "assigned", "reassigned", "review-started", "review-completed" },
            history.Events.Select(item => item.Kind).ToArray());
        Assert.Equal((10, 20, 30), (history.Events[2].ActorId, history.Events[2].PreviousUserId, history.Events[2].AssignedUserId));
        Assert.Equal(30, history.Events[4].ActorId);
        Assert.Equal(403, (await service.GetProductionHistoryAsync(record.RecordId, qualityUser, default)).StatusCode);
    }

    [Fact]
    public async Task QualityBoxOpenStartAndCompleteAreIdempotentAndUpdateAllAssignedRecords()
    {
        await using var db = CreateDb();
        db.Empresas.Add(new Empresa { Id = 1, Nombre = "Proyecto", IsActive = true });
        db.Users.Add(User(20, "quality"));
        db.EmpresaUsuarios.Add(new EmpresaUsuario { EmpresaId = 1, UserId = 20, Role = "user", IsActive = true });
        var first = Entry("box-record-1", 20); first.EmpresaId = 1; first.ProcessingBox = "BOX-1";
        var second = Entry("box-record-2", 20); second.EmpresaId = 1; second.ProcessingBox = "BOX-1";
        db.Entries.AddRange(first, second);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var quality = new Actor(20, "user", false, 1);

        Assert.True((await service.RecordQualityBoxOpenAsync("BOX-1", quality, default)).IsSuccess);
        Assert.True((await service.RecordQualityBoxOpenAsync("BOX-1", quality, default)).IsSuccess);
        Assert.All(await db.Entries.ToListAsync(), record => Assert.NotNull(record.WorkOpenedAt));
        Assert.True((await service.SaveQualityBoxReviewAsync("BOX-1", false, quality, default)).IsSuccess);
        Assert.True((await service.SaveQualityBoxReviewAsync("BOX-1", true, quality, default)).IsSuccess);
        Assert.All(await db.Entries.ToListAsync(), record =>
        {
            Assert.NotNull(record.WorkStartedAt);
            Assert.NotNull(record.WorkCompletedAt);
            Assert.Equal(20, record.WorkCompletedByUserId);
        });

        var boxes = (await service.GetQualityBoxesAsync(null, "all", null, null, quality, default)).Value!;
        var summary = Assert.Single(boxes);
        Assert.Equal("BOX-1", summary.BoxCode);
        Assert.Equal(2, summary.RecordCount);
        Assert.Equal("completed", summary.State);
        Assert.True(summary.CanClose);
    }

    [Fact]
    public async Task BulkObservationsRejectsDuplicateFormulaAndOutOfScopeRowsButSavesValidRows()
    {
        await using var db = CreateDb();
        db.Users.AddRange(User(10, "manager", "encargado"), User(20, "team-member"), User(30, "other"));
        db.ManagerUsers.Add(new ManagerUser { ManagerId = 10, UserId = 20 });
        db.Entries.AddRange(Entry("team-record", 20), Entry("private-record", 30));
        await db.SaveChangesAsync();
        var service = CreateService(db);
        ObservationSpreadsheetRow[] rows =
        [
            new(2, "team-record", "Validación del equipo"),
            new(3, "team-record", "Duplicado"),
            new(4, "private-record", "Fuera del equipo"),
            new(5, "new-missing", "", true),
            new(6, "new-missing", "Duplicado")
        ];

        var result = await service.ImportObservationsAsync("observaciones.xlsx", rows, new Actor(10, "encargado", false), CancellationToken.None);

        Assert.Equal(1, result.AcceptedRows);
        Assert.Equal(4, result.RejectedRows);
        Assert.Contains(result.Errors, error => error.RowNumber == 4 && error.Message.Contains("permiso", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Errors, error => error.RowNumber == 5 && error.Message.Contains("fórmulas", StringComparison.OrdinalIgnoreCase));
        Assert.Single(await db.Events.Where(item => item.TargetUserId == null).ToListAsync());
        var savedNote = await db.Events.SingleAsync(item => item.TargetUserId == null);
        Assert.Equal("team-record", savedNote.Code ?? (await db.Entries.SingleAsync(entry => entry.RecordId == savedNote.RecordId)).Id);
    }

    [Fact]
    public async Task BulkObservationsUseTheProcessingBoxWhenTheIdIsInSeveralBoxes()
    {
        await using var db = CreateDb();
        db.Users.Add(User(10, "operator"));
        var first = InBox(Entry("shared-id", 10), "C1000");
        var second = InBox(Entry("shared-id", 10), "C2000");
        db.Entries.AddRange(first, second);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        ObservationSpreadsheetRow[] rows =
        [
            new(2, "shared-id", "Sin caja"),
            new(3, "shared-id", "Caja inexistente", Box: "C9999"),
            new(4, "shared-id", "Observación de la segunda caja", Box: " c2000 ")
        ];

        var result = await service.ImportObservationsAsync("observaciones.xlsx", rows, new Actor(10, "admin", true), CancellationToken.None);

        Assert.Equal((1, 2), (result.AcceptedRows, result.RejectedRows));
        Assert.Contains(result.Errors, error => error.RowNumber == 2 && error.Message.Contains("varias cajas"));
        Assert.Contains(result.Errors, error => error.RowNumber == 3 && error.Message.Contains("C9999"));
        var savedNote = await db.Events.SingleAsync(item => item.TargetUserId == null);
        Assert.Equal(second.RecordId, savedNote.RecordId);
    }
    [Fact]
    public async Task SearchRejectsPersonOutsideManagersTeam()
    {
        await using var db = CreateDb();
        db.Users.AddRange(User(10, "manager", "encargado"), User(20, "other"));
        await db.SaveChangesAsync();
        var result = await CreateService(db).SearchAsync(new ProductionSearch(null, 20, null, null),
            new Actor(10, "encargado", false), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(403, result.StatusCode);
    }

    [Fact]
    public async Task AuthenticationVerifiesBcryptHashesAndRejectsInactiveAccounts()
    {
        await using var db = CreateDb();
        var hasher = new BCryptPasswordHasher();
        var account = User(10, "operator");
        account.PasswordHash = BC.HashPassword("long-test-password", workFactor: 4);
        db.Users.Add(account);
        await db.SaveChangesAsync();
        var service = TestServices.Authentication(db, hasher);

        Assert.NotNull(await service.AuthenticateAsync("operator", "long-test-password", CancellationToken.None));
        Assert.Null(await service.AuthenticateAsync("operator", "wrong-password", CancellationToken.None));
        Assert.False(hasher.Verify("long-test-password", "invalid-hash"));
        Assert.StartsWith("$2", hasher.Hash("another-test-password"));
        account.IsActive = false;
        await db.SaveChangesAsync();
        Assert.Null(await service.AuthenticateAsync("operator", "long-test-password", CancellationToken.None));
    }

    [Fact]
    public async Task DashboardCreditsOneBoxToUploaderAndTracksIdsByAssignee()
    {
        await using var db = CreateDb();
        db.Users.AddRange(User(10, "Ana"), User(11, "Luis"));
        var date = new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero);
        foreach (var id in new[] { "1", "2" })
        {
            var record = Entry(id, 10);
            record.ProcessingBox = "C2836";
            record.AssignedAt = date.AddDays(1);
            record.Evidence = new LoadEvidence { ResultId = 100, UserId = 11, Username = "Luis",
                MatchType = "Caja PROC", Status = "COMPLETED", RecordedAt = date };
            Assert.Equal("Ya estaba cargada", record.Status);
            db.Entries.Add(record);
        }
        db.Entries.Add(Entry("manual", 10, completedAt: date));
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var metrics = (await service.GetDashboardAsync(null, null, null, new Actor(1, "admin", true), default)).Value!;
        Assert.Equal(1, metrics.Loads);
        Assert.Equal(2, metrics.Completed);
        Assert.Equal(1, metrics.Pending);
        Assert.Equal(0, metrics.ByPerson.Single(person => person.UserId == 10).NewOwnRecords);
        Assert.Equal(1, metrics.ByPerson.Single(person => person.UserId == 11).Loads);
        Assert.Equal(new DateOnly(2026, 11, 30), Assert.Single(metrics.Timeline).Date);
        var uploader = (await service.GetDashboardAsync(null, null, null, new Actor(11, "user", false), default)).Value!;
        Assert.Equal(0, uploader.Total);
        Assert.Equal(11, Assert.Single(uploader.ByPerson).UserId);
        var owner = (await service.GetDashboardAsync(null, null, null, new Actor(10, "user", false), default)).Value!;
        Assert.Equal(0, owner.Loads);
        Assert.Equal(2, owner.Completed);
        var admin = new Actor(1, "admin", true);
        foreach (var (status, count) in new[] { ("all", 3), ("completed", 2), ("pending", 1), ("in-progress", 0), ("loads", 1) })
        {
            var filtered = (await service.GetDashboardAsync(null, null, null, admin, default, status, 50)).Value!;
            Assert.Equal(3, filtered.Total);
            Assert.Equal(count, filtered.Records!.Total);
            Assert.Equal(1, filtered.Records.Page);
        }
        var byUploader = (await service.GetDashboardAsync(11, null, null, admin, default, "loads")).Value!;
        var load = Assert.Single(byUploader.Records!.Items);
        Assert.Equal("C2836", load.Reference);
        Assert.Equal("Luis", load.UploadedBy);
        Assert.Null(load.AssignedUsername);
    }

    [Theory]
    [InlineData("COMPLETED", null, "Cargada · antigüedad sin determinar")]
    [InlineData("COMPLETED", -1, "Cargada")]
    [InlineData("FAILED", -1, "Intento fallido")]
    [InlineData("RUNNING", -1, "Carga en curso")]
    public void StatusUsesExternalEvidence(string status, int? assignmentOffset, string expected)
    {
        var record = Entry("1", 10);
        record.AssignedAt = assignmentOffset is int days ? Now.AddDays(days) : null;
        record.Evidence = new LoadEvidence { Status = status, RecordedAt = Now };
        Assert.Equal(expected, record.Status);
    }

    private static ProductionDbContext CreateDb() => new(new DbContextOptionsBuilder<ProductionDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static ProductionService CreateService(ProductionDbContext db) =>
        TestServices.Production(db, new FixedTimeProvider(Now));

    private static AppUser User(int id, string username, string role = "user") => new()
    {
        Id = id, Username = username, Role = role, IsActive = true, CreatedAt = Now.UtcDateTime, UpdatedAt = Now.UtcDateTime
    };

    private static ProductionEntry Entry(string id, int? assignedUserId, DateTimeOffset? completedAt = null) => new()
    {
        Id = id, AssignedUserId = assignedUserId, ImportedAt = Now, ImportedByUserId = 10, ImportBatchId = 1,
        ReceptionDateRaw = "", PysBox = "", ProcessingBox = "", SeriesOrSubseries = "", StorageUnit = "",
        Type = "", Number = "", Observations = "", Additional = "", LeaderName = "",
        WorkStartedAt = completedAt?.AddMinutes(-30), WorkCompletedAt = completedAt, ConcurrencyToken = [1]
    };

    private static ProductionEntry InBox(ProductionEntry entry, string box)
    {
        entry.ProcessingBox = box;
        return entry;
    }

    private static ProductionSpreadsheetRow Row(string id, int row = 2, string reception = "", string box = "") =>
        new(row, reception, box, "C2836", id, "Serie", "Unidad", "ANEXO", "4", "", "", "ELKIN A. LOPEZ");

    [Fact]
    public async Task ImportInventory_CompletesTheEmptyFieldsOfARecordAlreadyInTheBox()
    {
        await using var db = CreateDb();
        db.Users.Add(User(10, "operator"));
        var existing = InBox(Entry("from-pdf", 10), "C2836");
        existing.Type = "CARTA";
        db.Entries.Add(existing);
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var result = await service.ImportInventoryAsync("entrada.xlsx", [Row("from-pdf")],
            new Actor(10, "user", false), CancellationToken.None);

        var record = await db.Entries.SingleAsync();
        Assert.Equal("Completado", result.Rows!.Single().Status);
        Assert.Equal((1, 0), (result.AcceptedRows, result.RejectedRows));
        Assert.Equal(("Serie", "CARTA", "ELKIN A. LOPEZ"), (record.SeriesOrSubseries, record.Type, record.LeaderName));
    }

    private static ProductionEntry Filled(ProductionEntry entry)
    {
        (entry.SeriesOrSubseries, entry.StorageUnit, entry.Type, entry.Number, entry.LeaderName) =
            ("Serie", "Unidad", "ANEXO", "4", "ELKIN A. LOPEZ");
        return entry;
    }

    private static void WriteInventoryHeaders(IXLWorksheet sheet)
    {
        var headers = new[]
        {
            "RECEPCION PYS", "CAJA PYS", "CAJA PROC", "ID", "SERIE O SUBSERIE",
            "IDENTIFICACION DE LA UNIDAD DE ALMACENAMIENTO (EXPEDIENTE, CARPETA, LIBRO)",
            "TIPO", "NUMERO", "OBSERVACIONES", "ADICIONALES", "LIDER"
        };
        for (var index = 0; index < headers.Length; index++) sheet.Cell(1, index + 1).Value = headers[index];
    }

    private sealed class FixedTimeProvider(DateTimeOffset value) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => value;
    }
}
