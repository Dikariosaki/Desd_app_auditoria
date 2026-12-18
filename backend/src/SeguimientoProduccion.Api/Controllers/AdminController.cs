using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SeguimientoProduccion.Api.Contracts;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Api.Controllers;

[Route("api/admin")]
[Authorize(Roles = "admin,encargado,manager")]
public sealed class AdminController(AuthenticationService authentication, ProductionService production) : ApiControllerBase
{
    [HttpGet("platform/users")]
    [Authorize(Policy = CompaniesController.Policy)]
    public async Task<IActionResult> GetProjectUsers(CancellationToken cancellationToken)
    {
        if (User.FindFirstValue("global_admin") != "true") return Forbid();
        return Ok(await authentication.GetProjectUsersAsync(cancellationToken));
    }

    [HttpGet("users")]
    public async Task<IActionResult> GetUsers([FromQuery] int? empresaId, CancellationToken cancellationToken)
    {
        if (User.FindFirstValue("global_admin") == "true")
        {
            if (empresaId is null or <= 0) return BadRequest(new { error = "Selecciona una empresa para consultar sus usuarios." });
            return Ok((await authentication.GetUsersForEmpresaAsync(empresaId.Value, cancellationToken)).Select(ToSafeUser).ToArray());
        }
        if (empresaId is not null) return Forbid();
        return Ok((await authentication.GetUsersAsync(cancellationToken)).Select(ToSafeUser).ToArray());
    }

