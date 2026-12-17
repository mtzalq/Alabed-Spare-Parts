namespace Alabed.Domain.Entities.Reminders;

/// <summary>PO-29: follow-up reminder (e.g. bounced cheque), auto-opened from the cheque-return action.</summary>
public class Reminder
{
    public Guid Id { get; private set; }
    public string RelatedType { get; private set; }
    public Guid RelatedId { get; private set; }
    public string Text { get; private set; }
    public DateOnly DueDate { get; private set; }
    public bool IsDone { get; private set; }

    private Reminder()
    {
        RelatedType = string.Empty;
        Text = string.Empty;
    }

    public Reminder(string relatedType, Guid relatedId, string text, DateOnly dueDate)
    {
        if (string.IsNullOrWhiteSpace(relatedType))
            throw new ArgumentException("Related type is required.");
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Reminder text is required.");

        Id = Guid.NewGuid();
        RelatedType = relatedType.Trim();
        RelatedId = relatedId;
        Text = text.Trim();
        DueDate = dueDate;
    }

    public void MarkDone() => IsDone = true;
}
