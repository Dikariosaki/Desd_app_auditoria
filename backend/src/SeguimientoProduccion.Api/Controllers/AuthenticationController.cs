using System.Security.Claims;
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
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var user = await authentication.AuthenticateAsync(request.Username, request.Password, cancellationToken);
        if (user is null) return Unauthorized(new { error = "Usuario o contraseña incorrectos." });
        if (user.IsSuperAdmin) return Ok(tokens.IssueGlobalAdmin(user));
        var empresas = await authentication.GetEmpresasAsync(user, cancellationToken);
        if (empresas.Count == 0 && !user.IsSuperAdmin)
            return StatusCode(403, new { error = "Tu cuenta no tiene empresas activas asignadas." });
        if (empresas.Count == 1)
            return Ok(tokens.Issue(user, empresas[0]));
        return Ok(tokens.IssueSelection(user, empresas));
    }

    [AllowAnonymous]
    [EnableRateLimiting("company-selection")]
    [HttpPost("select-company")]
    public async Task<ActionResult<LoginResponse>> SelectCompany(TenantSelectionRequest request, CancellationToken cancellationToken)
    {
        var principal = tokens.ValidateSelectionToken(request.SelectionToken);
        if (principal is null && User.Identity?.IsAuthenticated == true
            && User.FindFirstValue("global_admin") == "true"
            && User.FindFirstValue("is_super_admin") == "true")
            principal = User;
        if (!int.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized(new { error = "La selección de empresa venció. Inicia sesión de nuevo." });
        var user = await authentication.GetUserAsync(userId, cancellationToken);
        if (user is null || !user.IsActive) return Unauthorized();
        if (request.EmpresaId is not int empresaId) return BadRequest();
        if (empresaId == 0)
            return user.IsSuperAdmin ? Ok(tokens.IssueCompanyAdministration(user)) : Forbid();
        var access = await authentication.GetEmpresaAccessAsync(user, empresaId, cancellationToken);
        return access is null ? Forbid() : Ok(tokens.Issue(user, access));
    }

    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [HttpPost("bootstrap")]
    public async Task<IActionResult> Bootstrap(BootstrapAdminRequest request, CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment()) return NotFound();
        if (await authentication.HasAnyUsersAsync(cancellationToken))
            return Conflict(new { error = "El asistente de configuración solo funciona cuando no hay cuentas." });
        var user = await authentication.CreateOrUpdateBootstrapAdminAsync(request.Username, request.Password, cancellationToken);
        if (user.IsSuperAdmin) return Ok(tokens.IssueGlobalAdmin(user));
        var empresas = await authentication.GetEmpresasAsync(user, cancellationToken);
        return Ok(tokens.IssueSelection(user, empresas));
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<SafeUser>> Me(CancellationToken cancellationToken)
    {
        var user = await authentication.GetUserAsync(CurrentActor.UserId, cancellationToken);
        return user is null || !user.IsActive
            ? Unauthorized()
            : Ok(new SafeUser(user.Id, user.Username, CurrentActor.Role, CurrentActor.IsAdmin, user.IsActive, user.IsSuperAdmin));
    }
}
