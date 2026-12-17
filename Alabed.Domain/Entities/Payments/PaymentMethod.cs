namespace Alabed.Domain.Entities.Payments;

/// <summary>Payment method: cash, cheque, bank transfer, wallet (MD-08).</summary>
public class PaymentMethod
{
    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>Cash methods make up the drawer total on the dashboard; bank/wallet methods do not.</summary>
    public bool IsCash { get; private set; }

    private PaymentMethod()
    {
        Name = string.Empty;
    }

    public PaymentMethod(string name, bool isCash = true)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Payment method name is required.");

        Id = Guid.NewGuid();
        Name = name.Trim();
        IsActive = true;
        IsCash = isCash;
    }

    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Payment method name is required.");
        Name = name.Trim();
    }

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;
}
