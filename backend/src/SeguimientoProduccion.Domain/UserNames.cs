namespace SeguimientoProduccion.Domain;

public static class UserNames
{
    public const int MaxLength = 100;

    /// <summary>"Nombre Apellidos (cédula)"; si no hay nombre ni apellidos, solo la cédula.</summary>
    public static string Display(string username, string? firstName, string? lastName)
    {
        var name = string.Join(' ', new[] { firstName, lastName }.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()));
        return name.Length == 0 ? username : $"{name} ({username})";
    }

    /// <summary>Texto recortado, o null si queda vacío.</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
