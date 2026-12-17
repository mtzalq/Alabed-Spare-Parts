namespace Alabed.Domain.Entities.Messaging;

/// <summary>PO-29: log of sent local WhatsApp messages, shown on the party card.</summary>
public class MessageLog
{
    public Guid Id { get; private set; }
    public Guid PartyId { get; private set; }
    public string? TemplateKey { get; private set; }
    public string Body { get; private set; }
    public DateTime SentAt { get; private set; }
    public string Channel { get; private set; }

    private MessageLog()
    {
        Body = string.Empty;
        Channel = string.Empty;
    }

    public MessageLog(Guid partyId, string body, DateTime sentAt, string channel = "wa.me", string? templateKey = null)
    {
        if (string.IsNullOrWhiteSpace(body))
            throw new ArgumentException("Message body is required.");

        Id = Guid.NewGuid();
        PartyId = partyId;
        TemplateKey = templateKey;
        Body = body;
        SentAt = sentAt;
        Channel = channel;
    }
}
