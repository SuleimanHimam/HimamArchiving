using Archiving.Application.Features.Core;
using Archiving.Application.Features.Supply;
using Archiving.Domain.Supply;
using Archiving.Infrastructure.Services.Hr;
using QuestPDF.Fluent;

namespace Archiving.Infrastructure.Services.Supply;

/// <summary>A supply document on paper: what it is, what it moves, who approved it, and who signs it.</summary>
internal static class SupplyDocumentPdf
{
    /// <param name="signatories">Who signs, and the name to print under the signature when it is known.</param>
    public static byte[] Render(SupplyDocumentDto d, DocumentType type, OfficialHead head, IReadOnlyList<ApprovalStepDto> steps,
        IReadOnlyList<(string Role, string? Name)> signatories, PrintStamp stamp) => OfficialPdf.Render(c => c.Column(col =>
    {
        col.Spacing(9);
        col.Item().Element(x => OfficialPdf.Header(x, head));
        col.Item().AlignCenter().Text($"محضر {SupplyCommon.TypeName(type)}").Bold().FontSize(16);
        if (d.Status != nameof(DocumentStatus.Executed))
            col.Item().Border(1).Padding(3).AlignCenter().Text($"هذا المحضر غير منفَّذ ({SupplyCommon.StatusName(d.Status)})").Bold();

        var facts = new List<(string Label, string? Value)>
        {
            ("الرقم", d.Number is { } n ? OfficialPdf.Ltr(n) : null), ("التاريخ", OfficialPdf.Day(d.DocDate)), ("البيان", d.Title),
            (type is DocumentType.RCV or DocumentType.RET ? "إلى المستودع" : "المستودع", d.WarehouseName), ("المستودع المستلم", d.TargetWarehouseName),
            ("المستلم", d.RecipientName), ("المورد", d.Supplier), ("رقم الفاتورة", d.InvoiceNumber), ("المنظّم", d.CreatedByName),
            ("سبب الإتلاف", d.DisposalReason), ("لجنة الإتلاف", d.DisposalCommittee),
            ("تاريخ التنفيذ", d.ExecutedAt is { } at ? OfficialPdf.Day(DateOnly.FromDateTime(HrCommon.ToLocal(at))) : null),
        };
        // The number keeps its line even on a draft that has none yet.
        foreach (var pair in facts.Where((f, i) => i == 0 || !string.IsNullOrWhiteSpace(f.Value)).Chunk(2))
            col.Item().Row(r =>
            {
                r.Spacing(24);
                foreach (var f in pair) r.RelativeItem().Element(x => OfficialPdf.Field(x, f.Label, f.Value));
                if (pair.Length == 1) r.RelativeItem();
            });
        if (!string.IsNullOrWhiteSpace(d.Notes)) col.Item().Element(x => OfficialPdf.Field(x, "ملاحظات", d.Notes));

        col.Item().PaddingTop(4).Element(x => Lines(x, d));

        var decided = steps.Where(s => s.Action is "Approved" or "Rejected").ToList();
        if (decided.Count > 0)
        {
            col.Item().PaddingTop(4).Text("مسار الاعتماد").Bold();
            col.Item().Element(x => OfficialPdf.Table(x, [("المرحلة", 3), ("المعتمد", 3), ("القرار", 1.5f), ("التاريخ", 1.5f)],
                decided.Select(s => (IReadOnlyList<string>)[s.StageName, s.ActorName ?? "—", s.Action == "Approved" ? "موافقة" : "رفض",
                    OfficialPdf.Day(DateOnly.FromDateTime(HrCommon.ToLocal(s.At)))]).ToList()));
        }

        if (signatories.Count > 0)
            // Kept together: a signature alone on the next page signs nothing.
            col.Item().PaddingTop(14).ShowEntire().Column(all =>
            {
                all.Spacing(18);
                foreach (var row in signatories.Chunk(3))
                    all.Item().Row(r =>
                    {
                        r.Spacing(24);
                        foreach (var s in row)
                            r.RelativeItem().Column(x =>
                            {
                                x.Spacing(6);
                                x.Item().Text(s.Role).SemiBold();
                                x.Item().Element(y => OfficialPdf.Field(y, "الاسم", s.Name));
                                x.Item().Element(y => OfficialPdf.Field(y, "التوقيع", null));
                            });
                        for (var i = row.Length; i < Math.Clamp(signatories.Count, 2, 3); i++) r.RelativeItem();
                    });
            });
    }), f => OfficialPdf.PagedFooter(f, stamp));

    /// <summary>The rows, with only the columns some row has something in.</summary>
    private static void Lines(QuestPDF.Infrastructure.IContainer c, SupplyDocumentDto d)
    {
        var all = new (string Title, float Width, Func<DocumentLineDto, int, string?> Value)[]
        {
            ("#", .6f, (_, i) => $"{i + 1}"),
            ("الصنف", 3, (l, _) => l.ItemName),
            ("الكمية", 1.6f, (l, _) => $"{OfficialPdf.Number(l.Quantity)} {l.Unit}"),
            ("رقم الأصل", 1.8f, (l, _) => l.AssetNumber is { } a ? OfficialPdf.Ltr(a) : null),
            ("الرقم التسلسلي", 1.8f, (l, _) => l.SerialNumber is { } s ? OfficialPdf.Ltr(s) : null),
            ("الحالة", 1.4f, (l, _) => SupplyCommon.ConditionName(l.Condition)),
            ("القيمة (₪)", 1.6f, (l, _) => l.UnitValue is { } v ? OfficialPdf.Number(v) : null),
            ("من عهدة", 2.4f, (l, _) => l.FromName),
            ("ملاحظة", 2.2f, (l, _) => l.Note),
        };
        var shown = all.Where(col => d.Lines.Select((l, i) => col.Value(l, i)).Any(v => !string.IsNullOrEmpty(v))).ToList();
        OfficialPdf.Table(c, shown.Select(s => (s.Title, s.Width)).ToList(),
            d.Lines.Select((l, i) => (IReadOnlyList<string>)shown.Select(s => s.Value(l, i) ?? "—").ToList()).ToList());
    }
}
