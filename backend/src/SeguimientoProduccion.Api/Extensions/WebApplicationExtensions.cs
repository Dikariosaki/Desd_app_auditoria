using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Infrastructure.Persistence;

namespace SeguimientoProduccion.Api.Extensions;

public static class WebApplicationExtensions
{
    public static WebApplication UseProductionApi(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseRateLimiter();
        if (app.Configuration.GetValue("Security:UseHttpsRedirection", !app.Environment.IsDevelopment()))
            app.UseHttpsRedirection();
        if (app.Configuration.GetValue("Swagger:Enabled", app.Environment.IsDevelopment()))
        {
            app.UseSwagger();
            app.UseSwaggerUI(options => options.SwaggerEndpoint("/swagger/v1/swagger.json", "Seguimiento de producción API v1"));
        }
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapGet("/api/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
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
