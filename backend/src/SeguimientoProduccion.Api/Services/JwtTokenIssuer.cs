using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using SeguimientoProduccion.Api.Contracts;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Api.Services;

public sealed class JwtTokenIssuer(byte[] signingKey, string issuer, string audience, TimeProvider clock)
{
    public LoginResponse Issue(AppUser user)
    {
        var now = clock.GetUtcNow();
        var expires = now.AddHours(8);
        var role = user.HasAdministratorAccess ? "admin" : user.Role;
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, role),
            new Claim("is_admin", user.IsAdmin ? "true" : "false")
        };
        var credentials = new SigningCredentials(new SymmetricSecurityKey(signingKey), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(issuer, audience, claims, now.UtcDateTime, expires.UtcDateTime, credentials);
        return new LoginResponse(new JwtSecurityTokenHandler().WriteToken(token), expires,
            new SafeUser(user.Id, user.Username, role, user.IsAdmin, user.IsActive));
    }
}
