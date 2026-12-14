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
        var mappings = await db.LeaderMappings(asTracking: false).ToListAsync(cancellationToken);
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
        // Una fila por caja (empresa, CAJA PROC recortada): se reutiliza la existente o se crea.
        var existingBoxes = await db.Boxes.ToListAsync(cancellationToken);
        var boxes = existingBoxes.ToDictionary(box => box.Code.Trim(), StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var code = entry.ProcessingBox.Trim();
            if (!boxes.TryGetValue(code, out var box))
            {
                box = new ProductionBox { Code = code, PysBox = entry.PysBox.Trim() };
                boxes[code] = box;
                db.Boxes.Add(box);
            }
            entry.Box = box;
            entry.ImportBatchId = batch.Id;
        }
        db.Entries.AddRange(entries);
        await db.SaveChangesAsync(cancellationToken);
        db.Events.AddRange(entries.Where(entry => entry.AssignedUserId is not null).Select(entry =>
            ProductionEvents.Assignment(entry, batch.ImportedByUserId, entry.AssignedUserId!.Value, batch.ImportedAt)));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        // Expedientes nuevos: se revisan todos los archivos sin vínculo (pudieron cargarse antes que el inventario).
        await WorkStateSync.RunAsync(db, cancellationToken, relink: true);
    }

    public async Task SaveNotesImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionNote> notes, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        db.Imports.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        var codes = notes.Select(note => note.ReferenceId).Distinct().ToArray();
        var recordIds = await db.Entries.AsNoTracking().Where(entry => codes.Contains(entry.Id))
            .ToDictionaryAsync(entry => entry.Id, entry => entry.RecordId, StringComparer.OrdinalIgnoreCase, cancellationToken);
        db.Events.AddRange(notes.Select(note => ProductionEvents.Note(note,
            recordIds.TryGetValue(note.ReferenceId, out var recordId) ? recordId : null)));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>El esquema nuevo no guarda a qué importación pertenece cada nota: se devuelven las del mismo autor y fecha de la importación.</summary>
    public async Task<IReadOnlyList<ProductionNote>> GetNotesForImportAsync(int importId, CancellationToken cancellationToken)
    {
        var batch = await db.Imports.AsNoTracking().SingleOrDefaultAsync(item => item.Id == importId, cancellationToken);
        if (batch is null) return [];
        var events = await db.Events.AsNoTracking().Where(item => item.TargetUserId == null && item.Action == null
            && item.UserId == batch.ImportedByUserId
            && item.At == batch.ImportedAt).OrderBy(item => item.Id).ToListAsync(cancellationToken);
        var recordIds = events.Where(item => item.RecordId != null).Select(item => item.RecordId!.Value).Distinct().ToArray();
        var codes = await db.Entries.AsNoTracking().Where(entry => recordIds.Contains(entry.RecordId))
            .ToDictionaryAsync(entry => entry.RecordId, entry => entry.Id, cancellationToken);
        return events.Select(item => ProductionEvents.ToNote(item, item.RecordId is long id && codes.TryGetValue(id, out var code) ? code : item.Code ?? "")).ToArray();
    }
}
