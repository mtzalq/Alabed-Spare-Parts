using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Parties;

/// <summary>Opening balance for a party (MD-07): debit = they owe us, credit = we owe them.</summary>
public class PartyOpeningBalance
{
    public Guid Id { get; private set; }
    public Guid PartyId { get; private set; }
    public Money Amount { get; private set; }
    public BalanceSide Side { get; private set; }
    public DateOnly Date { get; private set; }

    private PartyOpeningBalance() { }

    public PartyOpeningBalance(Guid partyId, Money amount, BalanceSide side, DateOnly date)
    {
        if (partyId == Guid.Empty)
            throw new ArgumentException("Party is required.", nameof(partyId));

        if (amount.IsNegative)
            throw new ArgumentException("Opening balance amount cannot be negative.", nameof(amount));

        Id = Guid.NewGuid();
        PartyId = partyId;
        Amount = amount;
        Side = side;
        Date = date;
    }
}