    [HttpPost("users")]
    public async Task<IActionResult> CreateUser(UserCreateRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Username)) return BadRequest(new { error = "El usuario es obligatorio." });
        if (request.Password.Length < 12) return BadRequest(new { error = "La contraseña debe tener al menos 12 caracteres." });
        // Solo un administrador puede crear otro: la cuenta es global y no pertenece a una empresa.
        if (request.Role.Trim().Equals("administrator", StringComparison.OrdinalIgnoreCase))
        {
            if (User.FindFirstValue("global_admin") != "true") return Forbid();
            if (await authentication.FindUserByUsernameAsync(request.Username, cancellationToken) is not null)
                return Conflict(new { error = "Ese nombre de usuario ya existe." });
            var administrator = await authentication.CreateAdministratorAsync(request.Username, request.Password, cancellationToken);
            return Created($"/api/admin/users/{administrator.Id}", ToSafeUser(administrator));
        }
        var role = NormalizeCreateRole(request.Role);
        if (role is null) return BadRequest(new { error = "Solo puedes crear Líder operativo o Digitalizador." });
        if (await authentication.FindUserByUsernameAsync(request.Username, cancellationToken) is not null)
            return Conflict(new { error = "Ese nombre de usuario ya existe." });
        var draft = new AppUser
        {
            Username = request.Username.Trim(), Role = role, IsAdmin = false, IsActive = true,
            FirstName = UserNames.Clean(request.FirstName), LastName = UserNames.Clean(request.LastName)
        };
        AppUser user;
        if (User.FindFirstValue("global_admin") == "true")
        {
            if (request.EmpresaId is null or <= 0) return BadRequest(new { error = "Selecciona la empresa del usuario." });
            user = await authentication.SaveUserForEmpresaAsync(draft, request.EmpresaId.Value, request.Password, cancellationToken);
        }
        else
        {
            if (request.EmpresaId is not null) return Forbid();
            user = await authentication.SaveUserAsync(draft, request.Password, cancellationToken);
        }
        return Created($"/api/admin/users/{user.Id}", ToSafeUser(user));
    }

    [HttpGet("users/template")]
    public IActionResult UsersTemplate(UserSpreadsheetReader reader) =>
        File(reader.CreateTemplate(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "plantilla-usuarios.xlsx");

    /// <summary>
    /// Crea cuentas desde un Excel (USUARIO, ROL). La contraseña inicial es el rol seguido del usuario: digitalizador1007106371 o lider1234…
    /// Cada fila es independiente: las que ya existen o tienen datos inválidos se rechazan con su motivo.
    /// </summary>
    [HttpPost("users/import-excel")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024)]
    public async Task<IActionResult> ImportUsers(IFormFile? file, UserSpreadsheetReader reader, [FromQuery] int? empresaId,
        CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0) return BadRequest(new { error = "Selecciona un archivo .xlsx." });
        if (!Path.GetExtension(file.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Solo se admiten archivos .xlsx." });
        if (file.Length > ProductionSpreadsheetReader.MaximumFileBytes)
            return BadRequest(new { error = "El archivo supera el límite de 10 MB." });
        var globalAdmin = User.FindFirstValue("global_admin") == "true";
        if (globalAdmin ? empresaId is null or <= 0 : empresaId is not null)
            return globalAdmin ? BadRequest(new { error = "Selecciona la empresa de los usuarios." }) : Forbid();
        SpreadsheetParseResult<UserSpreadsheetRow> parsed;
        try
        {
            await using var stream = file.OpenReadStream();
            using var workbook = new ClosedXML.Excel.XLWorkbook(stream);
            parsed = reader.Read(workbook);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidDataException)
        {
            return BadRequest(new { error = "No se pudo leer el libro. Usa un archivo .xlsx válido." });
        }
        if (parsed.Errors.Count > 0) return UnprocessableEntity(new Application.Contracts.AssignmentImportSummary(0, parsed.Errors.Count, parsed.Errors));
        if (parsed.Rows.Count == 0) return BadRequest(new { error = "La hoja no contiene filas de datos." });

        var errors = new List<Application.Contracts.ImportRowError>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var created = 0;
        foreach (var row in parsed.Rows)
        {
            var username = row.Username.Trim();
            var role = UserSpreadsheetReader.ParseRole(row.Role);
            string? error = null;
            if (row.HasFormula) error = "No se admiten fórmulas; pega los valores antes de cargar el archivo.";
            else if (username.Length is 0 or > 250) error = "El usuario es obligatorio y no puede superar 250 caracteres.";
            else if (role is null) error = "ROL debe ser Digitalizador o Líder.";
            else if (role.Value.PasswordPrefix.Length + username.Length < 12)
                error = $"La contraseña inicial ({role.Value.PasswordPrefix}{username}) tiene menos de 12 caracteres; créala a mano con una contraseña más larga.";
            else if (!seen.Add(username)) error = "El usuario está repetido en el archivo.";
            else if (await authentication.FindUserByUsernameAsync(username, cancellationToken) is not null) error = "Ese usuario ya existe.";
            if (error is not null) { errors.Add(new(row.RowNumber, username, error)); continue; }

            var draft = new AppUser { Username = username, Role = role!.Value.Role, IsAdmin = false, IsActive = true };
            var password = role.Value.PasswordPrefix + username;
            if (globalAdmin) await authentication.SaveUserForEmpresaAsync(draft, empresaId!.Value, password, cancellationToken);
            else await authentication.SaveUserAsync(draft, password, cancellationToken);
            created++;
        }
        return Ok(new Application.Contracts.AssignmentImportSummary(created, errors.Count, errors));
    }

    [HttpGet("users/names-template")]
    public IActionResult UserNamesTemplate(UserNamesSpreadsheetReader reader) =>
        File(reader.CreateTemplate(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "plantilla-nombres-usuarios.xlsx");

    /// <summary>
    /// Actualiza nombres y apellidos desde un Excel (USUARIO, NOMBRES, APELLIDOS). Solo cuentas que ya existen en la empresa;
    /// no crea cuentas ni cambia rol, contraseña o estado. Cada fila es independiente.
    /// </summary>
    [HttpPost("users/import-names-excel")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024)]
    public async Task<IActionResult> ImportUserNames(IFormFile? file, UserNamesSpreadsheetReader reader, [FromQuery] int? empresaId,
        CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0) return BadRequest(new { error = "Selecciona un archivo .xlsx." });
        if (!Path.GetExtension(file.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Solo se admiten archivos .xlsx." });
        if (file.Length > ProductionSpreadsheetReader.MaximumFileBytes)
            return BadRequest(new { error = "El archivo supera el límite de 10 MB." });
        var globalAdmin = User.FindFirstValue("global_admin") == "true";
        if (globalAdmin ? empresaId is null or <= 0 : empresaId is not null)
            return globalAdmin ? BadRequest(new { error = "Selecciona la empresa de los usuarios." }) : Forbid();
        SpreadsheetParseResult<UserNamesRow> parsed;
        try
        {
            await using var stream = file.OpenReadStream();
            using var workbook = new ClosedXML.Excel.XLWorkbook(stream);
            parsed = reader.Read(workbook);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidDataException)
        {
            return BadRequest(new { error = "No se pudo leer el libro. Usa un archivo .xlsx válido." });
        }
        if (parsed.Errors.Count > 0) return UnprocessableEntity(new Application.Contracts.AssignmentImportSummary(0, parsed.Errors.Count, parsed.Errors));
        if (parsed.Rows.Count == 0) return BadRequest(new { error = "La hoja no contiene filas de datos." });

        var members = globalAdmin
            ? await authentication.GetUsersForEmpresaAsync(empresaId!.Value, cancellationToken)
            : await authentication.GetUsersAsync(cancellationToken);
        var byUsername = members.GroupBy(member => member.Username.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var errors = new List<Application.Contracts.ImportRowError>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var updated = 0;
        foreach (var row in parsed.Rows)
        {
            var username = row.Username.Trim();
            var firstName = UserNames.Clean(row.FirstName);
            var lastName = UserNames.Clean(row.LastName);
            string? error = null;
            if (row.HasFormula) error = "No se admiten fórmulas; pega los valores antes de cargar el archivo.";
            else if (username.Length == 0) error = "El usuario es obligatorio.";
            else if (firstName is null && lastName is null) error = "Escribe al menos NOMBRES o APELLIDOS.";
            else if ((firstName?.Length ?? 0) > UserNames.MaxLength || (lastName?.Length ?? 0) > UserNames.MaxLength)
                error = $"NOMBRES y APELLIDOS admiten hasta {UserNames.MaxLength} caracteres.";
            else if (!seen.Add(username)) error = "El usuario está repetido en el archivo.";
            else if (!byUsername.TryGetValue(username, out var target)) error = "Ese usuario no existe en la empresa.";
            else if (target.IsSuperAdmin) error = "No se puede editar al administrador global.";
            if (error is not null) { errors.Add(new(row.RowNumber, username, error)); continue; }

            await authentication.SaveUserNamesAsync(byUsername[username].Id, firstName, lastName, cancellationToken);
            updated++;
        }
        return Ok(new Application.Contracts.AssignmentImportSummary(updated, errors.Count, errors));
    }

    [HttpPut("users/{id:int}")]
    public async Task<IActionResult> UpdateUser(int id, UserUpdateRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Username)) return BadRequest(new { error = "El usuario es obligatorio." });
        var role = NormalizeRole(request.Role);
        if (role is null) return BadRequest(new { error = "El rol debe ser Líder operativo o Digitalizador." });
        if (request.Password is { Length: > 0 } password && password.Length < 12)
            return BadRequest(new { error = "La nueva contraseña debe tener al menos 12 caracteres." });
        IReadOnlyList<AppUser> existingUsers;
        var globalAdmin = User.FindFirstValue("global_admin") == "true";
        if (globalAdmin)
        {
            if (request.EmpresaId is null or <= 0) return BadRequest(new { error = "Selecciona la empresa del usuario." });
            existingUsers = await authentication.GetUsersForEmpresaAsync(request.EmpresaId.Value, cancellationToken);
        }
        else
        {
            if (request.EmpresaId is not null) return Forbid();
            existingUsers = await authentication.GetUsersAsync(cancellationToken);
        }
        var user = existingUsers.FirstOrDefault(item => item.Id == id);
        if (user is null) return NotFound();
        var duplicateName = await authentication.FindUserByUsernameAsync(request.Username, cancellationToken);
        if (duplicateName is not null && duplicateName.Id != id)
            return Conflict(new { error = "Ese nombre de usuario ya existe." });
        if (id == CurrentActor.UserId && (!request.IsActive || role != "admin"))
            return Conflict(new { error = "No puedes desactivar ni quitar el rol administrador de tu propia cuenta." });
        user.Username = request.Username.Trim();
        user.Role = role;
        user.IsAdmin = role == "admin";
        user.IsActive = request.IsActive;
        user.FirstName = UserNames.Clean(request.FirstName);
        user.LastName = UserNames.Clean(request.LastName);
        if (globalAdmin)
            await authentication.SaveUserForEmpresaAsync(user, request.EmpresaId!.Value, request.Password, cancellationToken);
        else
            await authentication.SaveUserAsync(user, request.Password, cancellationToken);
        return Ok(ToSafeUser(user));
    }

    [HttpGet("leader-mappings")]
    public async Task<IActionResult> GetLeaderMappings(CancellationToken cancellationToken) =>
        FromResult(await production.GetLeaderMappingsAsync(CurrentActor, cancellationToken));

    [HttpPut("leader-mappings")]
    public async Task<IActionResult> SaveLeaderMapping(LeaderMappingRequest request, CancellationToken cancellationToken) =>
        FromResult(await production.SaveLeaderMappingAsync(request.Leader, request.UserId, CurrentActor, cancellationToken));

    [HttpDelete("leader-mappings")]
    public async Task<IActionResult> DeleteLeaderMapping([FromQuery] string leader, CancellationToken cancellationToken) =>
        FromResult(await production.DeleteLeaderMappingAsync(leader, CurrentActor, cancellationToken));

    [HttpPost("leader-mappings/preview")]
    public async Task<IActionResult> PreviewLeaderMapping(LeaderMappingRequest request, CancellationToken cancellationToken) =>
        FromResult(await production.PreviewLeaderMappingAsync(request.Leader, request.UserId, CurrentActor, cancellationToken));

    [HttpGet("assignments")]
    public async Task<IActionResult> GetAssignments([FromQuery] string? query, [FromQuery] string assignmentState = "unassigned",
        [FromQuery] int? assignedUserId = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 50,
        [FromQuery] long? idFrom = null, [FromQuery] long? idTo = null, [FromQuery] int? eligibleFor = null,
        CancellationToken cancellationToken = default) =>
        FromResult(await production.GetAssignmentsAsync(query, assignmentState, assignedUserId, page, pageSize, CurrentActor, cancellationToken,
            idFrom, idTo, eligibleFor));

    [HttpPut("production/assignments")]
    public async Task<IActionResult> AssignRecords(AssignRecordsRequest request, CancellationToken cancellationToken) =>
        FromResult(await production.AssignEntriesAsync(request.RecordKeys, request.UserId, CurrentActor, cancellationToken));

    [HttpPost("manager-users")]
    public async Task<IActionResult> AddManagerUser(ManagerLinkRequest request, CancellationToken cancellationToken) =>
        FromResult(await production.ManageManagerUserAsync(request.ManagerId, request.UserId, true, CurrentActor, cancellationToken), _ => NoContent());

    [HttpDelete("manager-users/{managerId:int}/{userId:int}")]
    public async Task<IActionResult> RemoveManagerUser(int managerId, int userId, CancellationToken cancellationToken) =>
        FromResult(await production.ManageManagerUserAsync(managerId, userId, false, CurrentActor, cancellationToken), _ => NoContent());

    [HttpGet("manager-users/{managerId:int}")]
    public async Task<IActionResult> GetManagerUsers(int managerId, CancellationToken cancellationToken) =>
        FromResult(await production.GetManagerUsersAsync(managerId, CurrentActor, cancellationToken));

    [HttpPut("production/records/{key:long}/assignment")]
    public async Task<IActionResult> AssignRecord(long key, AssignRecordRequest request, CancellationToken cancellationToken) =>
        FromResult(await production.AssignEntryAsync(key, request.UserId, CurrentActor, cancellationToken), _ => NoContent());

    private static AdminUserResponse ToSafeUser(AppUser user) => new(user.Id, user.Username,
        user.Role, user.Role.Equals("admin", StringComparison.OrdinalIgnoreCase), user.IsActive, user.IsSuperAdmin,
        DateTime.SpecifyKind(user.CreatedAt, DateTimeKind.Utc), DateTime.SpecifyKind(user.UpdatedAt, DateTimeKind.Utc),
        user.FirstName, user.LastName, user.DisplayName);

    private static string? NormalizeRole(string value) => value.Trim().ToLowerInvariant() switch
    {
        "admin" => "admin",
        "encargado" or "manager" or "coordinador de calidad" or "coordinator" => "admin",
        "user" or "operator" => "user",
        _ => null
    };

    private static string? NormalizeCreateRole(string value) => value.Trim().ToLowerInvariant() switch
    {
        "admin" or "encargado" or "manager" or "coordinador de calidad" or "coordinator" => "admin",
        "user" or "operator" => "user",
        _ => null
    };
}
