using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(ProductionDbContext db, CancellationToken cancellationToken = default)
    {
        if (!db.Database.IsSqlServer()) return;
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            foreach (var name in new[] { "Schema.sql", "Tracking.sql" })
            {
                var sql = await ReadSchemaAsync(name);
                foreach (var batch in sql.ReplaceLineEndings("\n").Split("\nGO\n"))
                {
                    command.CommandText = batch;
                    await command.ExecuteNonQueryAsync(cancellationToken);
                }
            }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private static async Task<string> ReadSchemaAsync(string fileName)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resource = assembly.GetManifestResourceNames().Single(name => name.EndsWith("Persistence." + fileName, StringComparison.Ordinal));
        await using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}
