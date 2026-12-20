using System.Globalization;
using System.Text;
using Archiving.Domain.Finance;

namespace Archiving.Domain.Taxi;

// Pure permit rules: no database, so every one is unit-tested directly.

public static class Permits
{
    /// <summary>The old screen's grid stops at ten; a bus has no figure in any source, so its count is only kept within reason.</summary>
    public const int MaxTaxiPassengers = 10, MaxBusPassengers = 99;

    /// <summary>The passengers a vehicle of this kind is licensed by name to carry; null for a bus.</summary>
    public static int? Seats(FeeKind kind) => kind switch
    {
        FeeKind.TaxiSevenSeat => 7,
        FeeKind.TaxiFourSeatOutside or FeeKind.TaxiFourSeatInside => 4,
        _ => null,
    };

    /// <summary>A count the yard may enter. More than the seats is warned of on the screen, not refused.</summary>
    public static bool IsPassengerCountValid(FeeKind kind, int count) =>
        count >= 1 && count <= (kind == FeeKind.Bus ? MaxBusPassengers : MaxTaxiPassengers);

    /// <summary>What the gate counted: whatever is there, an empty vehicle included.</summary>
    public static bool IsGateCountValid(int count) => count is >= 0 and <= MaxBusPassengers;

    /// <summary>A plate without its dashes and blanks, in Latin digits and capitals: "٩-١٢٣٤ أ" and "9 1234أ" are one vehicle.</summary>
    public static string PlateKey(string? plate)
    {
        var key = new StringBuilder();
        foreach (var c in plate ?? string.Empty)
            if (char.IsDigit(c)) key.Append((char)('0' + CharUnicodeInfo.GetDecimalDigitValue(c)));
            else if (char.IsLetter(c)) key.Append(char.ToUpperInvariant(c));
        return key.ToString();
    }

    /// <summary>A mobile number's digits, with a leading + kept; null when it cannot be one.</summary>
    public static string? Mobile(string text)
    {
        var plus = text.TrimStart().StartsWith('+');
        var digits = new StringBuilder();
        foreach (var c in text)
            if (char.IsDigit(c)) digits.Append((char)('0' + CharUnicodeInfo.GetDecimalDigitValue(c)));
            else if (!" +-()".Contains(c)) return null;
        return digits.Length is >= 7 and <= 15 ? (plus ? "+" : "") + digits : null;
    }

    /// <summary>Paid on an earlier day and still not out. <paramref name="startOfToday"/> is in UTC.</summary>
    public static bool IsLate(PermitStatus status, DateTime issuedAt, DateTime startOfToday) =>
        status == PermitStatus.Issued && issuedAt < startOfToday;
}
