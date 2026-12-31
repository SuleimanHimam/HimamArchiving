using System.Text.RegularExpressions;

namespace Archiving.Infrastructure.Security;

/// <summary>Enforces a minimum password strength: 8+ chars, upper, lower, digit and a symbol.</summary>
public static partial class PasswordPolicy
{
    public const int MinLength = 8;

    public static bool IsStrong(string? password, out string? error)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < MinLength)
        {
            error = $"كلمة المرور يجب ألا تقل عن {MinLength} أحرف";
            return false;
        }
        if (!UpperRegex().IsMatch(password)) { error = "كلمة المرور يجب أن تحتوي على حرف كبير (A-Z)"; return false; }
        if (!LowerRegex().IsMatch(password)) { error = "كلمة المرور يجب أن تحتوي على حرف صغير (a-z)"; return false; }
        if (!DigitRegex().IsMatch(password)) { error = "كلمة المرور يجب أن تحتوي على رقم (0-9)"; return false; }
        if (!SymbolRegex().IsMatch(password)) { error = "كلمة المرور يجب أن تحتوي على رمز خاص (!@#$...)"; return false; }

        error = null;
        return true;
    }

    // Letters and digits that cannot be misread on paper: no 0/O, 1/l/I.
    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", Lower = "abcdefghijkmnopqrstuvwxyz", Digits = "23456789", Symbols = "@#$%&*!?";

    /// <summary>A one-time password that meets <see cref="IsStrong"/>, from a cryptographic source, printed and handed over.</summary>
    public static string GenerateTemporary(int length = 12)
    {
        string[] sets = [Upper, Lower, Digits, Symbols];
        var all = string.Concat(sets);
        var chars = sets.Select(Pick).Concat(Enumerable.Range(0, length - sets.Length).Select(_ => Pick(all))).ToArray();
        System.Security.Cryptography.RandomNumberGenerator.Shuffle(chars.AsSpan());
        return new string(chars);
        static char Pick(string from) => from[System.Security.Cryptography.RandomNumberGenerator.GetInt32(from.Length)];
    }

    [GeneratedRegex("[A-Z]")] private static partial Regex UpperRegex();
    [GeneratedRegex("[a-z]")] private static partial Regex LowerRegex();
    [GeneratedRegex("[0-9]")] private static partial Regex DigitRegex();
    [GeneratedRegex(@"[^A-Za-z0-9]")] private static partial Regex SymbolRegex();
}
