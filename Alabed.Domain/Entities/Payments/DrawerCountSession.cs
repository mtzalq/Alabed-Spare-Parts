using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Payments;

/// <summary>PO-29/27: drawer counting session with denomination details; difference is derived at entry.</summary>
public class DrawerCountSession
{
    public Guid Id { get; private set; }
    public Guid CashBoxId { get; private set; }
    public DateOnly Date { get; private set; }
    public Money CountedTotal { get; private set; }
    public Money BookBalance { get; private set; }

    public Money Difference => CountedTotal - BookBalance;

    /// <summary>Denomination breakdown (JSON), optional detail lines.</summary>
    public string? DenominationsJson { get; private set; }

    private DrawerCountSession()
    {
    }

    public DrawerCountSession(Guid cashBoxId, DateOnly date, Money countedTotal, Money bookBalance, string? denominationsJson = null)
    {
        if (countedTotal.IsNegative)
            throw new ArgumentException("Counted total cannot be negative.");

        Id = Guid.NewGuid();
        CashBoxId = cashBoxId;
        Date = date;
        CountedTotal = countedTotal;
        BookBalance = bookBalance;
        DenominationsJson = denominationsJson;
    }
}
