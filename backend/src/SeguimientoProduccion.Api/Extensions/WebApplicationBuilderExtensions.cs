using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Infrastructure.Persistence;
using SeguimientoProduccion.Infrastructure.Security;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

namespace SeguimientoProduccion.Api.Extensions;

public static class WebApplicationBuilderExtensions
{
    public static WebApplicationBuilder ConfigureProductionApi(this WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(options =>
            options.Limits.MaxRequestBodySize = ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024);

        builder.Services.AddControllers();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddProblemDetails();
        builder.Services.AddProductionSwagger();
        builder.Services.AddProductionDatabase(builder.Configuration);
        builder.Services.AddProductionAuthentication(builder.Configuration, builder.Environment);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ProductionSpreadsheetReader>();
        builder.Services.AddScoped<IProductionRepository, EfProductionRepository>();
        builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
        builder.Services.AddScoped<IPasswordHasher, BCryptPasswordHasher>();
        builder.Services.AddScoped<AuthenticationService>();
        builder.Services.AddScoped<EmpresaService>();
        builder.Services.AddScoped<AuditResultsService>();
        builder.Services.AddScoped<ProductionService>();
        builder.Services.AddRateLimiter(options => options.AddPolicy("login", context =>
            RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 8,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            })));

        return builder;
    }
}
