using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SeguimientoProduccion.Infrastructure.Persistence;

namespace SeguimientoProduccion.Api.Extensions;

public static class DatabaseServiceCollectionExtensions
{
    public static IServiceCollection AddProductionDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Production")
            ?? throw new InvalidOperationException("Configura ConnectionStrings:Production para SQL Server.");
        var sqlConnection = new SqlConnectionStringBuilder(connectionString)
        {
            TrustServerCertificate = true
        };

        if (string.IsNullOrWhiteSpace(sqlConnection.DataSource))
        {
            var server = configuration["Database:Server"];
            if (string.IsNullOrWhiteSpace(server))
                throw new InvalidOperationException("Configura Database:Server para SQL Server.");
            var port = configuration.GetValue<int?>("Database:Port");
            if (port is < 1 or > 65535)
                throw new InvalidOperationException("Database:Port debe estar entre 1 y 65535.");
            sqlConnection.DataSource = port is null ? server : $"{server},{port}";
        }

        if (string.IsNullOrWhiteSpace(sqlConnection.InitialCatalog))
            sqlConnection.InitialCatalog = configuration["Database:Name"] ?? "Desd_app";

        return services.AddDbContext<ProductionDbContext>(options => options.UseSqlServer(sqlConnection.ConnectionString).AddInterceptors(new UniqueFilesInterceptor()));
    }
}
