using Microsoft.EntityFrameworkCore;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Infrastructure.Persistence;

/// <summary>Traduce los eventos de <c>production_event</c> a las notas y asignaciones que usa la aplicación.</summary>
internal static class ProductionEvents
{
    public static ProductionEvent Assignment(ProductionEntry entry, int changedByUserId, int newUserId, DateTimeOffset at, string? observation = null) =>
        new() { EmpresaId = entry.EmpresaId, RecordId = entry.RecordId, At = at, UserId = changedByUserId, TargetUserId = newUserId, Text = observation };

    public static ProductionEvent Note(ProductionNote note, long? recordId) =>
        new()
        {
            EmpresaId = note.EmpresaId, RecordId = recordId, Code = recordId is null ? note.ReferenceId : null, At = note.CreatedAt,
            UserId = note.CreatedByUserId, Text = note.Text, IsMissing = note.Kind == "Missing"
        };

    /// <summary>
    /// Evento de caja, líder operativo o DPI (<see cref="ProductionEventActions"/>). Antes se escribía en activity_event,
    /// que es de la API. La empresa la pone SaveChanges.
    /// </summary>
    public static ProductionEvent ForAction(string action, int userId, DateTimeOffset at, long? recordId = null,
        int? boxId = null, int? resultFileId = null, int? targetUserId = null, string? text = null) =>
        new()
        {
            Action = action, UserId = userId, At = at, RecordId = recordId, BoxId = boxId, ResultFileId = resultFileId,
            TargetUserId = targetUserId, Text = text
        };

    public static ProductionNote ToNote(ProductionEvent item, string reference) =>
        new()
        {
            Id = item.Id, EmpresaId = item.EmpresaId, ReferenceId = reference, Kind = item.IsMissing ? "Missing" : "Observation",
            Text = item.Text ?? "", CreatedAt = item.At, CreatedByUserId = item.UserId
        };
}

internal static class ProductionDbContextExtensions
{
    /// <summary>Líderes de la empresa activa: <c>empresa_usuario.leader_key</c> (el nombre del líder es su propia llave).</summary>
    public static IQueryable<LeaderUserMapping> LeaderMappings(this ProductionDbContext db, bool asTracking = true) =>
        db.EmpresaUsuarios.AsNoTracking()
            .Where(item => item.EmpresaId == db.CurrentEmpresaId && item.LeaderKey != null && item.LeaderKey != "")
            .Select(item => new LeaderUserMapping { EmpresaId = item.EmpresaId, LeaderKey = item.LeaderKey!, LeaderName = item.LeaderKey!, UserId = item.UserId });
}
