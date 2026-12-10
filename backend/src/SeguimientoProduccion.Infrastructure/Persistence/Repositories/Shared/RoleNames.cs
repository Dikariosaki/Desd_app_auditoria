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
}
