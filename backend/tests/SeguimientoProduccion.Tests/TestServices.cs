using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Infrastructure.Persistence;

namespace SeguimientoProduccion.Tests;

internal static class TestServices
{
    public static ProductionService Production(ProductionDbContext db, TimeProvider clock) =>
        new(new UserRepository(db), new EmpresaRepository(db), new EntryRepository(db), new QualityRepository(db),
            new CoordinatorRepository(db), new InventoryRepository(db), new ImportRepository(db),
            new AssignmentRepository(db), clock);

    public static AuditResultsService Audit(ProductionDbContext db) =>
        new(new UserRepository(db), new EntryRepository(db), new InventoryRepository(db), new AuditRepository(db));

    public static AuthenticationService Authentication(ProductionDbContext db, Application.Abstractions.IPasswordHasher hasher) =>
        new(new UserRepository(db), new EmpresaRepository(db), hasher);
}
