using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SeguimientoProduccion.Api.Contracts;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Services;

namespace SeguimientoProduccion.Api.Controllers;

[Route("api/auth")]
public sealed class AuthenticationController(AuthenticationService authentication, JwtTokenIssuer tokens, IWebHostEnvironment environment) : ApiControllerBase
{
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [HttpPost("login")]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var user = await authentication.AuthenticateAsync(request.Username, request.Password, cancellationToken);
        return user is null ? Unauthorized(new { error = "Usuario o contraseña incorrectos." }) : Ok(tokens.Issue(user));
    }

    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [HttpPost("bootstrap")]
    public async Task<ActionResult<LoginResponse>> Bootstrap(BootstrapAdminRequest request, CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment()) return NotFound();
        if ((await authentication.GetUsersAsync(cancellationToken)).Count > 0)
            return Conflict(new { error = "El asistente de configuración solo funciona cuando no hay cuentas." });
        var user = await authentication.CreateOrUpdateBootstrapAdminAsync(request.Username, request.Password, cancellationToken);
        return Ok(tokens.Issue(user));
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<SafeUser>> Me(CancellationToken cancellationToken)
    {
        var user = await authentication.GetUserAsync(CurrentActor.UserId, cancellationToken);
        return user is null || !user.IsActive
            ? Unauthorized()
            : Ok(new SafeUser(user.Id, user.Username, user.HasAdministratorAccess ? "admin" : user.Role, user.IsAdmin, user.IsActive));
    }
}
