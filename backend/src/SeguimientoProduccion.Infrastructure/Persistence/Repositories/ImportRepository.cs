using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

public sealed class ImportRepository(ProductionDbContext db) : IImportRepository
{
    public async Task SaveInventoryImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionEntry> entries, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var mappings = await db.LeaderMappings.AsNoTracking().ToListAsync(cancellationToken);
        var activeQualityUsers = await (from membership in db.EmpresaUsuarios.AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.EmpresaId == db.CurrentEmpresaId && membership.IsActive && user.IsActive
                && !user.IsSuperAdmin && (membership.Role == "user" || membership.Role == "operator")
            select user.Id).ToHashSetAsync(cancellationToken);
        var leaders = mappings.Where(mapping => activeQualityUsers.Contains(mapping.UserId))
            .ToDictionary(mapping => mapping.LeaderKey.Trim().ToUpperInvariant(), mapping => mapping.UserId,
                StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!leaders.TryGetValue(entry.LeaderName.Trim().ToUpperInvariant(), out var leaderUserId)) continue;
            entry.AssignedUserId = leaderUserId;
            entry.AssignedAt = batch.ImportedAt;
        }
        db.Imports.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var entry in entries) entry.ImportBatchId = batch.Id;
        db.Entries.AddRange(entries);
        await db.SaveChangesAsync(cancellationToken);
        db.AssignmentChanges.AddRange(entries.Where(entry => entry.AssignedUserId is not null).Select(entry =>
            new ProductionAssignmentChange
            {
                EmpresaId = entry.EmpresaId, ProductionRecordId = entry.Id,
                ChangedByUserId = batch.ImportedByUserId, NewAssignedUserId = entry.AssignedUserId!.Value,
                ChangedAtUtc = batch.ImportedAt
            }));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task SaveNotesImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionNote> notes, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        db.Imports.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var note in notes) note.ImportBatchId = batch.Id;
        db.Notes.AddRange(notes);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProductionNote>> GetNotesForImportAsync(int importId, CancellationToken cancellationToken) =>
        await db.Notes.AsNoTracking().Where(note => note.ImportBatchId == importId).OrderBy(note => note.Id).ToListAsync(cancellationToken);
}
