using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Treasury;

/// <summary>
/// TRE-03/BNK-01: a transfer between two money containers (cashboxes, bank accounts,
/// e-wallets - all are payment methods). Posts as an out leg on the source and an in leg
/// on the destination of the treasury journal, so every method's balance stays the sum of
/// its journal rows.
/// </summary>
public class TreasuryTransfer
{
    public Guid Id { get; private set; }
    public string? Number { get; private set; }
    public DateOnly Date { get; private set; }
    public Guid FromMethodId { get; private set; }
    public Guid ToMethodId { get; private set; }
    public Money Amount { get; private set; }
    public string? Notes { get; private set; }
    public DateTime CreatedAt { get; private set; }

    private TreasuryTransfer() { }

    public TreasuryTransfer(
        DateOnly date, Guid fromMethodId, Guid toMethodId, Money amount, string? notes, DateTime createdAt)
    {
        if (fromMethodId == Guid.Empty || toMethodId == Guid.Empty)
            throw new ArgumentException("Both methods are required.");
        if (fromMethodId == toMethodId)
            throw new DomainException("لا يمكن التحويل من الخزينة إلى نفسها.");
        if (amount <= Money.Zero)
            throw new DomainException("مبلغ التحويل لازم يكون أكبر من صفر.");

        Id = Guid.NewGuid();
        Date = date;
        FromMethodId = fromMethodId;
        ToMethodId = toMethodId;
        Amount = amount;
        Notes = notes;
        CreatedAt = createdAt;
    }

    public void SetNumber(string number) => Number = number;
}
