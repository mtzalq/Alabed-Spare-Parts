namespace Alabed.Presentation.Core.Revisions;

/// <summary>Display-only shapes for the posted-invoice revision panel. They are owned by the UI lane and are NOT the backend contract:
/// an adapter maps the backend DTOs into these once the contract exists. Money is integer piastres, shown as text by <see cref="RevisionText"/>.</summary>
public enum LineChangeKind { Unchanged, Changed, Added, Removed }

public sealed record RevisionRow(int Number, string WhenText, string Reason)
{
    public bool IsOriginal => Number == 0;
    /// <summary>Revision 0 is the original posting and has no reason.</summary>
    public string Title => IsOriginal ? "الفاتورة الأصلية" : $"تعديل رقم {Number}";
}

public sealed record FieldChange(string Label, string OldText, string NewText)
{
    public bool Changed => !string.Equals(OldText, NewText, StringComparison.Ordinal);
}

public sealed record LineSnapshot(string Key, string Product, string Unit, decimal Quantity, long PricePiastres, decimal DiscountPercent, long TotalPiastres);

public sealed record LineChange(LineChangeKind Kind, string Product, string Unit,
    string OldQuantity, string NewQuantity, string OldPrice, string NewPrice,
    string OldDiscount, string NewDiscount, string OldTotal, string NewTotal)
{
    public bool QuantityChanged => OldQuantity != NewQuantity;
    public bool PriceChanged => OldPrice != NewPrice;
    public bool DiscountChanged => OldDiscount != NewDiscount;
    public string KindLabel => Kind switch { LineChangeKind.Added => "مضاف", LineChangeKind.Removed => "محذوف", LineChangeKind.Changed => "معدّل", _ => "كما هو" };
}

public sealed record RevisionDiff(IReadOnlyList<FieldChange> Header, IReadOnlyList<LineChange> Lines)
{
    public IReadOnlyList<FieldChange> ChangedHeader => Header.Where(h => h.Changed).ToList();
    public IReadOnlyList<LineChange> ChangedLines => Lines.Where(l => l.Kind != LineChangeKind.Unchanged).ToList();
    public bool HasChanges => ChangedHeader.Count > 0 || ChangedLines.Count > 0;
    public string Summary
    {
        get
        {
            if (!HasChanges) return "مفيش فرق عن النسخة اللي قبلها.";
            var parts = new List<string>();
            int a = Lines.Count(l => l.Kind == LineChangeKind.Added), r = Lines.Count(l => l.Kind == LineChangeKind.Removed), c = Lines.Count(l => l.Kind == LineChangeKind.Changed), h = ChangedHeader.Count;
            if (h > 0) parts.Add($"{h} تغيير في بيانات الفاتورة");
            if (c > 0) parts.Add($"{c} صنف معدّل");
            if (a > 0) parts.Add($"{a} صنف مضاف");
            if (r > 0) parts.Add($"{r} صنف محذوف");
            return string.Join("، ", parts);
        }
    }
}

public static class RevisionText
{
    public static string Money(long piastres)
    {
        var neg = piastres < 0; var abs = Math.Abs(piastres);
        return (neg ? "-" : "") + (abs / 100).ToString(System.Globalization.CultureInfo.InvariantCulture) + "." + (abs % 100).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
    }
    public static string Qty(decimal q) => q.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
    public static string Percent(decimal p) => p.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "%";
}

/// <summary>Fallback diff for when the backend hands over two snapshots instead of a ready diff. Lines are matched by <see cref="LineSnapshot.Key"/> only, never by position or name.
/// Output order: lines in the new snapshot's order, then removed lines in the old order.</summary>
public static class RevisionDiffBuilder
{
    public static RevisionDiff Build(IReadOnlyList<FieldChange> header, IReadOnlyList<LineSnapshot> before, IReadOnlyList<LineSnapshot> after)
    {
        var old = before.ToDictionary(l => l.Key);
        var seen = new HashSet<string>();
        var rows = new List<LineChange>();
        foreach (var n in after)
        {
            seen.Add(n.Key);
            if (!old.TryGetValue(n.Key, out var o))
            { rows.Add(new LineChange(LineChangeKind.Added, n.Product, n.Unit, "", RevisionText.Qty(n.Quantity), "", RevisionText.Money(n.PricePiastres), "", RevisionText.Percent(n.DiscountPercent), "", RevisionText.Money(n.TotalPiastres))); continue; }
            var same = o.Quantity == n.Quantity && o.PricePiastres == n.PricePiastres && o.DiscountPercent == n.DiscountPercent && o.Unit == n.Unit && o.TotalPiastres == n.TotalPiastres;
            rows.Add(new LineChange(same ? LineChangeKind.Unchanged : LineChangeKind.Changed, n.Product, n.Unit,
                RevisionText.Qty(o.Quantity), RevisionText.Qty(n.Quantity), RevisionText.Money(o.PricePiastres), RevisionText.Money(n.PricePiastres),
                RevisionText.Percent(o.DiscountPercent), RevisionText.Percent(n.DiscountPercent), RevisionText.Money(o.TotalPiastres), RevisionText.Money(n.TotalPiastres)));
        }
        foreach (var o in before.Where(b => !seen.Contains(b.Key)))
            rows.Add(new LineChange(LineChangeKind.Removed, o.Product, o.Unit, RevisionText.Qty(o.Quantity), "", RevisionText.Money(o.PricePiastres), "", RevisionText.Percent(o.DiscountPercent), "", RevisionText.Money(o.TotalPiastres), ""));
        return new RevisionDiff(header, rows);
    }
}
