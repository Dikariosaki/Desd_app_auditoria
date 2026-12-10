using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Infrastructure.Persistence;

namespace SeguimientoProduccion.Tests;

public sealed class LoadEvidenceSqlTests
{
    private sealed class SqlServerFactAttribute : FactAttribute
    {
        public SqlServerFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TRACKING_TEST_SQL")))
                Skip = "Requiere TRACKING_TEST_SQL con acceso a una base SQL Server multitenant de pruebas migrada.";
        }
    }

    private sealed record Tenant(int EmpresaId) : ITenantContext;

    [SqlServerFact]
    public async Task AssignmentPageReadsMigratedView()
    {
        var options = new DbContextOptionsBuilder<ProductionDbContext>()
            .UseSqlServer(Environment.GetEnvironmentVariable("TRACKING_TEST_SQL")).Options;
        await using var db = new ProductionDbContext(options, new Tenant(2));
        var assignments = new AssignmentRepository(db);
        var entries = new EntryRepository(db);
        var inventory = new InventoryRepository(db);
        var page = await assignments.GetAssignmentsAsync(new ProductionAssignmentQuery(null, "all", null, 1, 10), default);
        Assert.Equal(Math.Min(10, page.TotalCount), page.Items.Count);
        var records = await entries.GetDashboardEntriesAsync([], true, null, null, null, default);
        Assert.All(records, record => Assert.Equal(2, record.EmpresaId));
        var ids = records.Where(record => record.Evidence is not null)
            .Select(record => record.Evidence!.ResultId).Distinct().ToArray();
        var progress = await inventory.GetDashboardLoadProgressAsync(ids, default);
        Assert.Equal(ids.Order(), progress.Select(item => item.ResultId).Order());
        Assert.All(progress, item => Assert.True(item.PagesSucceeded <= item.PagesProcessed));
    }

    [SqlServerFact]
    public async Task ViewRecognizesBoxIdRetriesAndTenantBoundaries()
    {
        await using var connection = new SqlConnection(Environment.GetEnvironmentVariable("TRACKING_TEST_SQL"));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE #production_record(empresa_id int, id nvarchar(250), processing_box nvarchar(4000));
            CREATE TABLE #result(empresa_id int, id int, user_id int, collection_id nvarchar(250), created_at datetime2, deleted_at datetime2);
            CREATE TABLE #result_status(empresa_id int, id int, result_id int, status varchar(16), last_updated datetime2);
            CREATE TABLE #result_file(empresa_id int, id int, result_id int, filename nvarchar(500));
            CREATE TABLE #result_item(empresa_id int, result_id int, result_file_id int, data nvarchar(max));
            CREATE TABLE #users(id int, username nvarchar(250));
            INSERT #production_record VALUES (1,'001','C1'),(1,'002','C1'),(2,'001','C1'),(1,'003','C2'),(1,'004','C2');
            INSERT #result VALUES (1,1,10,'CAJA_C1','20261201',NULL),(1,2,11,'CAJA_C1','20261202',NULL),
                (1,3,12,'CAJA_C1','20261203',NULL),(1,4,10,'otra','20261204',NULL),(1,5,12,'CAJA_C2','20261201','20261202'),
                (2,6,12,'001','20261205',NULL),(1,7,12,'004','20261201',NULL);
            INSERT #result_status VALUES (1,1,1,'FAILED','20261201'),(1,2,2,'COMPLETED','20261202'),
                (1,3,3,'COMPLETED','20261203'),(1,4,4,'COMPLETED','20261204'),(1,5,5,'COMPLETED','20261201'),
                (2,6,6,'FAILED','20261205'),(1,7,7,'RUNNING','20261201');
            INSERT #result_file VALUES (1,20,2,'CAJA-C1_20261202_120000.pdf'),(1,40,4,'otro.pdf');
            INSERT #result_item VALUES (1,NULL,40,'{"nombre_archivo":"003_20261204_090000.pdf"}'),
                (1,4,40,'{"production_record_id":"003"}'),(1,2,40,'{"production_record_id":"004"}');
            INSERT #users VALUES (10,'Ana'),(11,'Luis'),(12,'Eva');
            """;
        await command.ExecuteNonQueryAsync();
        var assembly = typeof(DatabaseInitializer).Assembly;
        var path = assembly.GetManifestResourceNames().Single(name => name.EndsWith(".Tracking.sql"));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(path)!);
        var sql = (await reader.ReadToEndAsync()).Split("CREATE OR ALTER VIEW dbo.production_load_evidence AS")[1];
        foreach (var table in new[] { "production_record", "result_status", "result_file", "result_item" })
            sql = sql.Replace("dbo." + table, "#" + table);
        command.CommandText = sql.Replace("dbo.[result]", "#result").Replace("dbo.[user]", "#users");
        var evidence = new Dictionary<(int, string), (int, int, string)>();
        await using var rows = await command.ExecuteReaderAsync();
        while (await rows.ReadAsync())
            evidence.Add((rows.GetInt32(0), rows.GetString(1)), (rows.GetInt32(2), rows.GetInt32(4), rows.GetString(6)));
        Assert.Equal(5, evidence.Count);
        Assert.Equal((2, 11, "COMPLETED"), evidence[(1, "001")]);
        Assert.Equal((2, 11, "COMPLETED"), evidence[(1, "002")]);
        Assert.Equal((4, 10, "COMPLETED"), evidence[(1, "003")]);
        Assert.Equal((7, 12, "RUNNING"), evidence[(1, "004")]);
        Assert.Equal((6, 12, "FAILED"), evidence[(2, "001")]);
    }
}
