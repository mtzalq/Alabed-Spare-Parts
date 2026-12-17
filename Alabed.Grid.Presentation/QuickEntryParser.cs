namespace Alabed.Grid.Presentation;

/// <summary>
/// PO-15: quick quantity*price syntax in the invoice quantity cell.
/// Typing "3*100" means quantity 3 at price 100: both cells are filled in one stroke,
/// a familiar fast-entry trick in Egyptian retail software.
/// PO-26: outputs integer minor units (quantity in thousandths, price in piastres);
/// no decimal math.
/// </summary>
public static class QuickEntryParser
{
    public const int QuantityScale = 3;
    public const int MoneyScale = 2;

    /// <summary>
    /// Parse the raw text of the quantity cell. Returns true when the text uses the
    /// quantity*price form; plain numbers return false (normal quantity entry).
    /// </summary>
    public static bool TryParse(string? text, out long quantityThousandths, out long? pricePiastres)
    {
        quantityThousandths = 0;
        pricePiastres = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Trim().Split('*', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2)
        {
            return false;
        }

        if (!global::Alabed.Grid.ScaledNumber.TryParse(parts[0], QuantityScale, out quantityThousandths))
        {
            return false;
        }

        if (parts.Length == 1)
        {
            return false; // plain quantity, no quick price
        }

        if (!global::Alabed.Grid.ScaledNumber.TryParse(parts[1], MoneyScale, out var p))
        {
            return false;
        }

        pricePiastres = p;
        return true;
    }
}
