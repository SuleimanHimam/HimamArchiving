using Archiving.Application.Common.Interfaces;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Archiving.Tests;

public class TextIndexingTests
{
    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private sealed class FakeStorage : IFileStorage
    {
        public Task<StoredFile> SaveAsync(string f, string n, Stream c, CancellationToken ct = default) =>
            Task.FromResult(new StoredFile("k", 0, "x"));
        public Task<Stream?> OpenAsync(string key, CancellationToken ct = default) =>
            Task.FromResult<Stream?>(new MemoryStream(new byte[] { 1, 2, 3 }));
        public Task DeleteAsync(string key, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string> CryptoShredAsync(string key, CancellationToken ct = default) => Task.FromResult("CryptoShred");
        public Task<string> SecureOverwriteAsync(string key, int passes = 3, CancellationToken ct = default) => Task.FromResult("SecureOverwrite");
    }

    private sealed class FakeExtractor : ITextExtractionService
    {
        public bool CanExtract(string ext) => ext.TrimStart('.').Equals("pdf", StringComparison.OrdinalIgnoreCase);
        public Task<TextExtractionResult> ExtractAsync(byte[] b, string ext, CancellationToken ct = default) =>
            Task.FromResult(new TextExtractionResult("hello world", "Embedded"));
    }

    private static TextIndexingService NewService(AppDbContext db) =>
        new(db, new FakeStorage(), new FakeExtractor(), NullLogger<TextIndexingService>.Instance);

    [Fact]
    public async Task Extractable_attachment_becomes_Done_with_text()
    {
        using var db = NewDb();
        db.DocumentAttachments.Add(new DocumentAttachment
        {
            Id = 1, DocumentId = 1, FileName = "a.pdf", FileExtension = "pdf", StorageKey = "k",
            ExtractionStatus = TextExtractionStatus.Pending,
        });
        await db.SaveChangesAsync();

        var processed = await NewService(db).SweepPendingAsync(10);

        var a = await db.DocumentAttachments.FindAsync(1L);
        Assert.Equal(1, processed);
        Assert.Equal(TextExtractionStatus.Done, a!.ExtractionStatus);
        Assert.Equal("hello world", a.ExtractedText);
        Assert.Equal("Embedded", a.ExtractionSource);
        Assert.NotNull(a.TextExtractedAt);
    }

    [Fact]
    public async Task Words_are_indexed_once_and_follow_the_file()
    {
        using var db = NewDb();
        DocumentAttachment File(long id, string name, string ext, TextExtractionStatus status, string? text = null) => new()
        { Id = id, DocumentId = id, FileName = name, FileExtension = ext, StorageKey = "k", ExtractionStatus = status, ExtractedText = text };
        db.DocumentAttachments.AddRange(File(1, "عقد.pdf", "pdf", TextExtractionStatus.Pending), File(2, "b.pdf", "pdf", TextExtractionStatus.Pending),
            File(3, "مسح ضوئي.jpg", "jpg", TextExtractionStatus.Done, "المُقاول: 562"));   // read before there was an index
        await db.SaveChangesAsync();
        while (await NewService(db).SweepPendingAsync(10) > 0) { }

        Assert.Equal(["562", "b.pdf", "hello", "world", "المقاول", "ضوئي.jpg", "عقد.pdf", "مسح"],
            (await db.SearchWords.Select(w => w.Word).ToListAsync()).Order(StringComparer.Ordinal));
        var hello = await db.SearchWords.SingleAsync(w => w.Word == "hello");
        Assert.Equal([1L, 2L], await db.DocumentWords.Where(w => w.WordId == hello.Id).OrderBy(w => w.DocumentId).Select(w => w.DocumentId).ToListAsync());

        // Read again: what it no longer holds is gone from the index.
        var first = await db.DocumentAttachments.SingleAsync(a => a.Id == 1);
        (first.FileName, first.ExtractionStatus) = ("ملحق.pdf", TextExtractionStatus.Pending);
        await db.SaveChangesAsync();
        await NewService(db).SweepPendingAsync(10);
        var mine = await db.DocumentWords.Where(w => w.AttachmentId == 1).Join(db.SearchWords, l => l.WordId, w => w.Id, (_, w) => w.Word).ToListAsync();
        Assert.Equal(["hello", "world", "ملحق.pdf"], mine.Order(StringComparer.Ordinal));
        Assert.Equal(0, await NewService(db).SweepPendingAsync(10));
    }

    [Fact]
    public async Task Non_extractable_attachment_is_Skipped()
    {
        using var db = NewDb();
        db.DocumentAttachments.Add(new DocumentAttachment
        {
            Id = 2, DocumentId = 1, FileName = "a.zip", FileExtension = "zip", StorageKey = "k",
            ExtractionStatus = TextExtractionStatus.Pending,
        });
        await db.SaveChangesAsync();

        await NewService(db).SweepPendingAsync(10);

        var a = await db.DocumentAttachments.FindAsync(2L);
        Assert.Equal(TextExtractionStatus.Skipped, a!.ExtractionStatus);
        Assert.Null(a.ExtractedText);
    }
}
