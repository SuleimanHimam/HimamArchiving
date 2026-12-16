using System.Globalization;
using System.Text;

namespace Archiving.Infrastructure.Services;

internal static class ArabicText
{
    /// <summary>
    /// The text as names are compared (project standards §4.4): أ إ آ ← ا, ى ← ي, ة ← ه, no diacritics or tatweel, Latin digits,
    /// one space between words, lower case.
    /// </summary>
    public static string Key(string? value)
    {
        var b = new StringBuilder();
        var space = false;
        foreach (var c in value ?? string.Empty)
        {
            if (char.IsWhiteSpace(c) || c == '\u00A0') { space = b.Length > 0; continue; }
            if (Fold(c) is not { } f) continue;
            if (space) { b.Append(' '); space = false; }
            b.Append(f);
        }
        return b.ToString();
    }

    /// <summary>One character as it is compared; null for what is left out of it: diacritics, tatweel, marks that only steer print.</summary>
    public static char? Fold(char c) =>
        c == 'ـ' || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format ? null : c switch
        {
            'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
            'ى' or 'ی' => 'ي',   // the Persian one is what many PDFs print
            'ک' => 'ك',
            'ة' => 'ه',
            _ => char.ToLowerInvariant(Digit(c)),
        };

    /// <summary>Arabic-Indic and Persian digits as Latin ones; anything else as it is.</summary>
    public static string Digits(string value) => string.Concat(value.Select(Digit));

    private static char Digit(char c) => c switch
    {
        >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
        >= '۰' and <= '۹' => (char)('0' + (c - '۰')),
        _ => c,
    };
}
