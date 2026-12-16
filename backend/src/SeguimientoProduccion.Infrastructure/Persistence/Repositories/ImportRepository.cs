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
    public async Task SaveInventoryImportAsync(ProductionImport batch, IReadOnlyCollection<ProductionEntry> entries,
        IReadOnlyCollection<ProductionEntry> completions, CancellationToken cancellationToken)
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
        void AssignByLeader(ProductionEntry entry)
        {
            if (entry.AssignedUserId is not null
                || !leaders.TryGetValue(entry.LeaderName.Trim().ToUpperInvariant(), out var leaderUserId)) return;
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
            // Lo que ya se asignó a la caja (aunque no tuviera anexos) manda sobre el líder del inventario.
            if (entry.LeaderName.Trim().Length == 0) entry.LeaderName = box.LeaderName;
            if (box.CoordinatorUserId is not null)
            {
                entry.CoordinatorUserId = box.CoordinatorUserId;
                entry.CoordinatorAssignedAt = box.CoordinatorAssignedAt;
            }
            if (box.AssignedUserId is not null)
            {
                entry.AssignedUserId = box.AssignedUserId;
                entry.AssignedAt = box.AssignedAt;
            }
            AssignByLeader(entry);
        }
        db.Entries.AddRange(entries);
        var assigned = entries.Where(entry => entry.AssignedUserId is not null).ToList();
        if (completions.Count > 0)
        {
            var incoming = completions.ToDictionary(entry => entry.RecordId);
            var keys = incoming.Keys.ToArray();
            foreach (var current in await db.Entries.Where(entry => keys.Contains(entry.RecordId)).ToListAsync(cancellationToken))
            {
                var hadLeader = current.LeaderName.Trim().Length > 0;
                var hadUser = current.AssignedUserId is not null;
                InventoryFill.Apply(current, incoming[current.RecordId]);
                if (hadLeader || hadUser) continue;
                AssignByLeader(current);
                if (current.AssignedUserId is not null) assigned.Add(current);
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        db.Events.AddRange(assigned.Select(entry =>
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
        // Cada nota ya trae su expediente (caja + ID) resuelto; sin expediente es un faltante por ID.
        db.Events.AddRange(notes.Select(note => ProductionEvents.Note(note, note.RecordKey)));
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
