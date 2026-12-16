using Archiving.Application.Common.Interfaces;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Archiving.Infrastructure.Services;

/// <summary>Extracts searchable text from stored attachments and records the result + status.</summary>
public sealed class TextIndexingService(
    AppDbContext db,
    IFileStorage storage,
    ITextExtractionService extractor,
    ILogger<TextIndexingService> log) : ITextIndexingService
{
    public async Task<int> SweepPendingAsync(int batch, CancellationToken ct = default)
    {
        var pending = await db.DocumentAttachments
            .Where(a => a.ExtractionStatus == TextExtractionStatus.Pending)
            .OrderBy(a => a.Id)
            .Take(batch)
            .ToListAsync(ct);

        var processed = 0;
        foreach (var a in pending)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!extractor.CanExtract(a.FileExtension))
                {
                    a.ExtractionStatus = TextExtractionStatus.Skipped;
                }
                else
                {
                    var bytes = await ReadAsync(a.StorageKey, ct);
                    if (bytes is null)
                    {
                        a.ExtractionStatus = TextExtractionStatus.Failed;
                    }
                    else
                    {
                        var r = await extractor.ExtractAsync(bytes, a.FileExtension, ct);
                        a.ExtractedText = string.IsNullOrWhiteSpace(r.Text) ? null : r.Text;
                        a.ExtractionSource = r.Source;
                        a.ExtractionStatus = TextExtractionStatus.Done;
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                log.LogError(ex, "Text extraction failed for attachment {Id}", a.Id);
                a.ExtractionStatus = TextExtractionStatus.Failed;
            }

            a.TextExtractedAt = DateTime.UtcNow;
            await IndexWordsAsync(a, ct);
            processed++;
            await db.SaveChangesAsync(ct); // persist per item so a later failure doesn't discard earlier work
        }
        return processed < batch ? processed + await CatchUpAsync(batch, ct) : processed;
    }

    /// <summary>The words of a file, and of its name, in place of those it had. Only this job adds words, on one server at a time.</summary>
    private async Task IndexWordsAsync(DocumentAttachment a, CancellationToken ct)
    {
        var words = a.ContentDestroyed ? [] : SearchText.Words($"{a.FileName}\n{a.ExtractedText}");
        db.DocumentWords.RemoveRange(await db.DocumentWords.Where(w => w.AttachmentId == a.Id).ToListAsync(ct));
        var known = new Dictionary<string, SearchWord>(StringComparer.Ordinal);
        foreach (var part in words.Chunk(1000))
            foreach (var w in await db.SearchWords.Where(w => part.Contains(w.Word)).ToListAsync(ct)) known[w.Word] = w;
        var added = words.Where(w => !known.ContainsKey(w)).Select(w => new SearchWord { Word = w }).ToList();
        db.SearchWords.AddRange(added);
        await db.SaveChangesAsync(ct);   // gives the new words their ids
        db.DocumentWords.AddRange(known.Values.Concat(added).Select(w => new DocumentWord { WordId = w.Id, DocumentId = a.DocumentId, AttachmentId = a.Id }));
        a.WordsIndexedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        foreach (var e in db.ChangeTracker.Entries().Where(e => e.Entity is SearchWord or DocumentWord).ToList()) e.State = EntityState.Detached;
    }

    /// <summary>What was stored before there was an index, without reading the files again. A document gets its
    /// <see cref="Document.SearchText"/> without counting as edited; anything newer gets it as it is saved.</summary>
    private async Task<int> CatchUpAsync(int batch, CancellationToken ct)
    {
        var docs = await db.Documents.IgnoreQueryFilters().AsNoTracking().Where(d => d.SearchText == null).OrderBy(d => d.Id).Take(500).ToListAsync(ct);
        foreach (var d in docs)
        {
            var text = AppDbContext.SearchTextOf(d);
            await db.Documents.IgnoreQueryFilters().Where(x => x.Id == d.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.SearchText, text), ct);
        }
        var files = await db.DocumentAttachments.IgnoreQueryFilters()
            .Where(a => a.WordsIndexedAt == null && a.ExtractionStatus != TextExtractionStatus.Pending).OrderBy(a => a.Id).Take(batch * 5).ToListAsync(ct);
        foreach (var a in files) await IndexWordsAsync(a, ct);
        return docs.Count + files.Count;
    }

    public async Task<int> ReindexAllAsync(CancellationToken ct = default) =>
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE DocumentAttachments SET ExtractionStatus = 0, ExtractedText = NULL, ExtractionSource = NULL, TextExtractedAt = NULL WHERE ContentDestroyed = 0", ct);

    private async Task<byte[]?> ReadAsync(string key, CancellationToken ct)
    {
        await using var s = await storage.OpenAsync(key, ct);
        if (s is null) return null;
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms, ct);
        return ms.ToArray();
    }
}
