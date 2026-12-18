namespace SeguimientoProduccion.Domain;

public sealed class AppUser
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "user";
    public bool IsAdmin { get; set; }
    public bool IsSuperAdmin { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }

    /// <summary>"Nombre Apellidos (cédula)"; solo la cédula si la cuenta no tiene nombre.</summary>
    public string DisplayName => UserNames.Display(Username, FirstName, LastName);

    public bool HasAdministratorAccess => IsAdmin || Role.Equals("admin", StringComparison.OrdinalIgnoreCase)
        || Role.Equals("encargado", StringComparison.OrdinalIgnoreCase) || Role.Equals("manager", StringComparison.OrdinalIgnoreCase);
}
