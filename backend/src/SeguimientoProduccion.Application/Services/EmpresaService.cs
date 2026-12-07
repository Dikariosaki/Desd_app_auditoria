using System.Text.RegularExpressions;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Application.Services;

public sealed partial class EmpresaService(IProductionRepository repository)
{
    public Task<IReadOnlyList<Empresa>> GetAllAsync(CancellationToken cancellationToken) =>
        repository.GetEmpresasAsync(cancellationToken);

    public async Task<ServiceResult<Empresa>> CreateAsync(string code, string name, CancellationToken cancellationToken)
    {
        code = code.Trim().ToUpperInvariant();
        name = name.Trim();
        if (!CompanyCodeRegex().IsMatch(code))
            return ServiceResult<Empresa>.Fail("El código debe tener hasta 80 caracteres y usar letras, números, guion o guion bajo.", 400);
        if (name.Length is 0 or > 250)
            return ServiceResult<Empresa>.Fail("El nombre debe tener entre 1 y 250 caracteres.", 400);
        if (await repository.EmpresaCodeExistsAsync(code, cancellationToken))
            return ServiceResult<Empresa>.Fail("Ya existe una empresa con ese código.", 409);
        return ServiceResult<Empresa>.Ok(await repository.CreateEmpresaAsync(new Empresa
        {
            Codigo = code,
            Nombre = name,
            IsActive = true
        }, cancellationToken));
    }

    [GeneratedRegex("^[A-Z0-9][A-Z0-9_-]{0,79}$", RegexOptions.CultureInvariant)]
    private static partial Regex CompanyCodeRegex();
}
