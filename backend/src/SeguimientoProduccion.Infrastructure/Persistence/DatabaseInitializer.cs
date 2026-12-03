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
            command.CommandText = await ReadSchemaAsync();
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private static async Task<string> ReadSchemaAsync()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resource = assembly.GetManifestResourceNames().Single(name => name.EndsWith("Persistence.Schema.sql", StringComparison.Ordinal));
        await using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}
