using System.Globalization;
using System.Text;
using UglyToad.PdfPig.Content;

namespace Archiving.Infrastructure.Services;

/// <summary>
/// The text of a PDF page as it is read. A PDF keeps glyphs where they are drawn, so an Arabic line comes out of it left to
/// right, in presentation forms: «لوﺎﻘﻣﻟا» for «المقاول», which no search finds. The order is taken from the places of the
/// letters on the page, so it does not matter in which order the file holds them.
/// </summary>
internal static class PdfText
{
    public static string Read(Page page)
    {
        var text = new StringBuilder();
        foreach (var line in Lines(page.GetWords()))
        {
            var words = line.Select(w => (Text: Word(w), w.BoundingBox.Left))
                // A diacritic drawn on its own comes as a word of its own.
                .Where(w => w.Text.Any(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).OrderBy(w => w.Left).Select(w => w.Text).ToList();
            var rightToLeft = words.Count(HasArabic) * 2 >= words.Count(w => w.Any(char.IsLetter));
            // The full stop after a number or a Latin word at the end of an Arabic sentence is drawn before it.
            if (rightToLeft) words = words.Select(w => w.Length > 1 && w[0] is '.' or ':' or '،' or '؛' && !HasArabic(w) ? w[1..] + w[0] : w).ToList();
            text.AppendLine(string.Join(' ', Ordered(words, rightToLeft, HasArabic)));
        }
        return text.ToString();
    }

    private static IEnumerable<List<Word>> Lines(IEnumerable<Word> words)
    {
        var line = new List<Word>();
        double middle = 0, height = 0;
        foreach (var w in words.OrderByDescending(w => (w.BoundingBox.Bottom + w.BoundingBox.Top) / 2))
        {
            var at = (w.BoundingBox.Bottom + w.BoundingBox.Top) / 2;
            if (line.Count > 0 && middle - at > Math.Max(height, w.BoundingBox.Height) / 2)
            {
                yield return line;
                line = [];
            }
            if (line.Count == 0) (middle, height) = (at, w.BoundingBox.Height);
            line.Add(w);
        }
        if (line.Count > 0) yield return line;
    }

    /// <summary>The letters of a word; a ligature is one glyph of several letters and stays as it is.</summary>
    private static string Word(Word word)
    {
        var letters = word.Letters.OrderBy(l => l.GlyphRectangle.Left).Select(l => l.Value
            .Replace('\uFBFE', 'ي').Replace('\uFBFF', 'ي').Normalize(NormalizationForm.FormKC)).ToList();
        return string.Concat(Ordered(letters, letters.Exists(HasArabic), l => !l.Any(char.IsAsciiLetterOrDigit) && !l.Any(char.IsDigit) && !Joins(l))).Trim();

        // What holds a number or a code together: 125,000 and OUT-2026-00226 inside an Arabic word.
        static bool Joins(string l) => l is "," or "." or "-" or "/" or "٫" or "٬";
    }

    /// <summary>Pieces seen from left to right, in the order they are read. In a line that runs right to left, a run of what
    /// runs left to right (numbers, Latin words) keeps its own order; and the other way round.</summary>
    private static IEnumerable<string> Ordered(List<string> seen, bool rightToLeft, Func<string, bool> isRightToLeft)
    {
        var runs = new List<List<string>>();
        for (var i = 0; i < seen.Count; i++)
        {
            if (i == 0 || isRightToLeft(seen[i]) != isRightToLeft(seen[i - 1])) runs.Add([]);
            runs[^1].Add(seen[i]);
        }
        foreach (var run in runs) if (isRightToLeft(run[0])) run.Reverse();
        if (rightToLeft) runs.Reverse();
        return runs.SelectMany(r => r);
    }

    private static bool HasArabic(string s) => s.Any(c => c is >= '؀' and <= 'ۿ' and not (>= '٠' and <= '٩') || c is >= 'ﭐ' and <= '﷿' or >= 'ﹰ' and <= '﻾');
}
