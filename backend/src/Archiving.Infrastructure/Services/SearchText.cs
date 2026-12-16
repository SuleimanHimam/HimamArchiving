using System.Text;
using Archiving.Application.Features.Documents;

namespace Archiving.Infrastructure.Services;

/// <summary>
/// What is stored to be searched, and what is asked for, brought to one shape: <see cref="ArabicText.Key"/> (أ إ آ = ا, ة = ه,
/// ى = ي, no diacritics, Latin digits, lower case), and 125,000 as 125000.
/// </summary>
internal static class SearchText
{
    public const int MinChars = 2, MaxWord = 64;
    private const int MaxWords = 50_000;
    private const int MaxTerms = 8;
    private const int SnippetBefore = 45, SnippetLength = 170;
    /// <summary>What Arabic writes joined to the beginning of a word.</summary>
    private static readonly string[] Prefixes = ["", "ال", "وال", "بال", "كال", "فال", "لل", "و", "ب", "ل", "ك", "ف"];

    public static string Of(string? value) => Fold(value, null);

    /// <summary>The words of a text, each once: what stands between blanks, without the marks around it. Codes stay whole: out-2026-00226, 44/ب.</summary>
    public static IReadOnlyList<string> Words(string text) => Of(text).Split(' ')
        .Select(w => w.Trim(Marks)).Where(w => w.Length > 0).Select(w => w.Length > MaxWord ? w[..MaxWord] : w).Distinct().Take(MaxWords).ToList();

    private static readonly char[] Marks = [.. ".,:;!?()[]{}<>\"'`«»“”‘’،؛؟…|•*_-–—/\\=+~"];

    /// <summary>The words asked for; all of them must be there, in any order. "Between quotes" is one phrase as it stands.</summary>
    public static IReadOnlyList<string> Terms(string? query)
    {
        var terms = new List<string>();
        var parts = (query ?? string.Empty).Replace('“', '"').Replace('”', '"').Replace('«', '"').Replace('»', '"').Split('"');
        for (var i = 0; i < parts.Length; i++)
        {
            var key = Of(parts[i]);
            // An opened quote that was not closed yet is only somebody still typing.
            if (i % 2 == 1 && i < parts.Length - 1) { terms.Add(key.Trim(Marks)); continue; }
            terms.AddRange(key.Split(' ').Select(w => Bare(w.Trim(Marks))));
        }
        return terms.Where(t => t.Length > 0).Distinct().Take(MaxTerms).ToList();
    }

    /// <summary>«المقاول» also finds «مقاول».</summary>
    private static string Bare(string word) => word.Length > 4 && word.StartsWith("ال", StringComparison.Ordinal) ? word[2..] : word;

    /// <summary>The words around the first of the terms found in the text, and where in them the terms are. Null when none is there.</summary>
    public static DocumentSnippet? Snippet(string text, IReadOnlyList<string> terms)
    {
        var at = new List<int>();
        var key = Fold(text, at);
        var places = terms.Select(t => (Term: t, At: Places(key, t))).Where(p => p.At.Count > 0).ToList();
        if (places.Count == 0) return null;
        var first = places.Min(p => p.At[0]);

        var from = Math.Max(0, at[first] - SnippetBefore);
        while (from > 0 && from < at[first] && !char.IsWhiteSpace(text[from - 1])) from++;   // not from the middle of a word
        while (from < at[first] && char.IsWhiteSpace(text[from])) from++;
        var to = Math.Min(text.Length, from + SnippetLength);
        while (to < text.Length && to > at[first] + 1 && !char.IsWhiteSpace(text[to])) to--;

        var marks = new List<(int Start, int End)>();
        foreach (var (t, all) in places)
            foreach (var i in all.Where(i => at[i] < to))
            {
                var end = at[i + t.Length - 1] + 1;
                while (end < to && ArabicText.Fold(text[end]) is null) end++;   // the diacritics of the last letter go with it
                marks.Add((at[i], Math.Min(end, to)));
            }
        return Cut(text, from, to, marks);
    }

    /// <summary>Where a term is: at the beginning of a word, or anywhere when it begins none. «أول» is not shown inside «مقاول».</summary>
    private static List<int> Places(string key, string term)
    {
        var all = new List<int>();
        for (var i = key.IndexOf(term, StringComparison.Ordinal); i >= 0; i = key.IndexOf(term, i + term.Length, StringComparison.Ordinal)) all.Add(i);
        var starts = all.Where(i => Prefixes.Any(p => i >= p.Length && string.CompareOrdinal(key, i - p.Length, p, 0, p.Length) == 0
            && (i == p.Length || !char.IsLetterOrDigit(key[i - p.Length - 1])))).ToList();
        return starts.Count > 0 ? starts : all;
    }

    private static DocumentSnippet Cut(string text, int from, int to, List<(int Start, int End)> marks)
    {
        var parts = new List<DocumentSnippetPart>();
        var cursor = from;
        void Add(int end, bool hit)
        {
            if (end <= cursor) return;
            parts.Add(new DocumentSnippetPart(string.Create(end - cursor, (text, cursor), static (s, x) =>
            {
                for (var i = 0; i < s.Length; i++) s[i] = char.IsWhiteSpace(x.text[x.cursor + i]) ? ' ' : x.text[x.cursor + i];
            }), hit));
            cursor = end;
        }
        foreach (var (start, end) in marks.Where(m => m.End > m.Start).OrderBy(m => m.Start)) { Add(start, false); Add(end, true); }
        Add(to, false);
        return new DocumentSnippet(parts, from > 0, to < text.Length);
    }

    /// <summary>With where each character of the key came from in the text, when asked.</summary>
    private static string Fold(string? value, List<int>? at)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var b = new StringBuilder(value.Length);
        var blank = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsWhiteSpace(c)) { blank = b.Length > 0; continue; }
            if (c is ',' or '٬' && i > 0 && i + 1 < value.Length && char.IsDigit(value[i - 1]) && char.IsDigit(value[i + 1])) continue;
            // The shapes a letter takes when printed, ligatures among them: ﻣ and ﻷ.
            var letters = c is >= 'ﭐ' and <= '﷿' or >= 'ﹰ' and <= 'ﻼ' ? c.ToString().Normalize(NormalizationForm.FormKC) : null;
            for (var j = 0; j < (letters?.Length ?? 1); j++)
            {
                if (ArabicText.Fold(letters?[j] ?? c) is not { } f || char.IsWhiteSpace(f)) continue;
                if (blank) { b.Append(' '); at?.Add(i); blank = false; }
                b.Append(f);
                at?.Add(i);
            }
        }
        return b.ToString();
    }
}
