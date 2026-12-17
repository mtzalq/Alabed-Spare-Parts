namespace Alabed.Domain.Entities.Expenses;

/// <summary>PO-29: text expense categories (rent, electricity, transport).</summary>
public class ExpenseCategory
{
    public Guid Id { get; private set; }
    public string Name { get; private set; }

    private ExpenseCategory()
    {
        Name = string.Empty;
    }

    public ExpenseCategory(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Category name is required.");

        Id = Guid.NewGuid();
        Name = name.Trim();
    }

    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Category name is required.");
        Name = name.Trim();
    }
}
