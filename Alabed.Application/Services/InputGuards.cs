using Alabed.Domain.Common;

namespace Alabed.Application.Services;

/// <summary>
/// v27 input hardening at the service boundary. Every refusal is a DomainException with a clean
/// Arabic message, thrown BEFORE any entity is constructed or saved (PO-04: no partial state, no
/// consumed number). Entities further down still throw ArgumentException on bad values; these
/// guards make sure service callers never reach them. The caps are deliberately far beyond any
/// real shop figure and are pinned by FuzzInputTests.
/// </summary>
public static class InputGuards
{
    public const int MaxNameLength = 200;
    public const int MaxCodeLength = 50;
    public const int MaxNotesLength = 2000;

    /// <summary>1e12 pounds (1e14 piastres): beyond this is a data-entry bug, not a sale.</summary>
    public const decimal MaxPounds = 1_000_000_000_000m;

    /// <summary>1e9 base units (1e12 thousandths): beyond this is a data-entry bug.</summary>
    public const decimal MaxUnits = 1_000_000_000m;

    /// <summary>Zero-width and bidi control characters: invisible in the UI, so they never count as content.</summary>
    private static readonly char[] InvisibleChars =
        ['\u2060', '\u200B', '\u200C', '\u200D', '\uFEFF', '\u202A', '\u202B', '\u202C', '\u202D', '\u202E'];

    private static string StripInvisible(string value)
    {
        Span<char> buffer = stackalloc char[value.Length];
        var n = 0;
        foreach (var ch in value)
            if (Array.IndexOf(InvisibleChars, ch) < 0)
                buffer[n++] = ch;
        return new string(buffer[..n]);
    }

    /// <summary>A required display text: trims, refuses empty/whitespace/invisible-only and over-length.</summary>
    public static string RequireName(string? value, string fieldLabel, int maxLength = MaxNameLength)
    {
        if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(StripInvisible(value)))
            throw new DomainException($"{fieldLabel} مطلوب ولا ينفع يكون فاضي.");
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new DomainException($"{fieldLabel} طويل جدا (الحد الأقصى {maxLength} حرف).");
        return trimmed;
    }

    /// <summary>An optional long text (notes/reasons): refuses over-length, keeps the content as-is.</summary>
    public static string? GuardNotes(string? value, string fieldLabel = "الملاحظات", int maxLength = MaxNotesLength)
    {
        if (value is not null && value.Length > maxLength)
            throw new DomainException($"{fieldLabel} طويلة جدا (الحد الأقصى {maxLength} حرف).");
        return value;
    }

    /// <summary>A positive pounds amount: at least one piastre after rounding, below the overflow-safe cap.</summary>
    public static Money RequirePositivePounds(decimal pounds, string fieldLabel)
    {
        if (pounds <= 0)
            throw new DomainException($"{fieldLabel} لازم يكون أكبر من صفر.");
        if (pounds > MaxPounds)
            throw new DomainException($"{fieldLabel} أكبر من الحد المسموح. راجع الرقم المكتوب.");
        var money = Money.FromPounds(pounds);
        if (money.IsZero)
            throw new DomainException($"{fieldLabel} أقل من قرش واحد - أدخل مبلغا حقيقيا.");
        return money;
    }

    /// <summary>A non-negative pounds amount (a price may be zero where the flow allows it) below the cap.</summary>
    public static Money RequireNonNegativePounds(decimal pounds, string fieldLabel)
    {
        if (pounds < 0)
            throw new DomainException($"{fieldLabel} لا ينفع يكون بالسالب.");
        if (pounds > MaxPounds)
            throw new DomainException($"{fieldLabel} أكبر من الحد المسموح. راجع الرقم المكتوب.");
        return Money.FromPounds(pounds);
    }

    /// <summary>A positive quantity in units: at least one thousandth, below the cap.</summary>
    public static Quantity RequirePositiveUnits(decimal units, string fieldLabel)
    {
        if (units <= 0)
            throw new DomainException($"{fieldLabel} لازم تكون أكبر من صفر.");
        if (units > MaxUnits)
            throw new DomainException($"{fieldLabel} أكبر من الحد المسموح. راجع الرقم المكتوب.");
        var quantity = Quantity.FromUnits(units);
        if (quantity.IsZero)
            throw new DomainException($"{fieldLabel} أصغر من أقل كمية ممكنة (0.001).");
        return quantity;
    }

    /// <summary>A non-negative quantity in units (a stock count can be zero) below the cap.</summary>
    public static Quantity RequireNonNegativeUnits(decimal units, string fieldLabel)
    {
        if (units < 0)
            throw new DomainException($"{fieldLabel} لا ينفع تكون بالسالب.");
        if (units > MaxUnits)
            throw new DomainException($"{fieldLabel} أكبر من الحد المسموح. راجع الرقم المكتوب.");
        return Quantity.FromUnits(units);
    }

    /// <summary>A percentage discount: 0..100 only.</summary>
    public static void RequirePercentWithin100(decimal percent, string fieldLabel)
    {
        if (percent < 0 || percent > 100)
            throw new DomainException($"{fieldLabel} لازم تكون بين 0 و 100%.");
    }

    /// <summary>An invoice/return line: positive quantity, non-negative price, sane discount.</summary>
    public static void GuardInvoiceLine(
        decimal quantity, decimal unitPrice, DiscountKind discountKind, decimal discountValue, string lineLabel)
    {
        var qty = RequirePositiveUnits(quantity, $"{lineLabel}: الكمية");
        var price = RequireNonNegativePounds(unitPrice, $"{lineLabel}: السعر");
        if (discountKind == DiscountKind.Percentage)
            RequirePercentWithin100(discountValue, $"{lineLabel}: نسبة الخصم");
        else if (discountKind == DiscountKind.Amount)
        {
            var discount = RequireNonNegativePounds(discountValue, $"{lineLabel}: قيمة الخصم");
            if (discount > price.Times(qty))
                throw new DomainException($"{lineLabel}: الخصم أكبر من قيمة السطر نفسه.");
        }
    }

    /// <summary>An invoice header discount: percent within 0..100, amount non-negative.</summary>
    public static void GuardHeaderDiscount(DiscountKind kind, decimal value, string fieldLabel)
    {
        if (kind == DiscountKind.Percentage)
            RequirePercentWithin100(value, fieldLabel);
        else if (kind == DiscountKind.Amount)
            RequireNonNegativePounds(value, fieldLabel);
    }
}
