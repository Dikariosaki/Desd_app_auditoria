using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using SeguimientoProduccion.Api.Contracts;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Api.Services;

public sealed class JwtTokenIssuer(byte[] signingKey, string issuer, string audience, TimeProvider clock)
{
    private static readonly TenantOption CompanyAdministration = new(0, "", "Administrar empresas", "admin");

    public TenantSelectionResponse IssueSelection(AppUser user, IReadOnlyList<EmpresaAccess> empresas)
    {
        var now = clock.GetUtcNow();
        var expires = now.AddMinutes(5);
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim("token_purpose", "tenant_selection")
        };
        var safeRole = user.IsSuperAdmin ? "admin" : user.Role;
        var options = empresas.Select(ToTenantOption);
        if (user.IsSuperAdmin) options = options.Append(CompanyAdministration);
        return new TenantSelectionResponse(WriteToken(claims, now, expires), expires,
            new SafeUser(user.Id, user.Username, safeRole, user.IsSuperAdmin, user.IsActive, user.IsSuperAdmin),
            options.ToArray());
    }

    public LoginResponse Issue(AppUser user, EmpresaAccess access) => Issue(user, ToTenantOption(access));

    private static TenantOption ToTenantOption(EmpresaAccess access) =>
        new(access.Empresa.Id, access.Empresa.Codigo, access.Empresa.Nombre, access.Role, access.Empresa.NombreProducto);

    public LoginResponse IssueCompanyAdministration(AppUser user) => Issue(user, CompanyAdministration);

    private LoginResponse Issue(AppUser user, TenantOption empresa)
    {
        var now = clock.GetUtcNow();
        var expires = now.AddHours(8);
        var role = empresa.Role;
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, role),
            new Claim("is_admin", role == "admin" ? "true" : "false"),
            new Claim("is_super_admin", user.IsSuperAdmin ? "true" : "false"),
            new Claim("empresa_id", empresa.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
        };
        return new LoginResponse(WriteToken(claims, now, expires), expires,
            new SafeUser(user.Id, user.Username, role, role == "admin", user.IsActive, user.IsSuperAdmin),
            empresa);
    }

    public LoginResponse IssueGlobalAdmin(AppUser user)
    {
        var now = clock.GetUtcNow();
        var expires = now.AddHours(8);
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, "admin"),
            new Claim("is_admin", "true"),
            new Claim("is_super_admin", "true"),
            new Claim("global_admin", "true")
        };
        return new LoginResponse(WriteToken(claims, now, expires), expires,
            new SafeUser(user.Id, user.Username, "admin", true, user.IsActive, true), null);
    }

    public ClaimsPrincipal? ValidateSelectionToken(string token)
    {
        try
        {
            var principal = new JwtSecurityTokenHandler().ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuer = true, ValidIssuer = issuer,
                ValidateAudience = true, ValidAudience = audience,
                ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(signingKey),
                ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(30)
            }, out _);
            return principal.FindFirstValue("token_purpose") == "tenant_selection" ? principal : null;
        }
        catch (SecurityTokenException) { return null; }
        catch (ArgumentException) { return null; }
    }

    private string WriteToken(IEnumerable<Claim> claims, DateTimeOffset now, DateTimeOffset expires)
    {
        var credentials = new SigningCredentials(new SymmetricSecurityKey(signingKey), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(issuer, audience, claims, now.UtcDateTime, expires.UtcDateTime, credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
