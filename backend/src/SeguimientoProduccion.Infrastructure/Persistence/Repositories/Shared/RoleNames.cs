using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

internal static class RoleNames
{
    internal static string Normalize(string role) => role.Trim().ToLowerInvariant() switch
    {
        "encargado" or "manager" => "admin",
        "admin" => "admin",
        "operator" or "user" => "user",
        _ => role
    };

    internal static bool IsAdministrator(string role) => Normalize(role) == "admin";

    /// <summary>
    /// Rol que se guarda en dbo.user y dbo.empresa_usuario. La API Go trata "admin" como administrador
    /// total, así que el coordinador de calidad se guarda como "encargado" (en la API solo ve a sus usuarios).
    /// Un "admin" que ya existe en la base se conserva para no degradar administradores reales de la API.
    /// </summary>
    internal static string ToStorage(string role, string? currentStored = null)
    {
        if (!IsAdministrator(role)) return Normalize(role);
        return currentStored?.Trim().Equals("admin", StringComparison.OrdinalIgnoreCase) == true ? "admin" : "encargado";
    }
}
