using System.Globalization;
using System.Text.Json;
using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;

namespace Alabed.Application.Services;

public enum PostedEditRefusalCode
{
    NotFound, NotPosted, IsVoided, HasReturns, HasInstallments, NoWarehouse, ReasonRequired, StaleRevision,
    WouldGoNegativeStock, CustomerChangeBlocked, PaidExceedsTotal, Invalid, UnsupportedStockChange
}

/// <summary>A refusal with a stable code and a ready Arabic message. Subclass of DomainException so older callers keep working.</summary>
public sealed class PostedEditRefusal(PostedEditRefusalCode code, string message, string? productName = null, Quantity? available = null)
    : DomainException(message)
{
    public PostedEditRefusalCode Code { get; } = code;
    public string? ProductName { get; } = productName;
    public Quantity? AvailableQuantity { get; } = available;
}

public sealed record EditEligibility(bool Allowed, PostedEditRefusalCode? Code, string? Message);

public sealed record PostedEditRefusalInfo(PostedEditRefusalCode Code, string Message, string? ProductName = null, Quantity? AvailableQuantity = null);

/// <summary>Result of an edit attempt. Succeeded = revision written; otherwise nothing changed and Refusal says why.</summary>
public sealed record PostedEditOutcome(bool Succeeded, int? NewRevisionNo, Money? NewTotal,
    IReadOnlyList<PostingWarning> Warnings, PostedEditRefusalInfo? Refusal);

public sealed record InvoiceRevisionSummary(int RevisionNo, DateTime AtUtc, DateTime ShopLocalTime, string? Reason, Money TotalAfter);

/// <summary>Header field change. Field is a stable key; Label is Arabic; Old/New are display strings (money in pounds with 2 decimals, dates yyyy-MM-dd, time HH:mm); null = empty.</summary>
public sealed record InvoiceFieldChange(string Field, string Label, string? Old, string? New);

public enum InvoiceLineChangeStatus { Unchanged, Added, Removed, Changed }

public sealed record InvoiceLineChange(
    string LineKey, InvoiceLineChangeStatus Status, string ProductName,
    string? OldUnitName, string? NewUnitName,
    Quantity? OldQuantity, Quantity? NewQuantity,
    Money? OldUnitPrice, Money? NewUnitPrice,
    string? OldDiscount, string? NewDiscount,
    Money? OldLineTotal, Money? NewLineTotal);

/// <summary>Stock effect actually written by the edit. QuantityDelta is the change in stock on hand (negative = stock left).</summary>
public sealed record InvoiceStockEffectRow(Guid ProductId, string ProductName, Quantity QuantityDelta, Money? UnitCost);

public sealed record InvoiceRevisionDiff(
    int RevisionNo, DateTime AtUtc, DateTime ShopLocalTime, string? Reason,
    Money? TotalBefore, Money TotalAfter,
    IReadOnlyList<InvoiceFieldChange> HeaderChanges, IReadOnlyList<InvoiceLineChange> LineChanges,
    IReadOnlyList<InvoiceStockEffectRow> StockEffect);

internal sealed record SnapLine(Guid LineId, int LineNo, Guid ProductId, string ProductName, Guid UnitId, string UnitName,
    long QtyTh, long BaseQtyTh, long UnitPrice, int DiscKind, long DiscValue, long LineTotal, string? Description, Guid? BatchId);

internal sealed record InvoiceSnapshot(int V, string? Number, string Date, string? Time, Guid? PartyId, string? PartyName,
    Guid? PriceListId, Guid? WarehouseId, string? DueDate, string? Notes, int DiscKind, long DiscValue,
    long Subtotal, long DiscountAmount, long Total, long Paid, List<SnapLine> Lines,
    long OtherCharges = 0, string? SupplierInvoiceNumber = null, bool IsPurchase = false);

internal sealed record StockEffectEntry(Guid ProductId, Guid? BatchId, Guid LineId, long IssuedTh, long? CostPiastres);

internal static class InvoiceRevisionDiffer
{
    private static readonly JsonSerializerOptions Json = new();
    public static string Serialize<T>(T v) => JsonSerializer.Serialize(v, Json);
    public static InvoiceSnapshot ReadSnapshot(string json) => JsonSerializer.Deserialize<InvoiceSnapshot>(json, Json)!;

