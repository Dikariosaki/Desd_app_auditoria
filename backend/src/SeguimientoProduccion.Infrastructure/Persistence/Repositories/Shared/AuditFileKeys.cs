using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

internal static class AuditFileKeys
{
    internal const string Sql = """
            CROSS APPLY (VALUES (TRIM(REPLACE(f.filename, N'\', N'/')))) AS path(Value)
            CROSS APPLY (VALUES (RIGHT(path.Value, CHARINDEX(N'/', REVERSE(path.Value) + N'/') - 1))) AS leaf(Value)
            CROSS APPLY (VALUES (CHARINDEX(N'.', REVERSE(leaf.Value)))) AS extension(Position)
            CROSS APPLY (VALUES (CASE WHEN extension.Position > 1 AND extension.Position < LEN(leaf.Value)
                THEN LEFT(leaf.Value, LEN(leaf.Value) - extension.Position) ELSE leaf.Value END)) AS baseName(Value)
            CROSS APPLY (VALUES (PATINDEX(N'%[_][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][_][0-9][0-9][0-9][0-9][0-9][0-9]%',
                COALESCE(baseName.Value, N'') COLLATE Latin1_General_100_BIN2))) AS suffix(Position)
            CROSS APPLY (VALUES (CASE WHEN suffix.Position > 0 THEN LEFT(baseName.Value, suffix.Position - 1)
                ELSE baseName.Value END)) AS fileKey(Value)
        """;

    /// <summary>C# twin of <see cref="AuditFileKeys.Sql"/>: file leaf name without extension nor _yyyyMMdd_HHmmss suffix.</summary>
    internal static string Compute(string? fileName)
    {
        var path = (fileName ?? "").Replace('\\', '/').Trim();
        var leaf = path[(path.LastIndexOf('/') + 1)..];
        var dot = leaf.LastIndexOf('.');
        var baseName = dot > 0 && dot < leaf.Length - 1 ? leaf[..dot] : leaf;
        var suffix = System.Text.RegularExpressions.Regex.Match(baseName, @"_[0-9]{8}_[0-9]{6}");
        return (suffix.Success ? baseName[..suffix.Index] : baseName).Trim();
    }
}
