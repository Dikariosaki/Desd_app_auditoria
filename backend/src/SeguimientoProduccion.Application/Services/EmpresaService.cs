using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Contracts;
using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Application.Services;

public sealed class EmpresaService(IEmpresaRepository empresaRepository)
{
    public Task<IReadOnlyList<Empresa>> GetAllAsync(CancellationToken cancellationToken) =>
        empresaRepository.GetEmpresasAsync(cancellationToken);

    public async Task<Empresa> CreateAsync(Empresa empresa, CancellationToken cancellationToken)
    {
        NormalizeAndValidate(empresa);
        return await empresaRepository.CreateEmpresaAsync(empresa, cancellationToken);
    }

    public async Task<Empresa?> UpdateAsync(int id, Empresa empresa, CancellationToken cancellationToken)
    {
        NormalizeAndValidate(empresa);
        return await empresaRepository.UpdateEmpresaAsync(id, empresa, cancellationToken);
    }

    /// <summary>Settings of the active company, readable by its administrator (coordinator).</summary>
    public async Task<ServiceResult<CompanySettings>> GetSettingsAsync(Actor actor, CancellationToken cancellationToken)
    {
        if (!CanManageSettings(actor))
            return ServiceResult<CompanySettings>.Fail("Solo el administrador de la empresa activa puede consultar su configuración.", 403);
        var company = await empresaRepository.FindEmpresaAsync(actor.EmpresaId, cancellationToken);
        return company is null
            ? ServiceResult<CompanySettings>.Fail("La empresa activa no existe.", 404)
            : ServiceResult<CompanySettings>.Ok(new(company.MinDpi));
    }

    /// <summary>Updates only the minimum DPI of the active company. Null or 0 disables the DPI check.</summary>
    public async Task<ServiceResult<CompanySettings>> UpdateSettingsAsync(int? minDpi, Actor actor,
        CancellationToken cancellationToken)
    {
        if (!CanManageSettings(actor))
            return ServiceResult<CompanySettings>.Fail("Solo el administrador de la empresa activa puede cambiar su configuración.", 403);
        try { ValidateMinDpi(minDpi); }
        catch (ArgumentException exception) { return ServiceResult<CompanySettings>.Fail(exception.Message, 400); }
        var company = await empresaRepository.UpdateEmpresaMinDpiAsync(actor.EmpresaId, minDpi, cancellationToken);
        return company is null
            ? ServiceResult<CompanySettings>.Fail("La empresa activa no existe.", 404)
            : ServiceResult<CompanySettings>.Ok(new(company.MinDpi));
    }

    private static bool CanManageSettings(Actor actor) => actor.EmpresaId > 0 && actor.HasCompanyWideAccess;

    public static void ValidateMinDpi(int? minDpi)
    {
        if (minDpi is < 0) throw new ArgumentException("El DPI mínimo debe ser mayor o igual a 0 (0 o vacío lo desactiva).");
    }

    private static void NormalizeAndValidate(Empresa empresa)
    {
        empresa.Nombre = empresa.Nombre.Trim();
        if (empresa.Nombre.Length is 0 or > 250) throw new ArgumentException("El nombre debe tener entre 1 y 250 caracteres.");
        empresa.NombreProducto = string.IsNullOrWhiteSpace(empresa.NombreProducto) ? null : empresa.NombreProducto.Trim();
        empresa.Descripcion = string.IsNullOrWhiteSpace(empresa.Descripcion) ? null : empresa.Descripcion.Trim();
        if (empresa.NombreProducto?.Length > 250 || empresa.Descripcion?.Length > 1000 || empresa.NivelConfianza is < 0 or > 100)
            throw new ArgumentException("Los datos de la empresa no son válidos.");
        ValidateMinDpi(empresa.MinDpi);
    }
}
