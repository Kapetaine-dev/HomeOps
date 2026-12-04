namespace HomeOps.Data.Energy;

/// <summary>
/// Coût estimatif (spec §11.3, REQ-E08) : kWh × tarif unique actuellement renseigné, hors abonnement, jamais stocké ; un
/// changement de tarif recalcule donc toutes les périodes « au tarif actuel ». Sans tarif, aucun coût.
/// </summary>
public static class Tariff
{
    /// <summary>Tarif accepté : 0 à 10 €/kWh, 4 décimales au plus.</summary>
    public static bool IsValid(decimal eurPerKwh) => eurPerKwh is >= 0 and <= 10 && decimal.Round(eurPerKwh, 4) == eurPerKwh;

    public static decimal? Cost(decimal? kwh, decimal? eurPerKwh) => kwh * eurPerKwh;

    /// <summary>Arrondi à deux décimales, à l'affichage seulement.</summary>
    public static decimal Display(decimal cost) => Math.Round(cost, 2, MidpointRounding.AwayFromZero);
}
