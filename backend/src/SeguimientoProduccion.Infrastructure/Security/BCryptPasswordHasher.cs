using BCrypt.Net;
using SeguimientoProduccion.Application.Abstractions;
using BC = BCrypt.Net.BCrypt;

namespace SeguimientoProduccion.Infrastructure.Security;

public sealed class BCryptPasswordHasher : IPasswordHasher
{
    public string Hash(string password) => BC.HashPassword(password);

    public bool Verify(string password, string passwordHash)
    {
        if (passwordHash.Length != 60 ||
            !(passwordHash.StartsWith("$2a$", StringComparison.Ordinal) ||
              passwordHash.StartsWith("$2b$", StringComparison.Ordinal) ||
              passwordHash.StartsWith("$2y$", StringComparison.Ordinal)))
            return false;

        try { return BC.Verify(password, passwordHash); }
        catch (SaltParseException) { return false; }
    }
}
