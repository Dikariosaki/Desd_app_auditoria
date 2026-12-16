using SeguimientoProduccion.Domain;

namespace SeguimientoProduccion.Application.Services;

/// <summary>Un expediente que ya existe en su caja (creado desde un PDF) se completa con el inventario sin pisar nada.</summary>
public static class InventoryFill
{
    /// <summary>Copia en <paramref name="target"/> los datos que tiene vacíos. Devuelve si cambió algo.</summary>
    public static bool Apply(ProductionEntry target, ProductionEntry source)
    {
        var changed = false;
        if (target.ReceptionDate is null && string.IsNullOrWhiteSpace(target.ReceptionDateRaw)
            && (source.ReceptionDate is not null || !string.IsNullOrWhiteSpace(source.ReceptionDateRaw)))
        {
            target.ReceptionDate = source.ReceptionDate;
            target.ReceptionDateRaw = source.ReceptionDateRaw;
            changed = true;
        }
        string Fill(string current, string incoming)
        {
            if (!string.IsNullOrWhiteSpace(current) || string.IsNullOrWhiteSpace(incoming)) return current;
            changed = true;
            return incoming;
        }
        target.SeriesOrSubseries = Fill(target.SeriesOrSubseries, source.SeriesOrSubseries);
        target.StorageUnit = Fill(target.StorageUnit, source.StorageUnit);
        target.Type = Fill(target.Type, source.Type);
        target.Number = Fill(target.Number, source.Number);
        target.Observations = Fill(target.Observations, source.Observations);
        target.Additional = Fill(target.Additional, source.Additional);
        target.LeaderName = Fill(target.LeaderName, source.LeaderName);
        return changed;
    }
}
