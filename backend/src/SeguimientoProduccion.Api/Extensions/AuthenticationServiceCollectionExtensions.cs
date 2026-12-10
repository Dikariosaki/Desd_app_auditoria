using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using SeguimientoProduccion.Api.Controllers;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Abstractions;

namespace SeguimientoProduccion.Api.Extensions;

public static class AuthenticationServiceCollectionExtensions
{
    public static IServiceCollection AddProductionAuthentication(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        var issuer = configuration["Auth:Issuer"] ?? "DESD.Production";
        var audience = configuration["Auth:Audience"] ?? "DESD.Production.Web";
        var secret = Environment.GetEnvironmentVariable("AUTH_SIGNING_KEY");
        byte[] signingKey;
        if (!string.IsNullOrWhiteSpace(secret) && Encoding.UTF8.GetByteCount(secret) >= 32)
            signingKey = Encoding.UTF8.GetBytes(secret);
        else if (environment.IsDevelopment())
            signingKey = RandomNumberGenerator.GetBytes(64);
        else
            throw new InvalidOperationException("Define AUTH_SIGNING_KEY con al menos 32 caracteres en producción.");

        services.AddSingleton(new JwtTokenIssuer(signingKey, issuer, audience, TimeProvider.System));
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = true;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = issuer,
                ValidateAudience = true,
                ValidAudience = audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(signingKey),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
                NameClaimType = ClaimTypes.Name,
                RoleClaimType = ClaimTypes.Role
            };
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = async context =>
                {
                    var idValue = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                    if (!int.TryParse(idValue, out var id)) { context.Fail("Token sin identidad válida."); return; }
                    var repository = context.HttpContext.RequestServices.GetRequiredService<IUserRepository>();
                    var empresaRepository = context.HttpContext.RequestServices.GetRequiredService<IEmpresaRepository>();
                    var empresaValue = context.Principal?.FindFirstValue("empresa_id");
                    var user = await repository.FindGlobalUserByIdAsync(id, context.HttpContext.RequestAborted);
                    if (user is null || !user.IsActive) { context.Fail("La cuenta está inactiva."); return; }
                    if (context.Principal?.FindFirstValue("global_admin") == "true")
                    {
                        if (!user.IsSuperAdmin) context.Fail("La cuenta no tiene acceso global.");
                    }
                    string? role = null;
                    if (context.Principal?.FindFirstValue("global_admin") == "true")
                        role = "admin";
                    else if (int.TryParse(empresaValue, out var empresaId))
                        role = (await empresaRepository.GetEmpresaAccessAsync(id, empresaId, user.IsSuperAdmin, context.HttpContext.RequestAborted))?.Role;
                    if (role is null) { context.Fail("La cuenta no tiene acceso a la empresa seleccionada."); return; }
                    if (context.Principal?.Identity is not ClaimsIdentity identity) { context.Fail("Identidad no válida."); return; }
                    foreach (var claim in identity.FindAll(ClaimTypes.Role).ToArray()) identity.RemoveClaim(claim);
                    foreach (var claim in identity.FindAll("is_admin").ToArray()) identity.RemoveClaim(claim);
                    foreach (var claim in identity.FindAll("is_super_admin").ToArray()) identity.RemoveClaim(claim);
                    identity.AddClaim(new Claim(ClaimTypes.Role, role));
                    identity.AddClaim(new Claim("is_admin", role == "admin" ? "true" : "false"));
                    identity.AddClaim(new Claim("is_super_admin", user.IsSuperAdmin ? "true" : "false"));
                    identity.AddClaim(new Claim(ClaimTypes.Name, user.Username));
                }
            };
        });
        services.AddAuthorization(options => options.AddPolicy(CompaniesController.Policy,
            policy => policy.RequireAuthenticatedUser().RequireClaim("is_super_admin", "true")));
        return services;
    }
}
