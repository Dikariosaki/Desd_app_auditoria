namespace SeguimientoProduccion.Infrastructure.Persistence;

/// <summary>
/// Los vínculos automáticos (production_file_link) se crean solo por el nombre del archivo: el expediente
/// 00000001 de una caja recibe el 00000001.pdf de TODAS las cajas. Un archivo vinculado a un expediente solo
/// cuenta cuando su carpeta (result_file.carpeta, sin el prefijo «CAJA ») es la caja del expediente; los vínculos
/// manuales y los archivos sin carpeta se respetan.
/// </summary>
internal static class LinkedFileScope
{
    /// <summary>Condición SQL; <paramref name="boxCode"/> es la expresión con el código de la caja de proceso.</summary>
    internal static string Matches(string file, string link, string boxCode) => $"""
        ({link}.es_manual = 1 OR NULLIF(TRIM({file}.carpeta), N'') IS NULL
         OR (CASE WHEN UPPER(LEFT(LTRIM({file}.carpeta), 5)) = N'CAJA ' THEN TRIM(SUBSTRING(LTRIM({file}.carpeta), 6, 4000))
                  ELSE TRIM({file}.carpeta) END) COLLATE Latin1_General_100_CI_AS
            = TRIM({boxCode}) COLLATE Latin1_General_100_CI_AS)
        """;
}
