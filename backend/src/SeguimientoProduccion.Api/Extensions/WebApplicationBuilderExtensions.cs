using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Infrastructure.Persistence;
using SeguimientoProduccion.Infrastructure.Security;
using Microsoft.AspNetCore.RateLimiting;
using System.Net;
using System.Threading.RateLimiting;

namespace SeguimientoProduccion.Api.Extensions;

public static class WebApplicationBuilderExtensions
{
    public static WebApplicationBuilder ConfigureProductionApi(this WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(options =>
            options.Limits.MaxRequestBodySize = ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024);

        builder.Services.AddControllers();
        // Abierto a cualquier origen por ahora; la autenticación va por token en Authorization, sin cookies.
        builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
            policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("Retry-After", "Content-Disposition")));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddProblemDetails();
        builder.Services.AddProductionSwagger();
        builder.Services.AddProductionDatabase(builder.Configuration);
        builder.Services.AddProductionAuthentication(builder.Configuration, builder.Environment);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddHostedService<EvidenceSyncService>();
        builder.Services.AddSingleton<ProductionSpreadsheetReader>();
        builder.Services.AddSingleton<AssignmentSpreadsheetReader>();
        builder.Services.AddSingleton<UserSpreadsheetReader>();
        builder.Services.AddSingleton<UserNamesSpreadsheetReader>();
        builder.Services.AddSingleton<QualityValidationService>();
        builder.Services.AddScoped<IUserRepository, UserRepository>();
        builder.Services.AddScoped<IEmpresaRepository, EmpresaRepository>();
        builder.Services.AddScoped<IEntryRepository, EntryRepository>();
        builder.Services.AddScoped<IQualityRepository, QualityRepository>();
        builder.Services.AddScoped<ICoordinatorRepository, CoordinatorRepository>();
        builder.Services.AddScoped<IInventoryRepository, InventoryRepository>();
        builder.Services.AddScoped<IImportRepository, ImportRepository>();
        builder.Services.AddScoped<IAssignmentRepository, AssignmentRepository>();
        builder.Services.AddScoped<IAuditRepository, AuditRepository>();
        builder.Services.AddScoped<IPlanimetriaRepository, PlanimetriaRepository>();
        builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
        builder.Services.AddScoped<IPasswordHasher, BCryptPasswordHasher>();
        builder.Services.AddScoped<AuthenticationService>();
        builder.Services.AddScoped<EmpresaService>();
        builder.Services.AddScoped<AuditResultsService>();
        builder.Services.AddScoped<ProductionService>();
        builder.Services.AddScoped<PlanimetriaService>();
        builder.Services.AddScoped<LoadedBoxAssignmentService>();
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                context.HttpContext.Response.Headers["Retry-After"] = "60";
                await context.HttpContext.Response.WriteAsJsonAsync(
                    new { error = "Demasiados intentos. Espera un minuto antes de volver a intentarlo." }, cancellationToken);
            };
            options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
                ClientAddress(context), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 8,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true
                }));
            options.AddPolicy("company-selection", context => RateLimitPartition.GetFixedWindowLimiter(
                ClientAddress(context), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 30,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true
                }));
        });

        return builder;
    }

    private static string ClientAddress(HttpContext context)
    {
        var forwardedFor = context.Request.Headers["X-Forwarded-For"].ToString();
        var lastForwardedAddress = forwardedFor.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault();
        if (lastForwardedAddress is not null && IPAddress.TryParse(lastForwardedAddress, out var clientAddress))
            return clientAddress.MapToIPv6().ToString();

        return context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown";
    }
}
