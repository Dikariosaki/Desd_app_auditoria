using Microsoft.OpenApi;
using SeguimientoProduccion.Api.Services;

namespace SeguimientoProduccion.Api.Extensions;

public static class SwaggerServiceCollectionExtensions
{
    public static IServiceCollection AddProductionSwagger(this IServiceCollection services)
    {
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo { Title = "Seguimiento de producción API", Version = "v1" });
            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "Token JWT obtenido en /api/auth/login."
            });
            options.OperationFilter<SwaggerAuthorizeOperationFilter>();
        });
        return services;
    }
}
