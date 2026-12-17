using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Parties;

/// <summary>Customer, supplier, or both (MD-06). One unified statement per party (T-MD-06a).</summary>
public class Party
{
    public Guid Id { get; private set; }
    public string Code { get; private set; }
    public string Name { get; private set; }
    public PartyType Type { get; private set; }
    public string? Phone { get; private set; }
    public string? Address { get; private set; }
    public Money? CreditLimit { get; private set; }
    public Guid? DefaultPriceListId { get; private set; }
    public bool IsActive { get; private set; }

    private Party()
    {
        Code = string.Empty;
        Name = string.Empty;
    }

    public Party(
        string code,
        string name,
        PartyType type,
        string? phone = null,
        string? address = null,
        Money? creditLimit = null,
        Guid? defaultPriceListId = null)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException("Party code is required.");

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Party name is required.");

        if (creditLimit is not null && creditLimit.Value.IsNegative)
            throw new ArgumentException("Credit limit cannot be negative.");

        Id = Guid.NewGuid();
        Code = code.Trim();
        Name = name.Trim();
        Type = type;
        Phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        CreditLimit = creditLimit;
        DefaultPriceListId = defaultPriceListId;
        IsActive = true;
    }

    public void UpdateDetails(
        string name,
        PartyType type,
        string? phone,
        string? address,
        Money? creditLimit,
        Guid? defaultPriceListId)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Party name is required.");

        if (creditLimit is not null && creditLimit.Value.IsNegative)
            throw new ArgumentException("Credit limit cannot be negative.");

        Name = name.Trim();
        Type = type;
        Phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        CreditLimit = creditLimit;
        DefaultPriceListId = defaultPriceListId;
    }

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;
}