    private static string Pounds(long piastres) => (piastres / 100m).ToString("0.00", CultureInfo.InvariantCulture);
    private static string DiscountText(int kind, long raw) => kind switch
    {
        1 => (raw / 100m).ToString("0.##", CultureInfo.InvariantCulture) + "%",
        2 => Pounds(raw),
        _ => string.Empty
    };

    public static (IReadOnlyList<InvoiceFieldChange> Header, IReadOnlyList<InvoiceLineChange> Lines) Compute(InvoiceSnapshot? before, InvoiceSnapshot after)
    {
        var header = new List<InvoiceFieldChange>();
        void H(string field, string label, string? o, string? n)
        {
            if (!string.Equals(o ?? string.Empty, n ?? string.Empty, StringComparison.Ordinal))
                header.Add(new InvoiceFieldChange(field, label, string.IsNullOrEmpty(o) ? null : o, string.IsNullOrEmpty(n) ? null : n));
        }
        if (before is not null)
        {
            H("Date", "التاريخ", before.Date, after.Date);
            H("Time", "الوقت", before.Time, after.Time);
            H("Party", after.IsPurchase ? "المورد" : "العميل", before.PartyName, after.PartyName);
            H("PriceList", "قائمة الأسعار", before.PriceListId?.ToString(), after.PriceListId?.ToString());
            H("DueDate", "تاريخ الاستحقاق", before.DueDate, after.DueDate);
            H("Notes", "ملاحظات", before.Notes, after.Notes);
            H("InvoiceDiscount", "خصم الفاتورة", DiscountText(before.DiscKind, before.DiscValue), DiscountText(after.DiscKind, after.DiscValue));
            H("Subtotal", "الإجمالي قبل الخصم", Pounds(before.Subtotal), Pounds(after.Subtotal));
            H("DiscountAmount", "قيمة الخصم", Pounds(before.DiscountAmount), Pounds(after.DiscountAmount));
            H("SupplierInvoiceNumber", "رقم فاتورة المورد", before.SupplierInvoiceNumber, after.SupplierInvoiceNumber);
            H("OtherCharges", "مصاريف إضافية", before.OtherCharges == 0 && after.OtherCharges == 0 ? null : Pounds(before.OtherCharges), before.OtherCharges == 0 && after.OtherCharges == 0 ? null : Pounds(after.OtherCharges));
            H("Total", "الإجمالي", Pounds(before.Total), Pounds(after.Total));
        }

        var lines = new List<InvoiceLineChange>();
        var oldById = (before?.Lines ?? []).ToDictionary(l => l.LineId);
        foreach (var n in after.Lines.OrderBy(l => l.LineNo))
        {
            if (!oldById.TryGetValue(n.LineId, out var o))
            {
                lines.Add(new InvoiceLineChange(n.LineId.ToString(), InvoiceLineChangeStatus.Added, n.ProductName, null, n.UnitName,
                    null, Quantity.FromThousandths(n.QtyTh), null, Money.FromPiastres(n.UnitPrice),
                    null, DiscountText(n.DiscKind, n.DiscValue), null, Money.FromPiastres(n.LineTotal)));
                continue;
            }
            var same = o.QtyTh == n.QtyTh && o.UnitPrice == n.UnitPrice && o.DiscKind == n.DiscKind && o.DiscValue == n.DiscValue
                && o.LineTotal == n.LineTotal && o.UnitId == n.UnitId && o.BatchId == n.BatchId
                && string.Equals(o.Description, n.Description, StringComparison.Ordinal);
            lines.Add(new InvoiceLineChange(n.LineId.ToString(), same ? InvoiceLineChangeStatus.Unchanged : InvoiceLineChangeStatus.Changed, n.ProductName,
                o.UnitName, n.UnitName, Quantity.FromThousandths(o.QtyTh), Quantity.FromThousandths(n.QtyTh),
                Money.FromPiastres(o.UnitPrice), Money.FromPiastres(n.UnitPrice),
                DiscountText(o.DiscKind, o.DiscValue), DiscountText(n.DiscKind, n.DiscValue),
                Money.FromPiastres(o.LineTotal), Money.FromPiastres(n.LineTotal)));
        }
        var newIds = after.Lines.Select(l => l.LineId).ToHashSet();
        foreach (var o in (before?.Lines ?? []).Where(l => !newIds.Contains(l.LineId)).OrderBy(l => l.LineNo))
            lines.Add(new InvoiceLineChange(o.LineId.ToString(), InvoiceLineChangeStatus.Removed, o.ProductName, o.UnitName, null,
                Quantity.FromThousandths(o.QtyTh), null, Money.FromPiastres(o.UnitPrice), null,
                DiscountText(o.DiscKind, o.DiscValue), null, Money.FromPiastres(o.LineTotal), null));
        return (header, lines);
    }
}

