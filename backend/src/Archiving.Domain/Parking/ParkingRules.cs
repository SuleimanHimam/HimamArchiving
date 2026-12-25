using System.Globalization;
using System.Text;

namespace Archiving.Domain.Parking;

// Pure parking rules: no database, so every one is unit-tested directly.

public static class ParkingRules
{
    /// <summary>How long whoever took the car in may correct it, as in the old system. After it, the supervisor does, with a reason.</summary>
    public static readonly TimeSpan EditGrace = TimeSpan.FromMinutes(30);

    public const int MaxPhotos = 10, MaxPhotoBytes = 10_000_000, MaxCapacity = 100_000, MaxOdometer = 9_999_999;

    public static bool IsEditable(ParkingStatus status, DateTime receivedAt, DateTime now) =>
        status == ParkingStatus.Parked && now < receivedAt + EditGrace;

    /// <summary>The number in one spelling, or null when it cannot be one: an ID is eight or nine digits, a passport Latin letters and digits.</summary>
    public static string? DocumentNumber(DriverDocument kind, string? typed)
    {
        var text = new StringBuilder();
        foreach (var c in typed ?? string.Empty)
            if (char.IsDigit(c)) text.Append((char)('0' + CharUnicodeInfo.GetDecimalDigitValue(c)));
            else if (char.IsAsciiLetter(c) && kind == DriverDocument.Passport) text.Append(char.ToUpperInvariant(c));
            else if (c is not (' ' or '-')) return null;
        var number = text.ToString();
        return kind == DriverDocument.NationalId
            ? number.Length is 8 or 9 ? number : null
            : number.Length is >= 5 and <= 20 && number.Any(char.IsDigit) ? number : null;
    }

    /// <summary>رقم المفاتيح: the last four digits of the request's number, written on the key tag.</summary>
    public static string KeyTag(string number) => number.Length <= 4 ? number : number[^4..];
}
