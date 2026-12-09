namespace SeguimientoProduccion.Application.Abstractions;

public sealed class DuplicateInventoryIdException(Exception cause) : Exception("El ID ya existe en el inventario.", cause)
{
}
