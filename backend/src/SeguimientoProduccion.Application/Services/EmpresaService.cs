using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Application.Services;

public sealed class EmpresaService(IProductionRepository repository)
{
    public Task<IReadOnlyList<Empresa>> GetAllAsync(CancellationToken cancellationToken) =>
        repository.GetEmpresasAsync(cancellationToken);

    public async Task<Empresa> CreateAsync(Empresa empresa, CancellationToken cancellationToken)
    {
        NormalizeAndValidate(empresa);
        return await repository.CreateEmpresaAsync(empresa, cancellationToken);
    }

    public async Task<Empresa?> UpdateAsync(int id, Empresa empresa, CancellationToken cancellationToken)
    {
        NormalizeAndValidate(empresa);
        return await repository.UpdateEmpresaAsync(id, empresa, cancellationToken);
    }

    private static void NormalizeAndValidate(Empresa empresa)
    {
        empresa.Nombre = empresa.Nombre.Trim();
        if (empresa.Nombre.Length is 0 or > 250) throw new ArgumentException("El nombre debe tener entre 1 y 250 caracteres.");
        empresa.NombreProducto = string.IsNullOrWhiteSpace(empresa.NombreProducto) ? null : empresa.NombreProducto.Trim();
        empresa.Descripcion = string.IsNullOrWhiteSpace(empresa.Descripcion) ? null : empresa.Descripcion.Trim();
        if (empresa.NombreProducto?.Length > 250 || empresa.Descripcion?.Length > 1000 || empresa.NivelConfianza is < 0 or > 100 || empresa.MinDpi is < 0)
            throw new ArgumentException("Los datos de la empresa no son válidos.");
    }
}
