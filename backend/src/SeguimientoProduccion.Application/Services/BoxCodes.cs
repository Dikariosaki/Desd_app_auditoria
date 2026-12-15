namespace SeguimientoProduccion.Application.Services;

public static class BoxCodes
{
    /// <summary>Misma caja PYS: igual sin distinguir mayúsculas o, si son números, igual sin ceros a la izquierda (3 = 000003).</summary>
    public static bool SamePys(string left, string right)
    {
        left = left.Trim();
        right = right.Trim();
        if (left.Equals(right, StringComparison.OrdinalIgnoreCase)) return true;
        return left.Length > 0 && right.Length > 0 && left.All(char.IsAsciiDigit) && right.All(char.IsAsciiDigit)
            && left.TrimStart('0') == right.TrimStart('0');
    }
}
