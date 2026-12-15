using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Supply;
using Archiving.Domain.Supply;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Archiving.Infrastructure.Services.Supply;

/// <inheritdoc cref="IItemImportService"/>
/// <remarks>
/// Each row is checked against the catalogue first, then written through the service the screen uses, so the rules and the audit
/// trail are the same. A row goes in with the category it needs or not at all, and one bad row does not hold the rest.
/// </remarks>
public sealed class ItemImportService(AppDbContext db, ISupplyCatalogService catalog, IAuditWriter audit, ILogger<ItemImportService> logger) : IItemImportService
{
    private const int MaxIssues = 1000;

    /// <summary>The category of a row: one of the catalogue, or one the import is to add.</summary>
    private sealed class Target(string name, ItemKind kind, long? id)
    {
        public string Name { get; } = name;
        public ItemKind Kind { get; } = kind;
        public long? Id { get; set; } = id;
        public int Items { get; set; }
    }

    private sealed record Plan(ItemSheet.Row Row, long? ExistingId, Target Category, SaveItemRequest Item);

    public byte[] Template()
    {
        using var stream = typeof(ItemImportService).Assembly.GetManifestResourceStream("items.xlsx")
            ?? throw new InvalidOperationException("The item template is not in the build.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public async Task<Result<ItemImportResult>> ImportAsync(Stream file, ItemImportOptions options, CancellationToken ct = default)
    {
        ItemKind? fallback = null;
        if (!string.IsNullOrWhiteSpace(options.Kind))
        {
            if (!Enum.TryParse<ItemKind>(options.Kind, true, out var k) || !Enum.IsDefined(k)) return Result<ItemImportResult>.Fail("نوع المواد غير صالح");
            fallback = k;
        }
        var (sheet, error) = ItemSheet.Parse(file);
        if (sheet is null) return Result<ItemImportResult>.Fail(error!);

        var issues = new List<ItemImportIssue>();
        var (plans, unchanged) = await PlanAsync(sheet, options.Update, fallback, issues, ct);
        var fresh = plans.Select(p => p.Category).Where(c => c.Id is null).Distinct().ToList();
        int added = 0, updated = 0;
        foreach (var plan in plans)
        {
            if (!options.DryRun && await WriteAsync(plan, ct) is { } problem)
            {
                issues.Add(Issue(plan.Row, true, problem));
                continue;
            }
            plan.Category.Items++;
            if (plan.ExistingId is null) added++; else updated++;
        }

        var failed = sheet.Rows.Count - added - updated - unchanged;
        await audit.WriteAsync(options.DryRun ? "ImportChecked" : "Imported", "ItemImport", 0, "استيراد دليل الأصناف",
            newValues: $"rows={sheet.Rows.Count}, added={added}, updated={updated}, unchanged={unchanged}, failed={failed}", ct: ct);
        return Result<ItemImportResult>.Ok(new ItemImportResult(options.DryRun, sheet.Rows.Count, added, updated, unchanged, failed,
            issues.OrderByDescending(i => i.IsError).Take(MaxIssues).ToList(),
            fresh.Where(c => c.Items > 0).Select(c => new ItemImportCategory(c.Name, c.Kind.ToString(), c.Items)).ToList(), sheet.NotStored));
    }

    private static ItemImportIssue Issue(ItemSheet.Row row, bool isError, string message) => new(row.Sheet, row.Line, row.Code, isError, message);

    private async Task<(List<Plan> Plans, int Unchanged)> PlanAsync(ItemSheet sheet, bool update, ItemKind? fallback, List<ItemImportIssue> issues, CancellationToken ct)
    {
        var items = await db.Items.AsNoTracking().ToDictionaryAsync(i => i.Code, StringComparer.OrdinalIgnoreCase, ct);
        var inUse = (await db.StockMovements.Select(m => m.ItemId).Union(db.Assets.Select(a => a.ItemId)).ToListAsync(ct)).ToHashSet();
        var categories = await db.ItemCategories.AsNoTracking().ToListAsync(ct);
        var byId = categories.ToDictionary(c => c.Id, c => new Target(c.Name, c.Kind, c.Id));
        // Two sub-categories may share a name: the first one by code is meant.
        var targets = categories.Where(c => c.IsActive).OrderBy(c => c.Code)
            .GroupBy(c => (ArabicText.Key(c.Name), c.Kind)).ToDictionary(g => g.Key, g => byId[g.First().Id]);
        var codeOfName = items.Values.GroupBy(i => ArabicText.Key(i.Name)).ToDictionary(g => g.Key, g => g.First().Code);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var plans = new List<Plan>();
        var unchanged = 0;
        foreach (var row in sheet.Rows)
        {
            var errors = new List<string>(row.Problems);
            void Warn(string message) => issues.Add(Issue(row, false, message));
            var existing = items.GetValueOrDefault(row.Code);
            if (row.Code.Length > 0 && !seen.TryAdd(row.Code, row.Line)) errors.Add($"الرمز مكرر في الصف {seen[row.Code]}");

            Target? category = null;
            if (row.Category is { } name) category = row.KindUnknown ? null : Resolve(name, row.Kind ?? (existing is null ? null : byId[existing.CategoryId].Kind), errors, Warn);
            else if (existing is null) errors.Add("«التصنيف» مطلوب");
            else if (row.Kind is { } k && k != existing.Kind) errors.Add("لتغيير نوع المادة اكتب تصنيفها الجديد");
            else category = byId[existing.CategoryId];
            if (existing is null && row.Unit is null) errors.Add("«وحدة القياس» مطلوبة");

            SaveItemRequest? save = null;
            if (category is not null && errors.Count == 0)
            {
                var asset = category.Kind == ItemKind.FixedAsset;
                if (!asset && (row.Life ?? row.Warranty) is not null) Warn("العمر الإنتاجي ومدة الضمان للأصول الثابتة فقط، ولن يُحفظا");
                // An empty cell says nothing about an item already there.
                save = new SaveItemRequest(row.Code, CoreGuards.Clean(row.Name), category.Id ?? 0, CoreGuards.Clean(row.Unit ?? existing!.Unit),
                    row.Reorder ?? existing?.ReorderLevel, row.Min ?? existing?.MinLevel,
                    asset ? row.Life ?? existing?.UsefulLifeMonths : null, asset ? row.Warranty ?? existing?.WarrantyMonths : null,
                    existing?.IsActive ?? true, existing is null ? null : Hr.HrCommon.B64(existing.RowVersion));
                if (SupplyCatalogService.CheckItem(save) is { } problem) errors.Add(problem);
                if (existing is not null && existing.Kind != category.Kind && inUse.Contains(existing.Id)) errors.Add("لا يتغير نوع صنف له حركات");
            }
            if (errors.Count > 0 || save is null) { issues.AddRange(errors.Select(e => Issue(row, true, e))); continue; }

            if (existing is not null)
            {
                var changes = Changes(existing, save, category);
                if (changes.Count == 0) { unchanged++; continue; }
                if (!update)
                {
                    unchanged++;
                    Warn($"مسجّلة ببيانات أخرى ولن تتغيّر: {string.Join("، ", changes)}");
                    continue;
                }
            }
            var key = ArabicText.Key(save.Name);
            if (codeOfName.TryGetValue(key, out var other) && !string.Equals(other, row.Code, StringComparison.OrdinalIgnoreCase))
                Warn($"الاسم نفسه مسجّل بالرمز {other}. تأكد أنهما مادتان مختلفتان");
            else codeOfName.TryAdd(key, row.Code);
            plans.Add(new Plan(row, existing?.Id, category, save));
        }
        return (plans, unchanged);

        // The row's own type first; then the one chosen for the file; then the only type the category is registered with.
        Target? Resolve(string name, ItemKind? kind, List<string> errors, Action<string> warn)
        {
            var key = ArabicText.Key(name);
            kind ??= fallback;
            if (kind is null)
            {
                var same = targets.Where(t => t.Key.Item1 == key && t.Value.Id is not null).Select(t => t.Value).ToList();
                if (same.Count == 1) return same[0];
                errors.Add(same.Count == 0 ? $"«النوع» مطلوب، لأن التصنيف «{name}» جديد" : $"«النوع» مطلوب، لأن التصنيف «{name}» مسجّل بأكثر من نوع");
                return null;
            }
            if (targets.TryGetValue((key, kind.Value), out var known)) return known;
            if (categories.Any(c => !c.IsActive && c.Kind == kind && ArabicText.Key(c.Name) == key))
            {
                errors.Add($"التصنيف «{name}» موقوف. فعّله من شجرة الفئات أولاً");
                return null;
            }
            if (name.Length > 150) { errors.Add("اسم التصنيف أطول من 150 حرفاً"); return null; }
            if (targets.Any(t => t.Key.Item1 == key))
                warn($"التصنيف «{name}» مسجّل بنوع آخر، وسيُضاف تصنيف ثانٍ بالاسم نفسه. تأكد من النوع");
            return targets[(key, kind.Value)] = new Target(CoreGuards.Clean(name), kind.Value, null);
        }
    }

    private static List<string> Changes(Item was, SaveItemRequest now, Target category)
    {
        var changes = new List<string>();
        if (was.Name != now.Name) changes.Add("الاسم");
        if (category.Id != was.CategoryId) changes.Add("التصنيف");
        if (was.Unit != now.Unit) changes.Add("وحدة القياس");
        if (was.ReorderLevel != now.ReorderLevel) changes.Add("حد إعادة الطلب");
        if (was.MinLevel != now.MinLevel) changes.Add("الحد الأدنى");
        if (was.UsefulLifeMonths != now.UsefulLifeMonths) changes.Add("العمر الإنتاجي");
        if (was.WarrantyMonths != now.WarrantyMonths) changes.Add("مدة الضمان");
        return changes;
    }

    /// <summary>Writes a row. Null when it is in, otherwise why it is not.</summary>
    private async Task<string?> WriteAsync(Plan plan, CancellationToken ct)
    {
        try
        {
            var written = await db.InTransactionAsync(async () =>
            {
                var category = plan.Category.Id;
                if (category is null)
                {
                    var added = await catalog.SaveCategoryAsync(null, new SaveItemCategoryRequest(null, await FreeCodeAsync(ct), plan.Category.Name,
                        plan.Category.Kind.ToString(), true, null), ct);
                    if (!added.Succeeded) return Result<long>.Fail(added.Error!);
                    category = added.Value!.Id;
                }
                var saved = await catalog.SaveItemAsync(plan.ExistingId, plan.Item with { CategoryId = category.Value }, ct);
                return saved.Succeeded ? Result<long>.Ok(category.Value) : Result<long>.Fail(saved.Error!);
            }, r => r.Succeeded, ct);
            if (!written.Succeeded) return written.Error;
            plan.Category.Id = written.Value;
            return null;
        }
        catch (DbUpdateException e)
        {
            // Somebody entered the same code meanwhile. The file can be uploaded again.
            logger.LogWarning(e, "Item import: row {Row} of {Sheet} was not saved", plan.Row.Line, plan.Row.Sheet);
            return "تعذّر حفظ الصف. أعد فحص الملف وحاول مجدداً";
        }
        finally { db.ChangeTracker.Clear(); }   // rows do not need each other, and hundreds of them would slow every save
    }

    /// <summary>The file names a category and has no code for it: the next free CAT-nnn, to be changed from the screen if wanted.</summary>
    private async Task<string> FreeCodeAsync(CancellationToken ct)
    {
        var taken = (await db.ItemCategories.Where(c => c.Code.StartsWith("CAT-")).Select(c => c.Code).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Enumerable.Range(1, int.MaxValue).Select(n => $"CAT-{n:000}").First(c => !taken.Contains(c));
    }
}
