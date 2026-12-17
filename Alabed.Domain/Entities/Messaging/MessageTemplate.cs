namespace Alabed.Domain.Entities.Messaging;

/// <summary>PO-29: local WhatsApp message templates (keyed, with placeholders filled at send time).</summary>
public class MessageTemplate
{
    public Guid Id { get; private set; }
    public string Key { get; private set; }
    public string Body { get; private set; }

    private MessageTemplate()
    {
        Key = string.Empty;
        Body = string.Empty;
    }

    public MessageTemplate(string key, string body)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Template key is required.");
        if (string.IsNullOrWhiteSpace(body))
            throw new ArgumentException("Template body is required.");

        Id = Guid.NewGuid();
        Key = key.Trim();
        Body = body.Trim();
    }

    public void Update(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            throw new ArgumentException("Template body is required.");
        Body = body.Trim();
    }
}
