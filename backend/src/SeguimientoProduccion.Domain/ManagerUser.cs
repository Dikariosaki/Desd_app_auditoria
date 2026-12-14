namespace SeguimientoProduccion.Domain;

/// <summary>
/// Vínculo encargado → usuario (<c>dbo.encargado_users</c>, tabla de la API). No guarda empresa: en auditoría se
/// ven los vínculos de los usuarios que son miembros de la empresa activa.
/// </summary>
public sealed class ManagerUser
{
    public int ManagerId { get; set; }
    public int UserId { get; set; }
}