public static class InvoiceRevisionLabel
{
    /// <summary>Null for revision 0 (never edited).</summary>
    public static string? For(int revisionNo) => revisionNo <= 0 ? null : $"معدّلة (تعديل رقم {revisionNo})";
}

/// <summary>Shared read side of revisions for sales and purchases: summaries (revision 0 first) and the backend-computed diff.</summary>
internal sealed class InvoiceRevisionQueries(IInvoiceRevisionRepository revisions, Alabed.Application.Abstractions.ISystemClock clock, Alabed.Application.Abstractions.ISettingsRepository settings)
{
    public async Task<IReadOnlyList<InvoiceRevisionSummary>> ListAsync(DocumentKind kind, Guid id, DateTime postedAtUtc, long currentGrandTotal, CancellationToken ct)
    {
        var list = await revisions.ListAsync(kind, id, ct);
        var zone = await new BusinessDateService(clock, settings).ZoneAsync(ct);
        var total0 = list.Count > 0 ? InvoiceRevisionDiffer.ReadSnapshot(list[0].BeforeJson).Total : currentGrandTotal;
        var result = new List<InvoiceRevisionSummary>
        {
            new(0, postedAtUtc, TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(postedAtUtc, DateTimeKind.Utc), zone), null, Money.FromPiastres(total0))
        };
        result.AddRange(list.Select(r => new InvoiceRevisionSummary(r.RevisionNo, r.AtUtc, r.ShopLocalTime, r.Reason, Money.FromPiastres(r.TotalAfterPiastres))));
        return result;
    }

    public async Task<InvoiceRevisionDiff> DiffAsync(DocumentKind kind, Guid id, int revisionNo, DateTime postedAtUtc, long currentGrandTotal,
        Func<Task<InvoiceSnapshot>> currentSnapshot, CancellationToken ct)
    {
        var summaries = await ListAsync(kind, id, postedAtUtc, currentGrandTotal, ct);
        var summary = summaries.FirstOrDefault(r => r.RevisionNo == revisionNo) ?? throw new DomainException("رقم التعديل مش موجود.");
        var list = await revisions.ListAsync(kind, id, ct);
        InvoiceSnapshot? before; InvoiceSnapshot after;
        var stock = new List<InvoiceStockEffectRow>();
        if (revisionNo == 0)
        {
            before = null;
            after = list.Count > 0 ? InvoiceRevisionDiffer.ReadSnapshot(list[0].BeforeJson) : await currentSnapshot();
        }
        else
        {
            var row = list.First(r => r.RevisionNo == revisionNo);
            before = InvoiceRevisionDiffer.ReadSnapshot(row.BeforeJson);
            after = InvoiceRevisionDiffer.ReadSnapshot(row.AfterJson);
            var names = before.Lines.Concat(after.Lines).GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.First().ProductName);
            var entries = System.Text.Json.JsonSerializer.Deserialize<List<StockEffectEntry>>(row.StockEffectJson) ?? [];
            stock.AddRange(entries.Select(e => new InvoiceStockEffectRow(e.ProductId, names.GetValueOrDefault(e.ProductId, string.Empty),
                Quantity.FromThousandths(e.IssuedTh == 0 ? 0 : -e.IssuedTh), e.CostPiastres is { } c ? Money.FromPiastres(c) : null)));
        }
        var (header, lines) = InvoiceRevisionDiffer.Compute(before, after);
        return new InvoiceRevisionDiff(revisionNo, summary.AtUtc, summary.ShopLocalTime, summary.Reason,
            before is null ? null : Money.FromPiastres(before.Total), Money.FromPiastres(after.Total), header, lines, stock);
    }
}
