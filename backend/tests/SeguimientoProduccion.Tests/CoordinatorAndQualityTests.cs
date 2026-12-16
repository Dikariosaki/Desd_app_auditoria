using Microsoft.EntityFrameworkCore;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;
using SeguimientoProduccion.Infrastructure.Persistence;

namespace SeguimientoProduccion.Tests;

public sealed class CoordinatorAndQualityTests
{
    private const int EmpresaId = 1;
    private const int CoordinatorId = 10;
    private const int QualityOneId = 20;
    private const int QualityTwoId = 30;
    private const int AdminId = 1;
    private const int OtherCoordinatorId = 12;
    private const int ResultId = 100;
    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    private static readonly Actor Coordinator = new(CoordinatorId, "admin", true, EmpresaId);
    private static readonly Actor Administrator = new(AdminId, "admin", true, EmpresaId, true);
    private static readonly Actor OtherCoordinator = new(OtherCoordinatorId, "admin", true, EmpresaId);
    private static readonly Actor QualityOne = new(QualityOneId, "user", false, EmpresaId);
    private static readonly Actor QualityTwo = new(QualityTwoId, "user", false, EmpresaId);

    // ---------- Company settings / minDpi ----------

    [Fact]
    public async Task CompanyUpdatePersistsMinDpi()
    {
        await using var db = CreateDb();
        db.Empresas.Add(new Empresa { Id = EmpresaId, Codigo = "EMP-000001", Nombre = "Proyecto", MinDpi = 200 });
        await db.SaveChangesAsync();
        var service = new EmpresaService(new EmpresaRepository(db));

        var updated = await service.UpdateAsync(EmpresaId, new Empresa { Nombre = "Proyecto", MinDpi = 300, IsActive = true }, default);
        Assert.Equal(300, updated!.MinDpi);
        Assert.Equal(300, (await db.Empresas.AsNoTracking().SingleAsync()).MinDpi);

        await new EmpresaRepository(db).SaveEmpresaAsync(new Empresa { Id = EmpresaId, Nombre = "Proyecto", MinDpi = 150, IsActive = true }, default);
        Assert.Equal(150, (await db.Empresas.AsNoTracking().SingleAsync()).MinDpi);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.UpdateAsync(EmpresaId, new Empresa { Nombre = "Proyecto", MinDpi = -1, IsActive = true }, default));
    }

    [Fact]
    public async Task CompanyAdminUpdatesOnlyMinDpiOfTheActiveCompany()
    {
        await using var db = CreateDb();
        db.Empresas.AddRange(
            new Empresa { Id = EmpresaId, Codigo = "EMP-000001", Nombre = "Proyecto", NivelConfianza = 70 },
            new Empresa { Id = 2, Codigo = "EMP-000002", Nombre = "Otra", MinDpi = 100 });
        await db.SaveChangesAsync();
        var service = new EmpresaService(new EmpresaRepository(db));

        var saved = await service.UpdateSettingsAsync(300, Coordinator, default);
        Assert.True(saved.IsSuccess);
        Assert.Equal(new CompanySettings(300), saved.Value);
        Assert.Equal(new CompanySettings(300), (await service.GetSettingsAsync(Coordinator, default)).Value);
        var company = await db.Empresas.AsNoTracking().SingleAsync(item => item.Id == EmpresaId);
        Assert.Equal((300, 70, "Proyecto"), (company.MinDpi!.Value, company.NivelConfianza, company.Nombre));
        Assert.Equal(100, (await db.Empresas.AsNoTracking().SingleAsync(item => item.Id == 2)).MinDpi);

        Assert.Null((await service.UpdateSettingsAsync(null, Coordinator, default)).Value!.MinDpi);
        Assert.Equal(0, (await service.UpdateSettingsAsync(0, Coordinator, default)).Value!.MinDpi);
        Assert.Equal(400, (await service.UpdateSettingsAsync(-5, Coordinator, default)).StatusCode);
        Assert.Equal(403, (await service.UpdateSettingsAsync(300, QualityOne, default)).StatusCode);
        Assert.Equal(403, (await service.GetSettingsAsync(QualityOne, default)).StatusCode);
        Assert.Equal(403, (await service.UpdateSettingsAsync(300, new Actor(1, "admin", true, 0, true), default)).StatusCode);
        Assert.Equal(403, (await service.UpdateSettingsAsync(300, new Actor(11, "encargado", false, EmpresaId), default)).StatusCode);
    }

    // ---------- Coordinator KPIs and per-analyst load ----------

    [Fact]
    public async Task CoordinatorDashboardCountsBoxesFilesAndProcessedPagesOncePerFile()
    {
        await using var db = await SeedProductionAsync();
        var metrics = (await CreateService(db).GetCoordinatorDashboardAsync(null, null, null, null, Coordinator, default)).Value!;

        Assert.Equal(new CoordinatorDashboardMetrics(TotalBoxes: 3, CompletedBoxes: 1, PendingBoxes: 2,
            TotalFiles: 3, ProcessedFiles: 2, PendingFiles: 1, ProcessedPages: 15, TotalPages: 22,
            ExternallyCompletedFiles: 1, TotalRecords: 4, ProcessedRecords: 1, PendingRecords: 3,
            ExternalProcessedPages: 10), metrics);

        var byAssignee = (await CreateService(db).GetCoordinatorDashboardAsync(null, QualityTwoId, null, null, Coordinator, default)).Value!;
        Assert.Equal((1, 0, 1, 1, 0L, 7L), (byAssignee.TotalBoxes, byAssignee.CompletedBoxes, byAssignee.PendingBoxes, byAssignee.TotalFiles,
            byAssignee.ProcessedPages, byAssignee.TotalPages));
        Assert.Equal(403, (await CreateService(db).GetCoordinatorDashboardAsync(null, null, null, null, QualityOne, default)).StatusCode);
    }

    [Fact]
    public async Task CoordinatorDashboardSubtractsOnlyCompletedBoxesInTheActiveCompanyCatalog()
    {
        await using var db = await SeedProductionAsync();
        var catalog = db.Set<PlanimetriaBox>();
        catalog.RemoveRange(await catalog.ToListAsync());
        var outsideCatalog = await db.Entries.SingleAsync(record => record.Id == "C1");
        outsideCatalog.WorkCompletedAt = T0;
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var empty = (await service.GetCoordinatorDashboardAsync(null, null, null, null, Administrator, default)).Value!;
        Assert.Equal((0, 2, 0), (empty.TotalBoxes, empty.CompletedBoxes, empty.PendingBoxes));

        catalog.AddRange(
            new PlanimetriaBox { EmpresaId = EmpresaId, CentralArchive = " box-a " },
            new PlanimetriaBox { EmpresaId = EmpresaId, CentralArchive = "BOX-B" },
            new PlanimetriaBox { EmpresaId = EmpresaId, CentralArchive = "BOX-SIN-EXPEDIENTES" },
            new PlanimetriaBox { EmpresaId = EmpresaId + 1, CentralArchive = "BOX-C" });
        await db.SaveChangesAsync();

        var metrics = (await service.GetCoordinatorDashboardAsync(null, null, null, null, Administrator, default)).Value!;
        Assert.Equal((3, 2, 2), (metrics.TotalBoxes, metrics.CompletedBoxes, metrics.PendingBoxes));
        Assert.Equal((empty.TotalRecords, empty.ProcessedRecords, empty.TotalPages, empty.ExternalProcessedPages),
            (metrics.TotalRecords, metrics.ProcessedRecords, metrics.TotalPages, metrics.ExternalProcessedPages));
    }

    [Fact]
    public void ProcessedPagesAreDistinctByFileEvenWhenLinkedToSeveralRecords()
    {
        KpiRecordRow[] records =
        [
            new(1, "BOX", 20, T0, T0, T0, 20, "COMPLETED"),
            new(2, "BOX", 20, T0, T0, T0, 20),
            new(3, "BOX-2", 30, T0, null, null, null)
        ];
        RecordFileLink[] links = [new(1, 1, 10), new(2, 1, 10), new(2, 2, 4), new(3, 3, 6)];

        var metrics = ProductionKpis.BuildCoordinatorMetrics(records, links, ["BOX", "BOX-2"]);
        Assert.Equal((3, 2, 14L, 20L, 1), (metrics.TotalFiles, metrics.ProcessedFiles, metrics.ProcessedPages,
            metrics.TotalPages, metrics.ExternallyCompletedFiles));

        var work = ProductionKpis.BuildQualityWorkMetrics(records, links, 20, null, null);
        Assert.Equal(new QualityWorkMetrics(AssignedBoxes: 1, AssignedFiles: 2, ProcessedBoxes: 1,
            ProcessedFiles: 2, ProcessedImages: 14), work);

        var loads = ProductionKpis.BuildAnalystLoads(records, links, new Dictionary<int, string> { [20] = "ana" });
        var ana = loads.Single(load => load.UserId == 20);
        Assert.Equal((2, 2, 14L, 14L), (ana.Files, ana.ProcessedFiles, ana.TotalPages, ana.ProcessedPages));
        Assert.Equal("Cuenta 30", loads.Single(load => load.UserId == 30).Username);
    }

    [Fact]
    public async Task EmptyBoxAppearsOnlyInItsAssigneesWorkUntilRecordsArrive()
    {
        await using var db = CreateDb();
        await SeedCompanyAsync(db, null);
        var box = new ProductionBox { EmpresaId = EmpresaId, Code = "C2845", PysBox = "000016",
            AssignedUserId = QualityOneId, AssignedAt = T0, CoordinatorUserId = CoordinatorId };
        db.Boxes.Add(box);
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var repository = new QualityRepository(db);
        var day = DateOnly.FromDateTime(T0.UtcDateTime);
        var assignment = Assert.Single((await service.GetQualityBoxesAsync(null, "all", day, day, QualityOne, default)).Value!);
        Assert.Equal(("C2845", "empty", 0, false), (assignment.BoxCode, assignment.State, assignment.RecordCount, assignment.CanClose));
        Assert.Single((await service.GetQualityBoxesAsync("000016", "empty", null, null, QualityOne, default)).Value!);
        Assert.Empty((await service.GetQualityBoxesAsync(null, "all", null, null, QualityTwo, default)).Value!);
        Assert.Empty((await service.GetQualityBoxesAsync(null, "all", day.AddDays(1), null, QualityOne, default)).Value!);
        Assert.Equal(new QualityWorkMetrics(1, 0, 0, 0, 0), await repository.GetQualityWorkMetricsAsync(QualityOneId, day, day, default));
        Assert.Equal(404, (await service.RecordQualityBoxOpenAsync(box.Code, QualityTwo, default)).StatusCode);
        Assert.True((await service.RecordQualityBoxOpenAsync(box.Code, QualityOne, default)).IsSuccess);
        Assert.True((await service.RecordQualityBoxOpenAsync(box.Code, QualityOne, default)).IsSuccess);
        var opened = Assert.Single(await db.Events.Where(e => e.Action == ProductionEventActions.BoxOpened).ToListAsync());
        Assert.Null(opened.RecordId);
        Assert.Equal(box.Id, opened.BoxId);
        var detail = (await service.GetQualityBoxAsync(box.Code, QualityOne, default)).Value!;
        Assert.Equal("open", detail.State);
        Assert.Equal(T0, detail.FirstOpenedAt);
        Assert.Null(detail.ProcessingStartedAt);
        Assert.Single((await service.GetQualityBoxesAsync(null, "empty", null, null, QualityOne, default)).Value!);

        var entry = Entry("E1", QualityOneId, box.Code);
        entry.Box = box;
        db.Entries.Add(entry);
        await db.SaveChangesAsync();
        var later = TestServices.Production(db, new MutableTimeProvider(T0.AddHours(1)));
        Assert.True((await later.RecordQualityBoxOpenAsync(box.Code, QualityOne, default)).IsSuccess);
        Assert.Equal(T0, entry.WorkOpenedAt);
        Assert.Single(await db.Events.Where(e => e.Action == ProductionEventActions.BoxOpened).ToListAsync());
        Assert.Empty((await service.GetQualityBoxesAsync(null, "empty", null, null, QualityOne, default)).Value!);
        Assert.Equal(1, (await repository.GetQualityWorkMetricsAsync(QualityOneId, null, null, default)).AssignedBoxes);
        foreach (var (action, minute, expected) in new[]
        {
            (ProductionEventActions.BoxStarted, 1, "in-progress"),
            (ProductionEventActions.BoxCompleted, 3, "completed"),
            (ProductionEventActions.BoxReopened, 5, "in-progress"),
            (ProductionEventActions.BoxCompleted, 8, "completed")
        })
        {
            db.Events.Add(new ProductionEvent { BoxId = box.Id, Action = action, At = T0.AddMinutes(minute), UserId = QualityOneId });
            await db.SaveChangesAsync();
            var current = (await service.GetQualityBoxAsync(box.Code, QualityOne, default)).Value!;
            Assert.Equal(expected, current.State);
            Assert.Equal(T0, current.FirstOpenedAt);
            Assert.Equal(T0.AddMinutes(1), current.ProcessingStartedAt);
            Assert.Equal(expected == "completed" ? T0.AddMinutes(minute) : (DateTimeOffset?)null, current.CompletedAt);
        }
    }

    [Fact]
    public void AssignedExpedientesCountTheRecordsOfTheAssignedBoxesRegardlessOfFiles()
    {
        KpiRecordRow[] records =
        [
            new(1, "B1", 20, T0, null, null, null),
            new(2, "B1", 20, T0, null, null, null),
            new(3, "B1", 20, T0, null, null, null),   // sin archivo de auditoría
            new(4, "B2", 30, T0, null, null, null)
        ];
        RecordFileLink[] links = [new(1, 1, 10), new(1, 2, 4)];   // dos archivos para un mismo expediente

        var work = ProductionKpis.BuildQualityWorkMetrics(records, links, 20, null, null);

        Assert.Equal((1, 3), (work.AssignedBoxes, work.AssignedFiles));
    }

    [Fact]
    public async Task CoordinatorAnalystsSummarizeLoadAndProgressPerAssignee()
    {
        await using var db = await SeedProductionAsync();
        var service = CreateService(db);

        var loads = (await service.GetCoordinatorAnalystsAsync(null, null, null, Coordinator, default)).Value!;
        Assert.Equal(new[] { QualityTwoId, QualityOneId }, loads.Select(load => load.UserId).ToArray());
        Assert.Equal(new CoordinatorAnalystLoad(QualityOneId, "quality1", AssignedBoxes: 1, CompletedBoxes: 1,
            InProgressBoxes: 0, PendingBoxes: 0, AssignedRecords: 2, CompletedRecords: 2, Files: 2, ProcessedFiles: 2,
            TotalPages: 15, ProcessedPages: 15), loads[1]);
        Assert.Equal(new CoordinatorAnalystLoad(QualityTwoId, "quality2", AssignedBoxes: 1, CompletedBoxes: 0,
            InProgressBoxes: 1, PendingBoxes: 0, AssignedRecords: 1, CompletedRecords: 0, Files: 1, ProcessedFiles: 0,
            TotalPages: 7, ProcessedPages: 0), loads[0]);

        var ownBoxes = (await service.GetCoordinatorAnalystsAsync(CoordinatorId, null, null, Coordinator, default)).Value!;
        Assert.Equal(loads.Select(load => load.UserId), ownBoxes.Select(load => load.UserId));
        var outOfRange = (await service.GetCoordinatorAnalystsAsync(null, new DateOnly(2027, 1, 1), null, Coordinator, default)).Value!;
        Assert.Empty(outOfRange);

        Assert.Equal(403, (await service.GetCoordinatorAnalystsAsync(null, null, null, QualityOne, default)).StatusCode);
        Assert.Equal(403, (await service.GetCoordinatorAnalystsAsync(null, null, null, new Actor(1, "admin", true, EmpresaId, true), default)).StatusCode);
        Assert.True((await service.GetCoordinatorAnalystsAsync(999, null, null, Coordinator, default)).IsSuccess); // el líder operativo siempre ve solo sus cajas
        Assert.Equal(400, (await service.GetCoordinatorAnalystsAsync(null, new DateOnly(2026, 12, 5), new DateOnly(2026, 12, 1), Coordinator, default)).StatusCode);
    }

    // ---------- Mi Trabajo ----------

    [Fact]
    public async Task MyWorkAssignedCountsAreScopedToTheCurrentUser()
    {
        await using var db = await SeedProductionAsync();
        var repository = new QualityRepository(db);

        Assert.Equal(new QualityWorkMetrics(AssignedBoxes: 1, AssignedFiles: 2, ProcessedBoxes: 1, ProcessedFiles: 2,
            ProcessedImages: 15), await repository.GetQualityWorkMetricsAsync(QualityOneId, null, null, default));
        Assert.Equal(new QualityWorkMetrics(AssignedBoxes: 1, AssignedFiles: 1, ProcessedBoxes: 0, ProcessedFiles: 0,
            ProcessedImages: 0), await repository.GetQualityWorkMetricsAsync(QualityTwoId, null, null, default));
        Assert.Equal(new QualityWorkMetrics(0, 0, 0, 0, 0),
            await repository.GetQualityWorkMetricsAsync(QualityOneId, new DateOnly(2027, 1, 1), null, default));
    }

    // ---------- Excel assignment import ----------

    [Fact]
    public async Task AssignmentImportRejectsPerRowAppliesTheRestAndWritesHistory()
    {
        await using var db = await SeedProductionAsync();
        var service = CreateService(db);
        AssignmentSpreadsheetRow[] rows =
        [
            new(2, "BOX-C", null, "quality2", "Prioridad alta"),
            new(3, "BOX-C", null, "nadie", null),
            new(4, "BOX-Z", null, "quality2", null),
            new(5, "BOX-B", null, "quality1", null),
            new(6, "BOX-C", null, "quality1", null, HasFormula: true),
            new(7, "BOX-A", "C1", "quality1", null)
        ];

        var result = (await service.ImportAssignmentsAsync("asignaciones.xlsx", rows, Coordinator, default)).Value!;

        Assert.Equal((1, 5), (result.AcceptedRows, result.RejectedRows));
        Assert.Equal(new[] { 3, 4, 5, 6, 7 }, result.Errors.Select(error => error.RowNumber).Order().ToArray());
        Assert.All(result.Errors, error => Assert.False(string.IsNullOrWhiteSpace(error.Message)));
        Assert.Contains("Digitalizador", result.Errors.Single(error => error.RowNumber == 3).Message);
        Assert.Contains("no existe", result.Errors.Single(error => error.RowNumber == 4).Message);
        Assert.Contains("revisión iniciada", result.Errors.Single(error => error.RowNumber == 5).Message);
        Assert.Contains("fórmulas", result.Errors.Single(error => error.RowNumber == 6).Message);
        Assert.Contains("no pertenece", result.Errors.Single(error => error.RowNumber == 7).Message);

        var record = await db.Entries.AsNoTracking().SingleAsync(entry => entry.Id == "C1");
        Assert.Equal((QualityTwoId, T0), (record.AssignedUserId!.Value, record.AssignedAt!.Value));
        var change = await db.Events.AsNoTracking().SingleAsync(item => item.RecordId == record.RecordId && item.TargetUserId != null);
        Assert.Equal((CoordinatorId, (int?)QualityTwoId, "Prioridad alta"), (change.UserId, change.TargetUserId, change.Text));
        var batch = await db.Imports.AsNoTracking().SingleAsync(import => import.Kind == "assignment");
        Assert.Equal(("asignaciones.xlsx", 1, 5, CoordinatorId), (batch.FileName, batch.AcceptedRows, batch.RejectedRows, batch.ImportedByUserId));
        var history = (await service.GetProductionHistoryAsync(Key("C1"), Coordinator, default)).Value!;
        Assert.Equal("Prioridad alta", history.Events.Single(item => item.Kind == "assigned").Observation);

        Assert.Equal(403, (await service.ImportAssignmentsAsync("a.xlsx", rows, QualityOne, default)).StatusCode);
        Assert.Equal(400, (await service.ImportAssignmentsAsync("a.xlsx", [rows[0], rows[0]], Coordinator, default)).StatusCode);
    }

    // ---------- Administrator -> Coordinator -> Quality cascade ----------

    private static async Task ClearCoordinatorsAsync(ProductionDbContext db)
    {
        foreach (var entry in await db.Entries.ToListAsync())
        {
            entry.CoordinatorUserId = null;
            entry.CoordinatorAssignedAt = null;
            entry.CoordinatorAssignedByUserId = null;
        }
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task AdministratorAssignsBoxesToCoordinatorAndOnlyThatCoordinatorSeesThem()
    {
        await using var db = await SeedProductionAsync();
        await ClearCoordinatorsAsync(db);
        var service = CreateService(db);

        var assigned = (await service.AssignBoxesToCoordinatorAsync(["BOX-A", "BOX-B", "BOX-Z"], CoordinatorId, null, Administrator, default)).Value!;
        Assert.Equal(new[] { ("BOX-A", "assigned"), ("BOX-B", "assigned"), ("BOX-Z", "unavailable") },
            assigned.Results.Select(result => (result.BoxCode, result.Status)).ToArray());
        var again = (await service.AssignBoxesToCoordinatorAsync(["BOX-A"], CoordinatorId, null, Administrator, default)).Value!;
        Assert.Equal("unchanged", Assert.Single(again.Results).Status);
        var a1 = await db.Entries.AsNoTracking().SingleAsync(entry => entry.Id == "A1");
        Assert.Equal((CoordinatorId, T0, AdminId), (a1.CoordinatorUserId!.Value, a1.CoordinatorAssignedAt!.Value, a1.CoordinatorAssignedByUserId!.Value));

        var mine = (await service.GetCoordinatorBoxesAsync("assigned", null, "all", null, null, null, Coordinator, default)).Value!;
        Assert.Equal(new[] { "BOX-A", "BOX-B" }, mine.Select(box => box.BoxCode).ToArray());
        Assert.Empty((await service.GetCoordinatorBoxesAsync("assigned", null, "all", null, null, null, OtherCoordinator, default)).Value!);
        var coordinatorMetrics = (await service.GetCoordinatorDashboardAsync(null, null, null, null, Coordinator, default)).Value!;
        var otherMetrics = (await service.GetCoordinatorDashboardAsync(null, null, null, null, OtherCoordinator, default)).Value!;
        Assert.Equal((2, 1, 1), (coordinatorMetrics.TotalBoxes, coordinatorMetrics.CompletedBoxes, coordinatorMetrics.PendingBoxes));
        Assert.Equal((0, 0, 0), (otherMetrics.TotalBoxes, otherMetrics.CompletedBoxes, otherMetrics.PendingBoxes));

        var listing = (await service.GetCoordinatorBoxAssignmentsAsync(null, "all", null, null, Administrator, default)).Value!;
        Assert.Equal(CoordinatorId, listing.Single(box => box.BoxCode == "BOX-A").CoordinatorUserId);
        Assert.Null(listing.Single(box => box.BoxCode == "BOX-C").CoordinatorUserId);
        Assert.Equal(new[] { "BOX-C" }, (await service.GetCoordinatorBoxAssignmentsAsync(null, "unassigned", null, null, Administrator, default))
            .Value!.Select(box => box.BoxCode).ToArray());
    }

    [Fact]
    public async Task CoordinatorAssignsToQualityOnlyTheBoxesAssignedToThem()
    {
        await using var db = await SeedProductionAsync();
        await ClearCoordinatorsAsync(db);
        var service = CreateService(db);
        await service.AssignBoxesToCoordinatorAsync(["BOX-C"], CoordinatorId, null, Administrator, default);
        await service.AssignBoxesToCoordinatorAsync(["BOX-B"], OtherCoordinatorId, null, Administrator, default);

        Assert.True((await service.AssignEntryAsync(Key("C1"), QualityOneId, Coordinator, default)).IsSuccess);
        Assert.Equal(QualityOneId, (await db.Entries.AsNoTracking().SingleAsync(entry => entry.Id == "C1")).AssignedUserId);
        Assert.Equal(403, (await service.AssignEntryAsync(Key("B1"), QualityOneId, Coordinator, default)).StatusCode);
        Assert.Equal(403, (await service.AssignEntryAsync(Key("A1"), QualityOneId, Coordinator, default)).StatusCode);
        var page = (await service.GetAssignmentsAsync(null, "all", null, 1, 50, Coordinator, default)).Value!;
        Assert.Equal(new[] { "C1" }, page.Items.Select(item => item.Id).ToArray());

        // Reasignar la caja a otro líder operativo conserva el trabajo de calidad y le quita el control al anterior.
        await service.AssignBoxesToCoordinatorAsync(["BOX-C"], OtherCoordinatorId, null, Administrator, default);
        Assert.Equal(403, (await service.AssignEntryAsync(Key("C1"), QualityTwoId, Coordinator, default)).StatusCode);
        Assert.Equal(QualityOneId, (await db.Entries.AsNoTracking().SingleAsync(entry => entry.Id == "C1")).AssignedUserId);
        Assert.True((await service.AssignEntryAsync(Key("C1"), QualityTwoId, OtherCoordinator, default)).IsSuccess);
    }

    [Fact]
    public async Task CoordinatorAssignsWholeBoxesToQualityAndSkipsStartedRecords()
    {
        await using var db = await SeedProductionAsync();
        await ClearCoordinatorsAsync(db);
        var service = CreateService(db);
        await service.AssignBoxesToCoordinatorAsync(["BOX-A", "BOX-B", "BOX-C"], CoordinatorId, null, Administrator, default);
        await service.AssignBoxesToCoordinatorAsync(["BOX-C"], OtherCoordinatorId, null, Administrator, default);

        var result = (await service.AssignBoxesToQualityAsync(["BOX-A", "BOX-B", "BOX-C", "BOX-Z"], QualityTwoId, Coordinator, default)).Value!;

        var byBox = result.Results.ToDictionary(item => item.BoxCode);
        Assert.Equal("forbidden", byBox["BOX-C"].Status);   // ahora es de otro líder operativo
        Assert.Equal("unavailable", byBox["BOX-Z"].Status);
        Assert.Equal("assigned", byBox["BOX-A"].Status);
        Assert.Equal(QualityTwoId, (await db.Entries.AsNoTracking().SingleAsync(entry => entry.Id == "A1")).AssignedUserId);
        Assert.Equal(QualityTwoId, (await db.Entries.AsNoTracking().SingleAsync(entry => entry.Id == "A2")).AssignedUserId);
        Assert.All(db.Events.AsNoTracking().Where(change => change.TargetUserId == QualityTwoId),
            change => Assert.Equal(CoordinatorId, change.UserId));

        var again = (await service.AssignBoxesToQualityAsync(["BOX-A"], QualityTwoId, Coordinator, default)).Value!;
        Assert.Equal("unchanged", Assert.Single(again.Results).Status);
        Assert.Equal(403, (await service.AssignBoxesToQualityAsync(["BOX-A"], QualityTwoId, Administrator, default)).StatusCode);
        Assert.Equal(404, (await service.AssignBoxesToQualityAsync(["BOX-A"], CoordinatorId, Coordinator, default)).StatusCode);
        Assert.Equal(400, (await service.AssignBoxesToQualityAsync(["BOX-A", "box-a"], QualityTwoId, Coordinator, default)).StatusCode);
    }

    [Fact]
    public async Task OnlyTheAdministratorAssignsBoxesAndCoordinatorsMustBeValid()
    {
        await using var db = await SeedProductionAsync();
        var service = CreateService(db);

        Assert.Equal(403, (await service.AssignBoxesToCoordinatorAsync(["BOX-A"], CoordinatorId, null, Coordinator, default)).StatusCode);
        Assert.Equal(403, (await service.AssignBoxesToCoordinatorAsync(["BOX-A"], CoordinatorId, null, QualityOne, default)).StatusCode);
        Assert.Equal(403, (await service.GetCoordinatorBoxAssignmentsAsync(null, "all", null, null, Coordinator, default)).StatusCode);
        Assert.Equal(403, (await service.GetCoordinatorOptionsAsync(QualityOne, default)).StatusCode);
        Assert.Equal(404, (await service.AssignBoxesToCoordinatorAsync(["BOX-A"], QualityOneId, null, Administrator, default)).StatusCode);
        Assert.Equal(404, (await service.AssignBoxesToCoordinatorAsync(["BOX-A"], 999, null, Administrator, default)).StatusCode);
        Assert.Equal(400, (await service.AssignBoxesToCoordinatorAsync([], CoordinatorId, null, Administrator, default)).StatusCode);
        Assert.Equal(new[] { CoordinatorId, OtherCoordinatorId },
            (await service.GetCoordinatorOptionsAsync(Administrator, default)).Value!.Select(option => option.UserId).Order().ToArray());

        var cleared = (await service.AssignBoxesToCoordinatorAsync(["BOX-A"], null, null, Administrator, default)).Value!;
        Assert.Equal("assigned", Assert.Single(cleared.Results).Status);
        Assert.All(await db.Entries.AsNoTracking().Where(entry => entry.ProcessingBox == "BOX-A").ToListAsync(),
            entry => Assert.Null(entry.CoordinatorUserId));
    }

    [Fact]
    public async Task RemovingCoordinatorKeepsQualityAssignmentsByDefaultAndReleasesThemOnRequest()
    {
        await using var db = CreateDb();
        await SeedCompanyAsync(db, minDpi: 300);
        var started = Entry("Q3", QualityOneId, "BOX-Q");
        started.WorkStartedAt = T0;
        db.Entries.AddRange(Entry("Q1", QualityOneId, "BOX-Q"), Entry("Q2", null, "BOX-Q"), started);
        await db.SaveChangesAsync();
        var service = CreateService(db);

        await service.AssignBoxesToCoordinatorAsync(["BOX-Q"], null, null, Administrator, default);
        var afterKeep = await db.Entries.AsNoTracking().OrderBy(entry => entry.Id).ToListAsync();
        Assert.Equal([CoordinatorId, null, CoordinatorId], afterKeep.Select(entry => entry.CoordinatorUserId));
        Assert.Equal([QualityOneId, null, QualityOneId], afterKeep.Select(entry => entry.AssignedUserId));

        await service.AssignBoxesToCoordinatorAsync(["BOX-Q"], null, "remove", Administrator, default);
        var afterRemove = await db.Entries.AsNoTracking().OrderBy(entry => entry.Id).ToListAsync();
        Assert.Equal([null, null, CoordinatorId], afterRemove.Select(entry => entry.CoordinatorUserId));
        Assert.Equal([null, null, QualityOneId], afterRemove.Select(entry => entry.AssignedUserId));   // el iniciado no se toca
    }

    [Fact]
    public async Task CoordinatorExcelImportRejectsPerRowAndAppliesTheRest()
    {
        await using var db = await SeedProductionAsync();
        await ClearCoordinatorsAsync(db);
        var service = CreateService(db);
        AssignmentSpreadsheetRow[] rows =
        [
            new(2, "BOX-A", null, "coordinator", null),
            new(3, "BOX-B", null, "nadie", null),
            new(4, "BOX-Z", null, "coordinator", null),
            new(5, "BOX-C", null, "quality1", null),
            new(6, "BOX-C", null, "coordinator", null, HasFormula: true),
            new(7, "BOX-D", null, "coordinator", null),
            new(8, "BOX-D", null, "coordinator2", null)
        ];

        var result = (await service.ImportCoordinatorAssignmentsAsync("coordinadores.xlsx", rows, Administrator, default)).Value!;

        Assert.Equal((1, 6), (result.AcceptedRows, result.RejectedRows));
        Assert.Equal(new[] { 3, 4, 5, 6, 7, 8 }, result.Errors.Select(error => error.RowNumber).Order().ToArray());
        Assert.Contains("no está activo", result.Errors.Single(error => error.RowNumber == 3).Message);
        Assert.Contains("no existe", result.Errors.Single(error => error.RowNumber == 4).Message);
        Assert.Contains("fórmulas", result.Errors.Single(error => error.RowNumber == 6).Message);
        Assert.Contains("más de una vez", result.Errors.Single(error => error.RowNumber == 7).Message);
        Assert.All(await db.Entries.AsNoTracking().Where(entry => entry.ProcessingBox == "BOX-A").ToListAsync(),
            entry => Assert.Equal(CoordinatorId, entry.CoordinatorUserId));
        Assert.All(await db.Entries.AsNoTracking().Where(entry => entry.ProcessingBox != "BOX-A").ToListAsync(),
            entry => Assert.Null(entry.CoordinatorUserId));
        var batch = await db.Imports.AsNoTracking().SingleAsync(import => import.Kind == "coordinator");
        Assert.Equal(("coordinadores.xlsx", 1, 6, AdminId), (batch.FileName, batch.AcceptedRows, batch.RejectedRows, batch.ImportedByUserId));
        Assert.Equal(403, (await service.ImportCoordinatorAssignmentsAsync("a.xlsx", rows, Coordinator, default)).StatusCode);
    }

    // ---------- Box open / start / complete ----------

    [Fact]
    public async Task BoxOpenStartAndCompleteAreIdempotentAndReopeningKeepsTheFirstOpenDate()
    {
        var name = Guid.NewGuid().ToString("N");
        var clock = new MutableTimeProvider(T0);
        await using (var db = CreateDb(name))
        {
            await SeedCompanyAsync(db, minDpi: null);
            db.Entries.AddRange(Entry("O1", QualityOneId, "BOX-O"), Entry("O2", QualityOneId, "BOX-O"));
            db.Set<LoadEvidence>().AddRange(Evidence("O1"), Evidence("O2"));
            db.AuditResultFiles.AddRange(File(1, "O1.pdf", 4), File(2, "O2.pdf", 6));
            await db.SaveChangesAsync();
            var service = TestServices.Production(db, clock);

            Assert.True((await service.RecordQualityBoxOpenAsync("BOX-O", QualityOne, default)).IsSuccess);
            clock.Now = T0.AddMinutes(5);
            Assert.True((await service.RecordQualityBoxOpenAsync(" BOX-O ", QualityOne, default)).IsSuccess);
            Assert.True((await service.RecordQualityOpenAsync(Key("O1"), QualityOne, default)).IsSuccess);
            Assert.Equal(404, (await service.RecordQualityBoxOpenAsync("BOX-O", QualityTwo, default)).StatusCode);
            Assert.Equal(409, (await service.SaveQualityBoxReviewAsync("BOX-O", true, QualityOne, default)).StatusCode);

            clock.Now = T0.AddMinutes(10);
            Assert.True((await service.SaveQualityBoxReviewAsync("BOX-O", false, QualityOne, default)).IsSuccess);
            clock.Now = T0.AddMinutes(15);
            Assert.True((await service.SaveQualityBoxReviewAsync("BOX-O", false, QualityOne, default)).IsSuccess);
            clock.Now = T0.AddMinutes(20);
            Assert.True((await service.SaveQualityBoxReviewAsync("BOX-O", true, QualityOne, default)).IsSuccess);
            clock.Now = T0.AddMinutes(25);
            Assert.True((await service.SaveQualityBoxReviewAsync("BOX-O", true, QualityOne, default)).IsSuccess);
            Assert.True((await service.RecordQualityBoxOpenAsync("BOX-O", QualityOne, default)).IsSuccess);
        }

        await using (var reloaded = CreateDb(name))
        {
            var records = await reloaded.Entries.AsNoTracking().OrderBy(entry => entry.Id).ToListAsync();
            Assert.All(records, record =>
            {
                Assert.Equal(T0, record.WorkOpenedAt);
                Assert.Equal(QualityOneId, record.WorkOpenedByUserId);
                Assert.Equal(T0.AddMinutes(10), record.WorkStartedAt);
                Assert.Equal(T0.AddMinutes(20), record.WorkCompletedAt);
                Assert.Equal(QualityOneId, record.WorkCompletedByUserId);
            });
            var box = (await TestServices.Production(reloaded, clock)
                .GetQualityBoxAsync("BOX-O", QualityOne, default)).Value!;
            Assert.Equal(("completed", 2, 10L, T0, T0), (box.State, box.FileCount, box.TotalPages,
                box.FirstOpenedAt!.Value, box.LastOpenedAt!.Value));
        }
    }

    // ---------- Format and DPI gates ----------

    [Fact]
    public async Task NonPdfFilesBlockStartAndCloseWithOnlyPdfAllowed()
    {
        await using var db = CreateDb();
        await SeedCompanyAsync(db, minDpi: 300);
        db.Entries.Add(Entry("T1", QualityOneId, "BOX-T"));
        db.Set<LoadEvidence>().Add(Evidence("T1"));
        db.AuditResultFiles.Add(File(1, "T1.tif", 3, format: "TIFF", dpi: 400));
        await db.SaveChangesAsync();
        var service = CreateService(db);

        var validation = (await service.GetQualityValidationAsync(Key("T1"), QualityOne, default)).Value!;
        Assert.Equal(QualityValidationService.InvalidFormatCode, Assert.Single(validation.Files).BlockingCode);
        Assert.False(validation.CanStart);
        Assert.False(validation.CanClose);

        foreach (var result in new[]
        {
            await service.SaveQualityBoxReviewAsync("BOX-T", false, QualityOne, default),
            await service.SaveQualityBoxReviewAsync("BOX-T", true, QualityOne, default),
            await service.SaveReviewAsync(Key("T1"), false, QualityOne, default),
            await service.SaveReviewAsync(Key("T1"), true, QualityOne, default)
        })
        {
            Assert.Equal(422, result.StatusCode);
            Assert.Contains("PDF", result.Error);
        }
        Assert.Null((await db.Entries.AsNoTracking().SingleAsync()).WorkStartedAt);
    }

    [Fact]
    public async Task LowDpiAllowsStartButBlocksCloseUntilACoordinatorApprovesAnException()
    {
        await using var db = CreateDb();
        await SeedCompanyAsync(db, minDpi: 300);
        db.Entries.AddRange(Entry("L1", QualityOneId, "BOX-L"), Entry("L2", QualityOneId, "BOX-L"));
        db.Set<LoadEvidence>().AddRange(Evidence("L1"), Evidence("L2"));
        db.AuditResultFiles.AddRange(File(1, "L1.pdf", 2, dpi: 200), File(2, "L2.PDF", 2, dpi: 300));
        await db.SaveChangesAsync();
        var service = CreateService(db);
        var audit = TestServices.Audit(db);

        var validation = (await service.GetQualityValidationAsync(Key("L1"), QualityOne, default)).Value!;
        Assert.Equal(QualityValidationService.LowDpiCode, Assert.Single(validation.Files).BlockingCode);
        Assert.True(validation.CanStart);
        Assert.False(validation.CanClose);

        Assert.True((await service.SaveQualityBoxReviewAsync("BOX-L", false, QualityOne, default)).IsSuccess);
        var boxClose = await service.SaveQualityBoxReviewAsync("BOX-L", true, QualityOne, default);
        Assert.Equal((422, true), (boxClose.StatusCode, boxClose.Error!.Contains("DPI")));
        var recordClose = await service.SaveReviewAsync(Key("L1"), true, QualityOne, default);
        Assert.Equal((422, true), (recordClose.StatusCode, recordClose.Error!.Contains("DPI")));
        Assert.True((await service.SaveReviewAsync(Key("L2"), true, QualityOne, default)).IsSuccess);

        Assert.True((await audit.ApproveDpiOverrideAsync(1, Key("L1"), "Escaneo histórico aprobado", Coordinator, T0, default)).IsSuccess);
        var approved = (await service.GetQualityValidationAsync(Key("L1"), QualityOne, default)).Value!;
        Assert.True(approved.CanClose);
        Assert.Equal(1, approved.ApprovedDpiOverridesCount);
        Assert.True((await service.SaveQualityBoxReviewAsync("BOX-L", true, QualityOne, default)).IsSuccess);
        Assert.All(await db.Entries.AsNoTracking().ToListAsync(), record => Assert.NotNull(record.WorkCompletedAt));
    }

    [Fact]
    public async Task DpiOverrideRequiresCoordinatorAndAReasonAndCanBeRevoked()
    {
        await using var db = CreateDb();
        await SeedCompanyAsync(db, minDpi: 300);
        db.Entries.AddRange(Entry("D1", QualityOneId, "BOX-D"), Entry("D2", QualityOneId, "BOX-D"));
        db.Set<LoadEvidence>().AddRange(Evidence("D1"), Evidence("D2"));
        db.AuditResultFiles.AddRange(File(1, "D1.pdf", 2, dpi: 150), File(2, "D2.pdf", 2, dpi: 150));
        await db.SaveChangesAsync();
        var audit = TestServices.Audit(db);

        Assert.Equal(403, (await audit.ApproveDpiOverrideAsync(1, Key("D1"), "Motivo válido", QualityOne, T0, default)).StatusCode);
        Assert.Equal(403, (await audit.ApproveDpiOverrideAsync(1, Key("D1"), "Motivo válido", new Actor(11, "encargado", false, EmpresaId), T0, default)).StatusCode);
        foreach (var reason in new string?[] { null, "", "    ", "abcd", " ab  ", new string('x', 501) })
            Assert.Equal(400, (await audit.ApproveDpiOverrideAsync(1, Key("D1"), reason, Coordinator, T0, default)).StatusCode);
        Assert.Equal(404, (await audit.ApproveDpiOverrideAsync(2, Key("D1"), "Archivo de otro expediente", Coordinator, T0, default)).StatusCode);
        Assert.Null((await db.AuditResultFiles.AsNoTracking().SingleAsync(file => file.Id == 1)).DpiApprovedByUserId);

        Assert.True((await audit.ApproveDpiOverrideAsync(1, Key("D1"), "  " + new string('m', 500) + "  ", Coordinator, T0, default)).IsSuccess);
        var file = await db.AuditResultFiles.AsNoTracking().SingleAsync(item => item.Id == 1);
        Assert.Equal((CoordinatorId, T0, 500), (file.DpiApprovedByUserId!.Value, file.DpiApprovedAtUtc!.Value, file.DpiApprovalReason!.Length));

        Assert.Equal(403, (await audit.RevokeDpiOverrideAsync(1, Key("D1"), QualityOne, T0, default)).StatusCode);
        Assert.True((await audit.RevokeDpiOverrideAsync(1, Key("D1"), Coordinator, T0.AddHours(1), default)).IsSuccess);
        Assert.Null((await db.AuditResultFiles.AsNoTracking().SingleAsync(item => item.Id == 1)).DpiApprovalReason);
        Assert.Equal(404, (await audit.RevokeDpiOverrideAsync(1, Key("D1"), Coordinator, T0, default)).StatusCode);
        Assert.False((await CreateService(db).GetQualityValidationAsync(Key("D1"), Coordinator, default)).Value!.CanClose);
    }

    // ---------- helpers ----------

    private sealed record Tenant(int EmpresaId) : ITenantContext;

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static ProductionDbContext CreateDb(string? name = null) => new(new DbContextOptionsBuilder<ProductionDbContext>()
        .UseInMemoryDatabase(name ?? Guid.NewGuid().ToString("N")).Options, new Tenant(EmpresaId));

    private static ProductionService CreateService(ProductionDbContext db) =>
        TestServices.Production(db, new MutableTimeProvider(T0));

    private static async Task SeedCompanyAsync(ProductionDbContext db, int? minDpi)
    {
        db.Empresas.Add(new Empresa { Id = EmpresaId, Codigo = "EMP-000001", Nombre = "Proyecto", MinDpi = minDpi, IsActive = true });
        db.Users.AddRange(User(CoordinatorId, "coordinator", "admin"), User(QualityOneId, "quality1"), User(QualityTwoId, "quality2"),
            User(11, "manager", "encargado"), User(OtherCoordinatorId, "coordinator2", "admin"));
        db.EmpresaUsuarios.AddRange(
            new EmpresaUsuario { EmpresaId = EmpresaId, UserId = OtherCoordinatorId, Role = "admin", IsActive = true },
            new EmpresaUsuario { EmpresaId = EmpresaId, UserId = CoordinatorId, Role = "admin", IsActive = true },
            new EmpresaUsuario { EmpresaId = EmpresaId, UserId = QualityOneId, Role = "user", IsActive = true },
            new EmpresaUsuario { EmpresaId = EmpresaId, UserId = QualityTwoId, Role = "user", IsActive = true },
            new EmpresaUsuario { EmpresaId = EmpresaId, UserId = 11, Role = "encargado", IsActive = true });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// BOX-A: A1, A2 assigned to quality1 and completed (leader "Lider A"); every record belongs to the coordinator's boxes.
    /// BOX-B: B1 assigned to quality2, started. BOX-C: C1 unassigned, no files.
    /// Files: A1 (10 pages), A2 (5 pages, timestamp suffix), B1 (7 pages). Only A1 is externally completed.
    /// </summary>
    private static async Task<ProductionDbContext> SeedProductionAsync()
    {
        var db = CreateDb();
        await SeedCompanyAsync(db, minDpi: null);
        var a1 = Entry("A1", QualityOneId, "BOX-A", leader: "Lider A");
        var a2 = Entry("A2", QualityOneId, "BOX-A", leader: "Lider A");
        foreach (var record in new[] { a1, a2 })
        {
            record.WorkStartedAt = T0;
            record.WorkCompletedAt = T0.AddMinutes(30);
            record.WorkCompletedByUserId = QualityOneId;
        }
        var b1 = Entry("B1", QualityTwoId, "BOX-B");
        b1.WorkStartedAt = T0;
        var c1 = Entry("C1", null, "BOX-C");
        c1.AssignedAt = null;
        db.Entries.AddRange(a1, a2, b1, c1);
        db.Set<PlanimetriaBox>().AddRange(new[] { "BOX-A", "BOX-B", "BOX-C" }
            .Select(code => new PlanimetriaBox { EmpresaId = EmpresaId, CentralArchive = code }));
        db.Set<LoadEvidence>().AddRange(Evidence("A1", "COMPLETED"), Evidence("A2"), Evidence("B1"));
        db.AuditResultFiles.AddRange(File(1, "lote/A1.pdf", 10), File(2, @"lote\A2_20261201_101010.pdf", 5),
            File(3, "B1.pdf", 7), File(4, "otro.pdf", 99));
        await db.SaveChangesAsync();
        return db;
    }

    private static AppUser User(int id, string username, string role = "user") => new()
    {
        Id = id, Username = username, Role = role, IsActive = true, CreatedAt = T0.UtcDateTime, UpdatedAt = T0.UtcDateTime
    };

    private static ProductionEntry Entry(string id, int? assignedUserId, string box, string leader = "") => new()
    {
        EmpresaId = EmpresaId, RecordId = Key(id), Id = id, AssignedUserId = assignedUserId, AssignedAt = T0.AddDays(-1),
        ImportedAt = T0.AddDays(-2), ImportedByUserId = CoordinatorId, ImportBatchId = 1,
        ReceptionDateRaw = "", PysBox = "", ProcessingBox = box, SeriesOrSubseries = "", StorageUnit = "",
        Type = "", Number = "", Observations = "", Additional = "", LeaderName = leader, ConcurrencyToken = [1],
        CoordinatorUserId = CoordinatorId, CoordinatorAssignedAt = T0.AddDays(-3), CoordinatorAssignedByUserId = AdminId
    };

    /// <summary>Clave fija del expediente sembrado (letra + número, p. ej. "D1"), para usarla en rutas y evidencias.</summary>
    private static long Key(string id) => id[0] * 100L + long.Parse(id[1..]);

    private static LoadEvidence Evidence(string recordId, string status = "RUNNING") => new()
    {
        EmpresaId = EmpresaId, RecordId = Key(recordId), ResultId = ResultId, MatchType = "ID", UserId = QualityOneId,
        Status = status, RecordedAt = T0
    };

    private static AuditResultFile File(int id, string name, int pages, string? format = null, double? dpi = null) => new()
    {
        EmpresaId = EmpresaId, Id = id, ResultId = ResultId, TaskId = "task", FileName = name, Pages = pages,
        SizeBytes = 1024, FileFormat = format, DpiX = dpi, DpiY = dpi
    };
}
