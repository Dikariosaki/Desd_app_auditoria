using System.Reflection;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Infrastructure.Persistence;

namespace SeguimientoProduccion.Api.Extensions;

public static class WebApplicationExtensions
{
    public static WebApplication UseProductionApi(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseCors();
        app.UseRateLimiter();
        if (app.Configuration.GetValue("Security:UseHttpsRedirection", !app.Environment.IsDevelopment()))
            app.UseHttpsRedirection();
        if (app.Configuration.GetValue("Swagger:Enabled", true))
        {
            // Rutas relativas y PathBase: en IIS la API cuelga de una subaplicación (/DESDAPI).
            app.UseSwagger(options => options.PreSerializeFilters.Add((document, request) =>
                document.Servers = [new() { Url = request.PathBase.HasValue ? request.PathBase.Value : "/" }]));
            app.UseSwaggerUI(options => options.SwaggerEndpoint("v1/swagger.json", "Seguimiento de producción API v1"));
        }
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        // El despliegue automatico comprueba que responde la compilacion recien copiada.
        var deploymentId = typeof(WebApplicationExtensions).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "DeploymentId")?.Value ?? "local";
        app.MapGet("/api/health", () => Results.Ok(new { service = "SeguimientoProduccion.Api", status = "ok", deploymentId })).AllowAnonymous();
        return app;
    }

    public static async Task InitializeProductionDataAsync(this WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductionDbContext>();
        if (app.Configuration.GetValue("Database:InitializeSchema", false))
            await DatabaseInitializer.InitializeAsync(db);

        var bootstrapUsername = Environment.GetEnvironmentVariable("AUTH_BOOTSTRAP_ADMIN_USERNAME");
        var bootstrapPassword = Environment.GetEnvironmentVariable("AUTH_BOOTSTRAP_ADMIN_PASSWORD");
        if (!string.IsNullOrWhiteSpace(bootstrapUsername) || !string.IsNullOrWhiteSpace(bootstrapPassword))
        {
            if (string.IsNullOrWhiteSpace(bootstrapUsername) || string.IsNullOrWhiteSpace(bootstrapPassword) || bootstrapPassword.Length < 12)
                throw new InvalidOperationException("Configura ambos valores AUTH_BOOTSTRAP_ADMIN_USERNAME y AUTH_BOOTSTRAP_ADMIN_PASSWORD; la contraseña debe tener al menos 12 caracteres.");
            await scope.ServiceProvider.GetRequiredService<AuthenticationService>()
                .CreateOrUpdateBootstrapAdminAsync(bootstrapUsername, bootstrapPassword, CancellationToken.None);
        }
    }
}
