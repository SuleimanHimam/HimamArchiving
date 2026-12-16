using System.IO.Compression;
using System.Text;
using Archiving.Infrastructure.Services;
using Xunit;

namespace Archiving.Tests;

/// <summary>What the words of a file become, and how they are asked for.</summary>
public sealed class DocumentSearchTests
{
    private static string Shown(string text, string query)
    {
        var s = SearchText.Snippet(text, SearchText.Terms(query));
        return s is null ? "" : string.Concat(s.Parts.Select(p => p.Hit ? $"[{p.Text}]" : p.Text));
    }

    [Theory]
    [InlineData("أحمد مُقاوِل إنشاءات", "احمد مقاول انشاءات")]
    [InlineData("المؤسّسة العامّة", "المؤسسه العامه")]
    [InlineData("مبلغ ١٢٥٬٠٠٠ شيكل و 1,250.50", "مبلغ 125000 شيكل و 1250.50")]
    [InlineData("ﻋﻘﺪ ﻻ ﻳﻔﺴﺦ", "عقد لا يفسخ")]                  // as a PDF prints it
    [InlineData("  سطر\r\n\r\nثانٍ ", "سطر ثان")]
    public void Text_is_stored_as_it_is_compared(string text, string key) => Assert.Equal(key, SearchText.Of(text));

    [Fact]
    public void Words_are_asked_for_one_by_one_and_a_phrase_between_quotes()
    {
        Assert.Equal(["مقاول", "562098741"], SearchText.Terms("المقاول  562098741"));
        Assert.Equal(["الماده 17", "عقد"], SearchText.Terms("\"المادة 17\" عقد"));
        Assert.Equal(["الماده 17"], SearchText.Terms("«المادة 17»"));
        Assert.Equal(["ماده", "17"], SearchText.Terms("\"المادة 17"));    // the quote is still open
        Assert.Equal(["125000"], SearchText.Terms("125,000"));
        Assert.Empty(SearchText.Terms("  \"\" "));
    }

    [Fact]
    public void The_index_holds_each_word_once_without_its_marks_and_codes_whole() =>
        Assert.Equal(["الكتاب", "out-2026-00226", "البند", "44/ب", "1250.50"], SearchText.Words("(الكتاب): OUT-2026-00226، البند 44/ب؛ «البند» – 1,250.50."));

    [Fact]
    public void A_snippet_marks_the_words_as_they_are_written()
    {
        Assert.Equal("رقم [المُقاوِل]: [562098741] في أريحا".Replace("[المُقاوِل]", "ال[مُقاوِل]"), Shown("رقم المُقاوِل: 562098741 في أريحا", "المقاول 562098741"));
        Assert.Equal("قيمة [125,000] شيكل", Shown("قيمة\n125,000   شيكل".Replace("   ", " "), "125000"));
        Assert.Equal("", Shown("لا شيء هنا", "مقاول"));
        Assert.Equal("المقاول [الأول] وال[أول]ى", Shown("المقاول الأول والأولى", "اول").Replace("ال[أول] ", "[الأول] "));
        Assert.Equal("م[قاول]", Shown("مقاول", "قاول"));   // no word begins with it

        var around = SearchText.Snippet(string.Join(' ', Enumerable.Repeat("كلمة", 200)) + " العقد " + string.Join(' ', Enumerable.Repeat("كلمة", 200)), ["عقد"])!;
        Assert.True(around is { CutBefore: true, CutAfter: true });
        Assert.StartsWith("كلمة", around.Parts[0].Text);
        Assert.EndsWith("كلمة", around.Parts[^1].Text);
        Assert.InRange(around.Parts.Sum(p => p.Text.Length), 60, 200);
    }

    [Fact]
    public void The_words_of_a_word_document_are_read_with_its_header_and_tables()
    {
        const string w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        static string P(params string[] runs) => $"<w:p>{string.Concat(runs.Select(r => $"<w:r><w:t>{r}</w:t></w:r>"))}</w:p>";
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            void Part(string path, string body)
            {
                using var s = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                s.Write($"<w:document xmlns:w=\"{w}\">{body}</w:document>");
            }
            Part("word/header1.xml", P("كتاب رسمي"));
            Part("word/document.xml", P("رقم المقا", "ول 5620") + $"<w:tbl><w:tr><w:tc>{P("البند")}</w:tc><w:tc>{P("350")}</w:tc></w:tr></w:tbl>");
            Part("word/styles.xml", P("ليس نصاً"));
        }
        Assert.Equal("رقم المقاول 5620\nالبند\n350\nكتاب رسمي", OfficeText.Docx(buffer.ToArray()));
        Assert.Null(OfficeText.Docx("ليس ملف Word"u8.ToArray()));
        Assert.Null(OfficeText.Xlsx("ليس ملف Excel"u8.ToArray()));
    }

    [Fact]
    public void The_cells_of_a_workbook_are_read()
    {
        var sheet = new ReportSheet("كشف المقاولين", [], [("الرقم", 1), ("الاسم", 2)], [["562098741", "مقاول تجريبي"], [12, "آخر"]]);
        var text = OfficeText.Xlsx(sheet.ToXlsx())!;
        Assert.Contains("562098741 | مقاول تجريبي", text);
        Assert.Contains("12 | آخر", text);
    }

    [Fact]
    public void An_arabic_pdf_is_read_in_the_order_it_is_read()
    {
        // Printed by a browser: Arabic with a shadda, numbers, a Latin code and a table.
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(Convert.FromBase64String(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "arabic.pdf.b64"))));
        var text = SearchText.Of(string.Concat(pdf.GetPages().Select(PdfText.Read)));
        foreach (var part in new[] { "عقد مقاوله انشاءات", "رقم المقاول: 562098741", "بموجب الماده 17 من القانون", "قيمه العقد 125000 شيكل", "ورقم الكتاب out-2026-00226", "البند الكميه" })
            Assert.Contains(part, text);
    }
}
