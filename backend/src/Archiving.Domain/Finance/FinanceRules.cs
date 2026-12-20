namespace Archiving.Domain.Finance;

// Pure cash rules: no database, so every one is unit-tested directly.

public static class Fees
{
    /// <summary>The system each fee belongs to: a parking shift cannot take a taxi fee, and the other way round.</summary>
    public static RevenueStream StreamOf(FeeKind kind) => kind switch
    {
        FeeKind.ParkingDay or FeeKind.ParkingViolationDay => RevenueStream.Parking,
        FeeKind.TaxiSevenSeat or FeeKind.TaxiFourSeatOutside or FeeKind.TaxiFourSeatInside or FeeKind.Bus
            or FeeKind.PassengerReception => RevenueStream.Taxi,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>The tickets a public vehicle leaves on.</summary>
    public static IReadOnlyList<FeeKind> Departures { get; } = [FeeKind.TaxiSevenSeat, FeeKind.TaxiFourSeatOutside, FeeKind.TaxiFourSeatInside, FeeKind.Bus];

    /// <summary>The fees of which one record pays only one: a vehicle leaves once, on the ticket of its own kind, so a permit
    /// charged as a bus is not charged again as a taxi. Any other fee stands alone.</summary>
    public static IReadOnlyList<FeeKind> AlternativesOf(FeeKind kind) => Departures.Contains(kind) ? Departures : [kind];

    /// <summary>The price in force on <paramref name="day"/>: the latest one that had started by then, or null.</summary>
    public static Tariff? InForce(IEnumerable<Tariff> tariffs, FeeKind kind, DateOnly day) =>
        tariffs.Where(t => t.Kind == kind && t.FromDate <= day).MaxBy(t => t.FromDate);
}

public static class Cash
{
    public const decimal MaxAmount = 10_000_000m;

    /// <summary>An amount somebody may enter: not negative, whole agorot, within reason.</summary>
    public static bool IsValid(decimal amount) => amount is >= 0 and <= MaxAmount && decimal.Round(amount, 2) == amount;

    /// <summary>What the movements add up to, by how they were paid. A voided receipt and its reversal cancel out.</summary>
    public static (decimal Cash, decimal Card) Totals(IEnumerable<(PaymentMethod Method, decimal Amount)> movements)
    {
        decimal cash = 0, card = 0;
        foreach (var (method, amount) in movements)
            if (method == PaymentMethod.Cash) cash += amount;
            else card += amount;
        return (cash, card);
    }

    /// <summary>True for anything that could be a card number: those are never stored, whatever field they are typed in.</summary>
    public static bool LooksLikeCardNumber(string value) => value.Count(char.IsDigit) >= 12;
}
