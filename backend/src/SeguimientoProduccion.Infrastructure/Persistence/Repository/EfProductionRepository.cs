using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed partial class EfProductionRepository(ProductionDbContext db) : IProductionRepository
{
    private static string NormalizeRole(string role) => role.Trim().ToLowerInvariant() switch
    {
        "encargado" or "manager" => "admin",
        "admin" => "admin",
        "operator" or "user" => "user",
        _ => role
    };

    private static bool IsAdministratorRole(string role) => NormalizeRole(role) == "admin";
}
